using System.Net;
using System.Text;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Security;
using MatOS.Core.Updates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>
/// Restart this computer (Core/Updates/HostRestart.cs, docs/ARCHITECTURE.md "Restart this computer"): offered when MatDock answers about this host; refused
/// while its updates are installed or it restarts already; tasks that wait or run are named first. In Development it only pretends: MatDock is never asked,
/// and the update screen runs through the restart as it would.
/// </summary>
public class HostRestartTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    private static HostUpdateState Host(bool supported = true, string reach = HostReach.Ok) => new() { Reach = reach, Supported = supported, CheckedAt = Now.AddHours(-1) };

    [Fact]
    public void It_is_offered_when_MatDock_answers_about_this_host()
    {
        Assert.True(HostRestartRules.Offered(Host()));
        Assert.False(HostRestartRules.Offered(Host(supported: false)));
        Assert.False(HostRestartRules.Offered(Host(reach: HostReach.Unavailable)));
        Assert.False(HostRestartRules.Offered(Host(reach: HostReach.Outdated)));
    }

    [Fact]
    public void Nothing_running_restarts_at_once()
        => Assert.Equal(HostRestartOutcome.Started, HostRestartRules.Decide(Host(), Now, false, [], seen: null).Outcome);

    private static readonly HostRestartJob Backup = new(12, "Back up Vaultwarden");
    private static readonly HostRestartJob UpdateAll = new(15, "Update all (waiting)");

    [Fact]
    public void Tasks_that_run_are_named_first_and_anyway_restarts()
    {
        var ask = HostRestartRules.Decide(Host(), Now, false, [Backup, UpdateAll], seen: null);
        Assert.Equal(HostRestartOutcome.AskFirst, ask.Outcome);
        Assert.Equal([Backup, UpdateAll], ask.Jobs);
        Assert.Equal("2 tasks are running: Back up Vaultwarden, Update all (waiting). A restart stops them; they count as interrupted.", ask.Message);
        Assert.Equal("12,15", HostRestartRules.SeenValue(ask.Jobs));

        // Restart anyway sends back what it was shown; tasks that ended since do not matter.
        Assert.Equal(HostRestartOutcome.Started, HostRestartRules.Decide(Host(), Now, false, [Backup], HostRestartRules.ParseSeen("12,15")).Outcome);
    }

    [Fact]
    public void A_task_started_after_the_question_is_asked_about_again()
    {
        var again = HostRestartRules.Decide(Host(), Now, false, [Backup, UpdateAll], HostRestartRules.ParseSeen("12"));
        Assert.Equal(HostRestartOutcome.AskFirst, again.Outcome);
        Assert.Contains(UpdateAll, again.Jobs);

        // An empty answer is no answer to a question that named tasks.
        Assert.Equal(HostRestartOutcome.AskFirst, HostRestartRules.Decide(Host(), Now, false, [Backup], HostRestartRules.ParseSeen("")).Outcome);
        Assert.Null(HostRestartRules.ParseSeen(null));
        Assert.Equal([12L], HostRestartRules.ParseSeen(" 12, x, -3 ,")!);
    }

    [Fact]
    public void It_is_refused_while_updates_are_installed_even_anyway()
    {
        var installing = Host();
        installing.RunUnit = "matdock-upgrade-1";
        installing.RunStartedAt = Now.AddMinutes(-3);
        Assert.Equal(HostRestartRules.InstallingMessage, HostRestartRules.Decide(installing, Now, false, [], seen: []).Message);

        var job = HostRestartRules.Decide(Host(), Now, installJob: true, [new HostRestartJob(3, HostUpdateService.InstallJobTitle + " (waiting)")], seen: [3]);
        Assert.Equal(HostRestartOutcome.Refused, job.Outcome);
        Assert.Equal(HostRestartRules.InstallingMessage, job.Message);
    }

    [Fact]
    public void It_is_refused_while_it_restarts_or_cannot()
    {
        var restarting = Host();
        restarting.RestartRequestedAt = Now.AddMinutes(-1);
        restarting.RestartPending = true;
        Assert.Equal(HostRestartRules.RestartingMessage, HostRestartRules.Decide(restarting, Now, false, [], seen: []).Message);
        Assert.Equal(HostRestartRules.CannotMessage, HostRestartRules.Decide(Host(supported: false), Now, false, [], seen: []).Message);
    }

    [Fact]
    public async Task The_simulation_never_asks_MatDock_and_the_screen_runs_through_a_restart()
    {
        var matdock = new FakeMatDock();
        var config = Config();
        var simulation = new HostRestartSimulation(Options.Create(new MatOSOptions { SimulateHostRestart = true }));
        var host = new HostUpdateService(new MatDockClient(new Locator(), new Factory(matdock)), config, NullLogger<HostUpdateService>.Instance, simulation);
        Assert.True(host.Simulated);

        await host.RestartAsync(CancellationToken.None);

        Assert.DoesNotContain(matdock.Seen, s => s.Contains("host/reboot", StringComparison.Ordinal));
        var state = (await config.GetAsync()).Updates.Host;
        Assert.NotNull(state.RestartRequestedAt);
        var asked = state.RestartRequestedAt!.Value;

        // Every look in the order of HostUpdateService.ReadAsync: MatDock's real answer (it knows of no restart), then the simulation over it. At first it
        // restarts in a few seconds, then it is away, then MatDock's answer stands: back.
        UpdateScreenView Look(int seconds)
        {
            var at = asked.AddSeconds(seconds);
            state.Apply(System.Text.Json.Nodes.JsonNode.Parse("""{"supported":true,"checkedAt":"2026-12-03T11:00:00Z","os":"Debian","apt":true}""")!.AsObject(), at);
            simulation.Apply(state, at);
            return UpdateScreen.Build(new UpdateScreenInput { NowUtc = at, Settings = new UpdateSettings { Host = state } });
        }

        var view = Look(1);
        Assert.True(view.Active);
        Assert.Equal(UpdateScreenKind.Restart, view.Kind);
        Assert.Equal("The computer restarts in a few seconds", view.Step);

        view = Look(8);
        Assert.Equal("Waiting for the computer to come back", view.Step);

        view = Look(20);
        Assert.False(view.Active);
        Assert.Equal("This computer was restarted", view.Ended?.Title);
    }

    [Fact]
    public async Task Without_the_simulation_MatDock_is_asked()
    {
        var matdock = new FakeMatDock();
        var simulation = new HostRestartSimulation(Options.Create(new MatOSOptions()));
        var host = new HostUpdateService(new MatDockClient(new Locator(), new Factory(matdock)), Config(), NullLogger<HostUpdateService>.Instance, simulation);
        Assert.False(host.Simulated);

        await host.RestartAsync(CancellationToken.None);

        Assert.Contains(matdock.Seen, s => s.StartsWith("POST host/reboot", StringComparison.Ordinal) && s.Contains("\"confirm\":\"reboot\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_restart_MatDock_took_is_noted_also_when_the_page_went_away_in_the_meantime()
    {
        using var page = new CancellationTokenSource();
        var matdock = new FakeMatDock { OnReboot = page.Cancel };
        var config = Config();
        var host = new HostUpdateService(new MatDockClient(new Locator(), new Factory(matdock)), config, NullLogger<HostUpdateService>.Instance,
            new HostRestartSimulation(Options.Create(new MatOSOptions())));

        await host.RestartAsync(page.Token);

        Assert.True(page.IsCancellationRequested);
        Assert.Contains(matdock.Seen, s => s.StartsWith("POST host/reboot", StringComparison.Ordinal));
        var state = (await config.GetAsync()).Updates.Host;
        Assert.NotNull(state.RestartRequestedAt);
        Assert.True(state.RestartPending);
    }

    private static SystemConfigService Config()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        return new SystemConfigService(new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance), new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
    }

    /// <summary>A MatDock that answers about a host it looks after and takes a restart (a test never reaches a real one).</summary>
    private sealed class FakeMatDock : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        /// <summary>Runs when the reboot is asked for (the page goes away right then).</summary>
        public Action? OnReboot { get; init; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", string.Empty, StringComparison.Ordinal);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add($"{request.Method} {path} {body}");
            if (path == "host/reboot")
            {
                OnReboot?.Invoke();
            }

            var json = path switch
            {
                "host/updates" => """{"supported":true,"checkedAt":"2026-12-03T11:00:00Z","os":"Debian GNU/Linux 13 (trixie)","apt":true,"pending":0,"security":0}""",
                "host/reboot" => """{"environment":"local","restartsAt":"2026-12-03T12:00:15Z"}""",
                _ => null,
            };
            return json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(path == "host/reboot" ? HttpStatusCode.Accepted : HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Locator : EngineLocator
    {
        public Locator() : base(null!, null!, null!, null!, null!)
        {
        }

        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default)
            => Task.FromResult<EngineEndpoint?>(new EngineEndpoint(null!, "http://matdock.test", "key"));
    }
}
