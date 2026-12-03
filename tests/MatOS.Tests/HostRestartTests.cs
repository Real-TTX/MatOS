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
        => Assert.Equal(HostRestartOutcome.Started, HostRestartRules.Decide(Host(), Now, false, [], anyway: false).Outcome);

    [Fact]
    public void Tasks_that_run_are_named_first_and_anyway_restarts()
    {
        var ask = HostRestartRules.Decide(Host(), Now, false, ["Back up Vaultwarden", "Update all (waiting)"], anyway: false);
        Assert.Equal(HostRestartOutcome.AskFirst, ask.Outcome);
        Assert.Equal(["Back up Vaultwarden", "Update all (waiting)"], ask.Jobs);
        Assert.Equal("2 tasks are running: Back up Vaultwarden, Update all (waiting). A restart stops them; they count as interrupted.", ask.Message);

        Assert.Equal(HostRestartOutcome.Started, HostRestartRules.Decide(Host(), Now, false, ["Back up Vaultwarden"], anyway: true).Outcome);
    }

    [Fact]
    public void It_is_refused_while_updates_are_installed_even_anyway()
    {
        var installing = Host();
        installing.RunUnit = "matdock-upgrade-1";
        installing.RunStartedAt = Now.AddMinutes(-3);
        Assert.Equal(HostRestartRules.InstallingMessage, HostRestartRules.Decide(installing, Now, false, [], anyway: true).Message);

        var job = HostRestartRules.Decide(Host(), Now, installJob: true, [HostUpdateService.InstallJobTitle + " (waiting)"], anyway: true);
        Assert.Equal(HostRestartOutcome.Refused, job.Outcome);
        Assert.Equal(HostRestartRules.InstallingMessage, job.Message);
    }

    [Fact]
    public void It_is_refused_while_it_restarts_or_cannot()
    {
        var restarting = Host();
        restarting.RestartRequestedAt = Now.AddMinutes(-1);
        restarting.RestartPending = true;
        Assert.Equal(HostRestartRules.RestartingMessage, HostRestartRules.Decide(restarting, Now, false, [], anyway: true).Message);
        Assert.Equal(HostRestartRules.CannotMessage, HostRestartRules.Decide(Host(supported: false), Now, false, [], anyway: true).Message);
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

        // At first it restarts in a few seconds, then it is away, then MatDock's real answer: back.
        var view = UpdateScreen.Build(new UpdateScreenInput { NowUtc = asked.AddSeconds(1), Settings = new UpdateSettings { Host = state } });
        Assert.True(view.Active);
        Assert.Equal(UpdateScreenKind.Restart, view.Kind);
        Assert.Equal("The computer restarts in a few seconds", view.Step);

        simulation.Apply(state, asked.AddSeconds(8));
        view = UpdateScreen.Build(new UpdateScreenInput { NowUtc = asked.AddSeconds(8), Settings = new UpdateSettings { Host = state } });
        Assert.Equal("Waiting for the computer to come back", view.Step);

        state.Apply(System.Text.Json.Nodes.JsonNode.Parse("""{"supported":true,"checkedAt":"2026-12-03T11:00:00Z","os":"Debian","apt":true}""")!.AsObject(), asked.AddSeconds(20));
        simulation.Apply(state, asked.AddSeconds(20));
        view = UpdateScreen.Build(new UpdateScreenInput { NowUtc = asked.AddSeconds(20), Settings = new UpdateSettings { Host = state } });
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

    private static SystemConfigService Config()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        return new SystemConfigService(new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance), new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
    }

    /// <summary>A MatDock that answers about a host it looks after and takes a restart (a test never reaches a real one).</summary>
    private sealed class FakeMatDock : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", string.Empty, StringComparison.Ordinal);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add($"{request.Method} {path} {body}");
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
