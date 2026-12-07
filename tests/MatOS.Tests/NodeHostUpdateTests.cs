using System.Net;
using System.Text;
using System.Text.Json;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Nodes;
using MatOS.Core.Notifications;
using MatOS.Core.Security;
using MatOS.Core.Updates;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>
/// The updates of the operating system of every node (docs/ARCHITECTURE.md "The updates of this computer", "Restart this computer", "Settings, Updates"): a
/// state per node beside this computer's, read through MatDock with <c>?environment=</c> (an offline node is not asked), a block and a badge per node, Update all
/// with the nodes before this computer, a restart per node that never locks the update screen, and a notification per node that names it.
/// </summary>
public class NodeHostUpdateTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 12, 0, 0, DateTimeKind.Utc);

    private static readonly UpdateBadge Ok = new(UpdateBadges.UpToDate, "Up to date", "ok");

    private static HostUpdateState Host(int pending = 0, bool reboot = false, bool apt = true, string reach = HostReach.Ok, string? name = null, int security = 0)
        => new() { Name = name, Reach = reach, Supported = true, Apt = apt, CheckedAt = Now, Pending = pending, Security = security, RebootRequired = reboot };

    private static UpdateNodeBlock Block(string name, HostUpdateState state, bool installing = false)
        => new(name, UpdateBadges.ForHost(state, Now, installing, false), UpdateBadges.HostReason(state));

    // ------------------------------------------------------------------ the state per node

    [Fact]
    public void Each_node_has_its_own_state_beside_this_computers_and_an_older_setting_loses_nothing()
    {
        var settings = new UpdateSettings { Host = Host(pending: 4) };
        Assert.Same(settings.Host, settings.HostOf(null));
        var unknown = settings.HostOf(7);
        Assert.Null(unknown.CheckedAt); // never read: a new state, not kept
        Assert.Empty(settings.Nodes);

        settings.SetHost(7, Host(pending: 2, name: "vm1"));
        settings.SetHost(null, Host(pending: 9));
        Assert.Equal(2, settings.HostOf(7).Pending);
        Assert.Equal(9, settings.Host.Pending);
        Assert.Equal("7", UpdateSettings.NodeKey(7));

        var copy = JsonSerializer.Deserialize<UpdateSettings>(JsonSerializer.Serialize(settings))!;
        Assert.Equal(("vm1", 2), (copy.HostOf(7).Name, copy.HostOf(7).Pending));
        Assert.Equal(9, copy.Host.Pending);

        // A setting written before the nodes had a state: this computer's is read as before, the nodes start empty.
        var old = JsonSerializer.Deserialize<UpdateSettings>("""{"Mode":"apps","Host":{"Reach":"ok","Supported":true,"Apt":true,"CheckedAt":"2026-12-01T03:00:00Z","Pending":3,"Security":1}}""")!;
        Assert.Equal((3, 1), (old.Host.Pending, old.Host.Security));
        Assert.Null(old.Host.Name);
        Assert.Empty(old.Nodes);
        Assert.Equal("a security update for this computer", old.Notice);
    }

    [Fact]
    public void The_mark_on_settings_names_the_node()
    {
        var settings = new UpdateSettings();
        settings.SetHost(7, Host(pending: 3, security: 2, name: "vm1"));
        Assert.Equal("2 security updates for vm1", settings.Notice);
        settings.SetHost(7, Host(reboot: true, name: "vm1"));
        Assert.Equal("vm1 needs a restart", settings.Notice);

        // this computer first, then the nodes
        settings.Host = Host(pending: 1, security: 1);
        Assert.Equal("a security update for this computer", settings.Notice);

        // a node that is offline is not marked on what it said before
        settings.Host = Host();
        settings.SetHost(7, Host(reboot: true, name: "vm1", reach: HostReach.Offline));
        Assert.Null(settings.Notice);
    }

    [Fact]
    public void A_node_that_is_offline_says_so_and_why()
    {
        var offline = Host(pending: 2, name: "vm1");
        offline.Offline(Now);
        Assert.Equal(HostReach.Offline, offline.Reach);
        Assert.Equal(2, offline.Pending); // the last answer stays for the page
        Assert.False(offline.Manageable);
        Assert.False(HostRestartRules.Offered(offline));

        var badge = UpdateBadges.ForHost(offline, Now, false, false);
        Assert.Equal((UpdateBadges.Offline, "Offline"), (badge.Key, badge.Label));
        Assert.False(badge.Opens);
        Assert.Equal("vm1 is offline: MatOS asks it again once MatDock reaches it.", UpdateBadges.HostReason(offline));

        // A node's reasons name it; this computer's words are as before.
        Assert.Contains("of vm1", UpdateBadges.HostReason(Host(apt: false, name: "vm1")), StringComparison.Ordinal);
        Assert.Equal("This computer's system is looked after by another MatDock.", UpdateBadges.HostReason(new HostUpdateState { Reach = HostReach.Ok }));
        Assert.Equal("Not supported", UpdateBadges.ForHost(new HostUpdateState { Reach = HostReach.Ok, Name = "vm1" }, Now, false, false).Label);

        // restarting wins over offline: the node is away because it restarts
        var restarting = Host(name: "vm1", reach: HostReach.Offline);
        restarting.RestartRequestedAt = Now.AddMinutes(-1);
        Assert.Equal("Restarting", UpdateBadges.ForHost(restarting, Now, false, false).Label);
    }

    // ------------------------------------------------------------------ Update all

    [Fact]
    public void Update_all_takes_the_nodes_before_this_computer_and_leaves_out_one_that_is_offline()
    {
        var settings = new UpdateSettings { Host = Host(pending: 12), Check = new SelfUpdateCheck { CheckedAt = Now, Available = true } };
        settings.Apps["2"] = new AppUpdateState { CheckedAt = Now, Items = [new AppUpdateItem("web", "x/web:latest", "sha256:1", AppUpdateKind.Image)] };
        var plan = UpdateAll.Plan(new UpdateAllInput
        {
            Installed = [2],
            Settings = settings,
            Nodes =
            [
                new(5, "alpha", true, Host(pending: 3, name: "alpha")),
                new(6, "beta", true, Host(pending: 0, name: "beta")), // nothing waits
                new(7, "vm1", false, Host(pending: 4, name: "vm1")), // offline
                new(8, "gamma", true, Host(pending: 2, name: "gamma"), Busy: true), // its own update runs
                new(9, "delta", true, Host(pending: 2, apt: false, name: "delta")), // not Debian or Ubuntu
                new(10, "eps", true, Host(pending: 1, reboot: true, name: "eps")),
            ],
        });

        Assert.Equal(["alpha", "eps"], plan.Nodes.Select(n => n.Name));
        Assert.Equal(["vm1"], plan.Offline);
        Assert.Equal(1 + 2 + 1 + 1, plan.Count);
        Assert.Equal([5L, 10L], plan.Batch.NodeIds);
        Assert.Equal("1 app, alpha (3 updates), eps (1 update), this computer (12 updates), MatOS", UpdateAll.Parts(plan));

        var text = UpdateAll.Confirm(plan, backupFirst: false);
        var app = text.IndexOf("the app", StringComparison.Ordinal);
        var alpha = text.IndexOf("alpha (", StringComparison.Ordinal);
        var host = text.IndexOf("this computer (", StringComparison.Ordinal);
        var self = text.IndexOf("MatOS itself", StringComparison.Ordinal);
        Assert.True(app > 0 && alpha > app && host > alpha && self > host, text);
        Assert.Contains("eps needs a restart already; Update all does not restart a node", text, StringComparison.Ordinal);
        Assert.Contains("vm1 is offline and left out.", text, StringComparison.Ordinal);

        // nodes alone never lock the screen: MatOS stays
        var nodesOnly = UpdateAll.Plan(new UpdateAllInput { Nodes = [new(5, "alpha", true, Host(pending: 3, name: "alpha"))] });
        Assert.False(nodesOnly.LocksScreen);
        Assert.Equal("1 update available", UpdateAll.Headline(nodesOnly, Ok, Ok, Ok).Text);
        Assert.Contains("If the updates of a node need a restart, Update all does not do it", UpdateAll.Confirm(nodesOnly, false), StringComparison.Ordinal);
    }

    [Fact]
    public void The_headline_and_its_notes_count_the_nodes()
    {
        var empty = new UpdateAllPlan([], false, 0, false, false);
        Assert.Equal("Everything is up to date", UpdateAll.Headline(empty, Ok, Ok, Ok, [Block("vm1", Host(name: "vm1"))]).Text);

        var offline = Host(name: "vm1");
        offline.Offline(Now);
        var headline = UpdateAll.Headline(empty, Ok, Ok, Ok, [Block("vm1", offline)]);
        Assert.Equal(("Not everything could be checked", "warn"), (headline.Text, headline.Tone));
        Assert.Contains("vm1 is offline: it was not checked, and Update all leaves it out.", UpdateAll.Notes(empty, Ok, Ok, 0, 0, null, [Block("vm1", offline)]));

        Assert.Equal("vm1 needs a restart", UpdateAll.Headline(empty, Ok, Ok, Ok, [Block("vm1", Host(reboot: true, name: "vm1"))]).Text);
        Assert.Equal("2 computers need a restart",
            UpdateAll.Headline(empty, Ok, UpdateBadges.ForHost(Host(reboot: true), Now, false, false), Ok, [Block("vm1", Host(reboot: true, name: "vm1"))]).Text);
        Assert.Equal("MatOS and your apps are up to date", UpdateAll.Headline(empty, Ok, Ok, Ok, [Block("alp", Host(apt: false, name: "alp"))]).Text);

        var failed = Host(name: "vm1");
        failed.RunUnit = "matdock-host-update-1";
        failed.RunFinished = true;
        failed.RunExitCode = 100;
        Assert.Equal("An update did not work", UpdateAll.Headline(empty, Ok, Ok, Ok, [Block("vm1", failed)]).Text);
        var notes = UpdateAll.Notes(empty, Ok, Ok, 0, 0, null, [Block("vm1", failed), Block("vm2", Host(reboot: true, name: "vm2")), Block("alp", Host(apt: false, name: "alp"))]);
        Assert.Equal(["The last install on vm1 did not work: see vm1.", "vm2 needs a restart to finish its updates: your click, under vm2.",
            "The system of alp is not updated by MatOS (it updates Debian and Ubuntu)."], notes);
    }

    [Fact]
    public void A_running_update_all_says_which_node_it_is_at()
    {
        var log = "Apps to update: 1.\n--- MatDock\nok\n" + AutoUpdate.NodeSection("vm1") + "\nLooking for updates of vm1 ...\n";
        Assert.Equal("nodes", UpdateAll.Phase(log));
        Assert.Equal(["vm1"], UpdateAll.NodesStarted(log));
        log += AutoUpdate.NodeSection("vm2") + "\n";
        Assert.Equal(["vm1", "vm2"], UpdateAll.NodesStarted(log));
        Assert.Equal("host", UpdateAll.Phase(log + AutoUpdate.HostSection + "\n"));
        Assert.Equal("matos", UpdateAll.Phase(log + AutoUpdate.HostSection + "\nx\n" + AutoUpdate.SelfSection + "\n"));
        Assert.Equal("apps", UpdateAll.Phase("Apps to update: 1.\n--- MatDock\n"));
        // the restart of this computer at the end of the night is not its part
        Assert.Equal("host", UpdateAll.Phase(AutoUpdate.HostSection + "\nx\n--- Restarting this computer\n"));
    }

    [Fact]
    public void The_summary_names_the_computers_updated()
    {
        Assert.Null(AutoUpdate.ComputersUpdated([]));
        Assert.Equal("This computer was updated.", AutoUpdate.ComputersUpdated([AutoUpdate.ThisComputer]));
        Assert.Equal("vm1 was updated.", AutoUpdate.ComputersUpdated(["vm1"]));
        Assert.Equal("vm1, vm2 and this computer were updated.", AutoUpdate.ComputersUpdated(["vm1", "vm2", AutoUpdate.ThisComputer]));
        Assert.Equal("The apps were up to date. vm1 was updated.", AutoUpdate.Summary(0, [], false, AutoUpdate.ComputersUpdated(["vm1"])));
    }

    // ------------------------------------------------------------------ the restart of a node

    [Fact]
    public void A_node_restarts_by_the_same_rules_and_the_words_name_it()
    {
        var vm1 = new HostTarget(7, "vm1");
        var state = Host(name: "vm1");
        var go = HostRestartRules.Decide(state, Now, false, [], null, vm1);
        Assert.Equal(HostRestartOutcome.Started, go.Outcome);
        Assert.Equal("vm1 restarts. Its apps are away for a few minutes and come back by themselves.", go.Message);

        var ask = HostRestartRules.Decide(state, Now, false, [new HostRestartJob(3, "Back up Wiki")], null, vm1);
        Assert.Equal(HostRestartOutcome.AskFirst, ask.Outcome);
        Assert.Equal(HostRestartOutcome.Started, HostRestartRules.Decide(state, Now, false, [new HostRestartJob(3, "Back up Wiki")], [3], vm1).Outcome);

        Assert.Equal("Updates are being installed on vm1: restart it when they are done.", HostRestartRules.Decide(state, Now, installJob: true, [], [], vm1).Message);
        var offline = Host(name: "vm1");
        offline.Offline(Now);
        Assert.Equal("MatOS cannot restart vm1: it is offline, or MatDock does not answer about it.", HostRestartRules.Decide(offline, Now, false, [], null, vm1).Message);
        var restarting = Host(name: "vm1");
        restarting.RestartRequestedAt = Now.AddMinutes(-1);
        restarting.RestartPending = true;
        Assert.Equal("vm1 is restarting already.", HostRestartRules.Decide(restarting, Now, false, [], null, vm1).Message);

        // this computer's words stay as they were
        Assert.Same(HostRestartAnswer.Go, HostRestartRules.Decide(Host(), Now, false, [], null));
        Assert.Equal(HostRestartRules.Confirm, HostRestartRules.ConfirmFor(HostTarget.Local, ["Wiki"]));

        // the question names the apps that stop; MatOS goes on
        var confirm = HostRestartRules.ConfirmFor(vm1, ["Gitea", "Wiki"]);
        Assert.Contains("Its apps Gitea, Wiki stop", confirm, StringComparison.Ordinal);
        Assert.Contains("MatOS goes on", confirm, StringComparison.Ordinal);
        Assert.Contains("loses what they have not saved", confirm, StringComparison.Ordinal);
        Assert.Contains("No app of MatOS runs on it", HostRestartRules.ConfirmFor(vm1, []), StringComparison.Ordinal);

        Assert.Equal("node.restart", HostRestartService.AuditAction(vm1));
        Assert.Equal("host.restart", HostRestartService.AuditAction(HostTarget.Local));
        Assert.Equal("Update the node vm1", HostUpdateService.InstallTitleOf(vm1));
        Assert.Equal("Check the node vm1 for updates", HostUpdateService.CheckTitleOf(vm1));
        Assert.Equal(HostUpdateService.InstallJobTitle, HostUpdateService.InstallTitleOf(HostTarget.Local));
    }

    [Fact]
    public void The_tasks_named_before_a_node_restarts_are_those_of_its_apps_and_of_no_app()
    {
        var onNode = new HashSet<long> { 4 };
        Assert.True(HostRestartRules.Touches(7, 4, onNode)); // an app on the node
        Assert.True(HostRestartRules.Touches(7, null, onNode)); // Update all, the night
        Assert.False(HostRestartRules.Touches(7, 9, onNode)); // an app on this computer goes on
        Assert.True(HostRestartRules.Touches(null, 9, onNode)); // this computer stops everything
    }

    [Fact]
    public void Only_this_computer_locks_the_update_screen()
    {
        var settings = new UpdateSettings { Host = Host() };
        var node = Host(name: "vm1");
        node.RestartRequestedAt = Now.AddSeconds(-5);
        node.RestartPending = true;
        node.RunUnit = "matdock-host-update-2";
        node.RunStartedAt = Now.AddMinutes(-2);
        settings.SetHost(7, node);
        Assert.True(node.Restarting(Now) && node.Installing(Now));

        // a node that restarts and installs, and the night in its part: nothing locks
        var night = new UpdateJobInfo(3, AutoUpdate.JobTitle, JobStatus.Running, AutoUpdate.NodeSection("vm1") + "\n2 upgraded, 0 newly installed\nUnpacking libc6:amd64 (2.0)\n", null, null);
        var view = UpdateScreen.Build(new UpdateScreenInput { NowUtc = Now, Settings = settings, NightJob = night });
        Assert.False(view.Active);
        Assert.Null(view.Ended); // and no end is told for a node either

        // this computer's restart does
        settings.Host.RestartRequestedAt = Now.AddSeconds(-5);
        settings.Host.RestartPending = true;
        Assert.Equal(UpdateScreenKind.Restart, UpdateScreen.Build(new UpdateScreenInput { NowUtc = Now, Settings = settings }).Kind);
    }

    // ------------------------------------------------------------------ notifications

    [Fact]
    public void A_notification_per_node_names_it()
    {
        var (known, input) = SystemSignals.HostUpdateSignal(Host(pending: 5, security: 2, name: "vm1"), 7);
        Assert.True(known);
        Assert.Equal(("The node vm1 has security updates", NotificationSeverity.Warning, "update.host:7"), (input!.Title, input.Severity, input.DedupeKey));
        Assert.Contains("5 updates, 2 for security", input.Text, StringComparison.Ordinal);

        Assert.Equal("The node vm1 has updates", SystemSignals.HostUpdateSignal(Host(pending: 5, name: "vm1"), 7).Input!.Title);
        Assert.Equal("The node vm1 needs a restart", SystemSignals.HostUpdateSignal(Host(reboot: true, name: "vm1"), 7).Input!.Title);
        var failed = Host(pending: 5, name: "vm1");
        failed.RunUnit = "u";
        failed.RunFinished = true;
        failed.RunExitCode = 100;
        var failure = SystemSignals.HostUpdateSignal(failed, 7).Input!;
        Assert.Equal(("The update of the node vm1 did not work", NotificationSeverity.Error), (failure.Title, failure.Severity));
        Assert.Contains("apt-get ended with 100", failure.Text, StringComparison.Ordinal);

        // nothing waits: resolved; offline: what was told stays
        Assert.Equal((true, (NotificationInput?)null), SystemSignals.HostUpdateSignal(Host(name: "vm1"), 7));
        var offline = Host(pending: 5, name: "vm1");
        offline.Offline(Now);
        Assert.False(SystemSignals.HostUpdateSignal(offline, 7).Known);

        // this computer keeps its key
        var local = SystemSignals.HostUpdateSignal(Host(pending: 1, security: 1), null).Input!;
        Assert.Equal(("This computer has security updates", "update.host"), (local.Title, local.DedupeKey));
        Assert.Equal("update.host:12", SystemSignals.HostSignalKey(12));
    }

    // ------------------------------------------------------------------ the calls of MatDock

    [Fact]
    public async Task Every_call_about_a_node_carries_its_environment_and_an_offline_node_is_not_asked()
    {
        var matdock = new FakeMatDock();
        var config = Config();
        var client = new MatDockClient(new Locator(), new Factory(matdock));
        var nodes = new NodeService(client, null!, new MemoryCache(new MemoryCacheOptions()), NullLogger<NodeService>.Instance);
        var host = new HostUpdateService(client, config, NullLogger<HostUpdateService>.Instance, new HostRestartSimulation(Options.Create(new MatOSOptions())), nodes);

        var vm1 = await host.ReadAsync(7);
        Assert.Contains("GET host/updates?environment=7", matdock.Seen);
        Assert.Equal(("vm1", 3), (vm1.Name, vm1.Pending));
        Assert.Equal(3, (await config.GetAsync()).Updates.HostOf(7).Pending); // kept per node

        var vm2 = await host.ReadAsync(8);
        Assert.Equal(HostReach.Offline, vm2.Reach);
        Assert.DoesNotContain(matdock.Seen, s => s.Contains("environment=8", StringComparison.Ordinal));

        var lines = new List<string>();
        await host.CheckAsync(lines.Add, CancellationToken.None, 7);
        Assert.Contains("POST host/updates/check?environment=7", matdock.Seen);
        Assert.Contains("Looking for updates of vm1 ...", lines);
        await host.CheckAsync(lines.Add, CancellationToken.None, 8);
        Assert.Contains("vm2 is offline: it is not asked.", lines);

        await host.InstallAsync(lines.Add, CancellationToken.None, 7);
        Assert.Contains("POST host/updates/apply?environment=7", matdock.Seen);

        await host.RestartAsync(CancellationToken.None, 7);
        Assert.Contains("POST host/reboot?environment=7", matdock.Seen);
        Assert.NotNull((await config.GetAsync()).Updates.HostOf(7).RestartRequestedAt);
        Assert.Null((await config.GetAsync()).Updates.Host.RestartRequestedAt); // this computer is not the one that restarts

        await host.ReadAsync(CancellationToken.None);
        Assert.Contains("GET host/updates", matdock.Seen); // this computer: no environment

        // the nodes are read one after the other, and a node MatDock does not list any more is forgotten
        await config.UpdateAsync(c => c.Updates.Nodes["99"] = new HostUpdateState { Name = "gone" });
        Assert.True((await config.GetAsync()).Updates.Nodes.ContainsKey("99"));
        var read = await host.ReadNodesAsync(await nodes.ListAsync());
        Assert.Equal(["vm1", "vm2"], read.Select(r => r.Node.Name));
        var kept = (await config.GetAsync()).Updates;
        Assert.False(kept.Nodes.ContainsKey("99"));
        Assert.NotNull(kept.NodesReadAt);
    }

    [Fact]
    public async Task A_simulated_node_restart_never_asks_MatDock_and_is_its_own()
    {
        var matdock = new FakeMatDock();
        var config = Config();
        var client = new MatDockClient(new Locator(), new Factory(matdock));
        var nodes = new NodeService(client, null!, new MemoryCache(new MemoryCacheOptions()), NullLogger<NodeService>.Instance);
        var simulation = new HostRestartSimulation(Options.Create(new MatOSOptions { SimulateHostRestart = true }));
        var host = new HostUpdateService(client, config, NullLogger<HostUpdateService>.Instance, simulation, nodes);

        await host.RestartAsync(CancellationToken.None, 7);
        Assert.DoesNotContain(matdock.Seen, s => s.Contains("host/reboot", StringComparison.Ordinal));
        Assert.True((await host.ReadAsync(7)).Restarting(DateTime.UtcNow));
        Assert.False((await host.ReadAsync(CancellationToken.None)).Restarting(DateTime.UtcNow)); // this computer is not restarting

        var local = new HostUpdateState { Reach = HostReach.Ok };
        simulation.Apply(local, DateTime.UtcNow);
        Assert.False(local.RestartPending);
        var node = new HostUpdateState { Reach = HostReach.Ok };
        simulation.Apply(node, DateTime.UtcNow, 7);
        Assert.True(node.RestartPending);
    }

    private static SystemConfigService Config()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        return new SystemConfigService(new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance), new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
    }

    /// <summary>A MatDock with this machine, vm1 (7, online, Debian) and vm2 (8, offline); it answers about the host of each and takes a check, an upgrade and a restart.</summary>
    private sealed class FakeMatDock : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", string.Empty, StringComparison.Ordinal) + request.RequestUri.Query;
            if (request.Content is not null)
            {
                await request.Content.ReadAsStringAsync(cancellationToken);
            }

            Seen.Add($"{request.Method} {path}");
            var json = path switch
            {
                "environments" => """
                    [ { "id": 1, "name": "local", "type": "local", "status": "online", "enabled": true },
                      { "id": 7, "name": "vm1", "type": "ssh", "host": "10.0.0.7", "status": "online", "enabled": true, "managedBy": "matos" },
                      { "id": 8, "name": "vm2", "type": "ssh", "host": "10.0.0.8", "status": "offline", "enabled": true, "managedBy": "matos" } ]
                    """,
                "host/updates" => """{"supported":true,"checkedAt":"2026-12-07T11:00:00Z","os":"Debian GNU/Linux 13 (trixie)","apt":true,"pending":0,"security":0}""",
                "host/updates?environment=7" => """{"supported":true,"checkedAt":"2026-12-07T11:00:00Z","os":"Debian GNU/Linux 12 (bookworm)","apt":true,"pending":3,"security":1}""",
                "host/updates/check?environment=7" => """{"operationId":"op-check"}""",
                "host/updates/apply?environment=7" => """{"operationId":"op-apply","unit":"matdock-host-update-7"}""",
                "host/updates/runs/matdock-host-update-7?environment=7" => """{"finished":true,"exitCode":0,"log":""}""",
                "host/reboot?environment=7" =>"""{"environment":"vm1","restartsAt":"2026-12-07T12:00:15Z"}""",
                "operations/op-check?offset=0" => """{"finished":true,"status":"succeeded","result":{}}""",
                "operations/op-apply?offset=0" => """{"finished":true,"status":"succeeded","result":{"exitCode":0}}""",
                _ => null,
            };
            return json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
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
