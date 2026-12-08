using System.Collections.Concurrent;
using System.Text.Json;
using MatOS.Core.Apps;
using MatOS.Core.Backups;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Notifications;

/// <summary>
/// MatOS's own notifications (docs/ARCHITECTURE.md "Notifications"): a look every few minutes at what the pages show anyway, and a notification for what needs
/// the administrator: a backup that failed, a newer MatOS or updates of this computer, an app or engine that is down (two looks in a row, not while a job
/// works on it), the apps not reached from the internet, a certificate Matcad warns about, a node that cannot be reached, a DNS record Matddns could not update
/// or a zone whose TTL is too long. What is over is resolved, so it
/// comes again as a new one when it happens again. The keys are stable (<c>app.down:&lt;slug&gt;</c>), so a look that finds the same thing merges into it.
/// </summary>
public sealed class SystemSignals
{
    /// <summary>How far back a failed backup is still told about (a first look after an update tells the last day, not the whole history).</summary>
    public static readonly TimeSpan BackupWindow = TimeSpan.FromDays(1);

    /// <summary>How many looks in a row an app has to be down before it is told.</summary>
    public const int DownStrikes = 2;

    private readonly MatOSDbContext _db;
    private readonly NotificationHub _hub;
    private readonly SystemConfigService _config;
    private readonly IServiceProvider _services;
    private readonly SignalMemory _memory;

    public SystemSignals(MatOSDbContext db, NotificationHub hub, SystemConfigService config, IServiceProvider services, SignalMemory memory)
    {
        _db = db;
        _hub = hub;
        _config = config;
        _services = services;
        _memory = memory;
    }

    /// <summary>One look at everything. Each part on its own: one that cannot be asked (MatDock does not answer) leaves the others.</summary>
    public async Task CheckAsync(Action<string> warn, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        if (!config.WizardCompleted)
        {
            return;
        }

        foreach (var (name, part) in new (string, Func<SystemConfig, CancellationToken, Task>)[]
                 {
                     ("backups", BackupsAsync), ("updates", UpdatesAsync), ("apps", AppsAsync), ("reach", ReachAsync), ("certificates", CertificatesAsync), ("nodes", NodesAsync), ("DNS records", DnsAsync),
                 })
        {
            try
            {
                await part(config, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                warn($"The look at the {name} failed: {ex.Message}");
            }
        }
    }

    private async Task BackupsAsync(SystemConfig config, CancellationToken ct)
    {
        var since = DateTime.UtcNow - BackupWindow;
        var backups = _services.GetRequiredService<BackupHub>();
        foreach (var backup in (await backups.ListAsync(ct)).Where(b => b.Status == BackupStatus.Failed && b.CreatedUtc >= since))
        {
            await _hub.RaiseAsync(new NotificationInput(NotificationKinds.BackupFailed, NotificationSeverity.Error,
                $"The backup of {backup.Subject} failed",
                string.IsNullOrWhiteSpace(backup.Error) ? $"Started {backup.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}." : backup.Error,
                "/Backups", "backup:" + backup.Id), ct);
        }

        // A plan whose last run failed (also one of volumes only, which leaves no failed backup behind); its next good run resolves it.
        var open = await _hub.OpenKeysAsync(NotificationHub.Self, "plan:", ct);
        foreach (var plan in await backups.ListPlansAsync(ct))
        {
            var key = "plan:" + plan.Id;
            if (plan.LastRun is { Ok: false } run && run.AtUtc >= since)
            {
                await _hub.RaiseAsync(new NotificationInput(NotificationKinds.BackupFailed, NotificationSeverity.Error,
                    $"The backup plan {plan.Name} failed",
                    string.IsNullOrWhiteSpace(run.Message) ? $"Its run of {run.AtUtc.ToLocalTime():yyyy-MM-dd HH:mm} failed." : run.Message,
                    "/Backups", key), ct);
                open.Remove(key);
            }
            else if (plan.LastRun is { Ok: true } && open.Remove(key))
            {
                await _hub.ResolveAsync(NotificationHub.Self, key, ct);
            }
        }
    }

    private async Task UpdatesAsync(SystemConfig config, CancellationToken ct)
    {
        var updates = config.Updates;
        var open = await _hub.OpenKeysAsync(NotificationHub.Self, "update.matos:", ct);
        if (updates.Check is { Available: true } check && updates.Pending is null)
        {
            var key = "update.matos:" + (check.RemoteDigest ?? "new");
            await _hub.RaiseAsync(new NotificationInput(NotificationKinds.UpdateAvailable, NotificationSeverity.Info, "A newer MatOS is there",
                updates.EffectiveMode == Updates.UpdateMode.All ? "The automatic updates install it in the night." : "Settings, Updates installs it.",
                "/Settings/Updates", key), ct);
            open.Remove(key);
        }

        foreach (var stale in open)
        {
            await _hub.ResolveAsync(NotificationHub.Self, stale, ct);
        }

        // The operating system of this computer and of each node (docs/ARCHITECTURE.md "The updates of this computer"): one notification per computer, naming
        // it; a computer MatOS cannot ask now (a node offline, MatDock away) keeps what it had. A node MatDock does not list any more is resolved.
        await HostSignalAsync(updates.Host, null, ct);
        var openNodes = await _hub.OpenKeysAsync(NotificationHub.Self, NodeSignalPrefix, ct);
        foreach (var (key, state) in updates.Nodes)
        {
            if (long.TryParse(key, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var node))
            {
                await HostSignalAsync(state, node, ct);
                openNodes.Remove(HostSignalKey(node));
            }
        }

        foreach (var stale in openNodes)
        {
            await _hub.ResolveAsync(NotificationHub.Self, stale, ct);
        }

        // The apps and engines with something new that are looked for (docs/ARCHITECTURE.md "The updates of the apps"): one notification for what waits now,
        // told again only when that changes (the key names the apps and their targets); resolved once nothing waits.
        // An app built on this machine has nothing in a registry: a state kept before that rule must not be told as an update (AppUpdateState.BuiltHere).
        await _services.GetRequiredService<Updates.AppUpdateService>().KeepBuiltHereAsync(ct);
        updates = (await _services.GetRequiredService<Configuration.SystemConfigService>().GetAsync(ct)).Updates;
        var installed = await _db.InstalledApps.AsNoTracking().Select(a => new { a.Id, a.Name }).ToListAsync(ct);
        var waiting = installed.Where(a => Updates.AppUpdateRules.Waiting(updates, [a.Id]).Count > 0).ToList();
        var openApps = await _hub.OpenKeysAsync(NotificationHub.Self, "update.apps:", ct);
        if (waiting.Count > 0)
        {
            var key = "update.apps:" + Updates.AppUpdateRules.WaitingKey(updates, waiting.Select(a => a.Id));
            var names = string.Join(", ", waiting.Select(a => a.Name));
            var night = waiting.Any(a => Updates.AppUpdatePolicy.Effective(updates, a.Id) == Updates.AppUpdatePolicy.Auto);
            await _hub.RaiseAsync(new NotificationInput(NotificationKinds.UpdateAvailable, NotificationSeverity.Info,
                waiting.Count == 1 ? $"An update for {names}" : $"Updates for {waiting.Count} apps",
                (waiting.Count == 1 ? string.Empty : names + ". ") + (night ? "The automatic updates install them in the night; Settings, Updates does it now." : "Settings, Updates installs them."),
                "/Settings/Updates", key), ct);
            openApps.Remove(key);
        }

        foreach (var stale in openApps)
        {
            await _hub.ResolveAsync(NotificationHub.Self, stale, ct);
        }

        // MatOS updated itself (the report of the helper after the restart): told once per update.
        if (updates.Last is { } last && DateTime.UtcNow - last.At < TimeSpan.FromDays(2))
        {
            await _hub.RaiseAsync(new NotificationInput(NotificationKinds.UpdateInstalled,
                last.IsSuccess ? NotificationSeverity.Success : NotificationSeverity.Error,
                last.IsSuccess ? $"MatOS was updated{(last.ToVersion is { Length: > 0 } to ? " to " + to : string.Empty)}" : "The update of MatOS did not work",
                last.Message, "/Settings/Updates", $"update.self:{last.At.Ticks}"), ct);
        }
    }

    /// <summary>The key of the notification about the updates of this computer (null) or a node.</summary>
    public static string HostSignalKey(long? node) => node is { } id ? NodeSignalPrefix + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "update.host";

    private const string NodeSignalPrefix = "update.host:";

    /// <summary>
    /// What the state of the updates of a computer tells an administrator, pure (docs/ARCHITECTURE.md "Notifications"): <c>Known</c> false when MatOS could not
    /// ask now (a node offline, MatDock away: what was told stays); else the notification (the most important first: a failed install, security updates, a
    /// restart, updates that wait), or null when nothing waits (what was told is resolved). The words name the node.
    /// </summary>
    public static (bool Known, NotificationInput? Input) HostUpdateSignal(Updates.HostUpdateState state, long? node)
    {
        if (state.Reach != Updates.HostReach.Ok)
        {
            return (false, null);
        }

        if (!state.Supported || state.CheckedAt is null || !state.Apt)
        {
            return (true, null);
        }

        var who = node is null ? "This computer" : $"The node {state.Name ?? $"Node {node}"}";
        var where = node is null ? "this computer" : $"the node {state.Name ?? $"Node {node}"}";
        NotificationInput Input(NotificationSeverity severity, string title, string text)
            => new(NotificationKinds.UpdateAvailable, severity, title, text, "/Settings/Updates", HostSignalKey(node));

        if (state.LastRunFailed)
        {
            return (true, Input(NotificationSeverity.Error, $"The update of {where} did not work",
                (state.RunExitCode is { } code ? $"apt-get ended with {code}." : "The update did not report back.") + " Settings, Updates shows its log and tries again."));
        }

        if (state.Error is not null)
        {
            return (true, null);
        }

        if (state.Security > 0)
        {
            return (true, Input(NotificationSeverity.Warning, $"{who} has security updates",
                $"{state.Summary}. Settings, Updates installs them."));
        }

        if (state.RebootRequired)
        {
            return (true, Input(NotificationSeverity.Warning, $"{who} needs a restart",
                "An update is finished only after a restart. Settings, Updates restarts it."));
        }

        return state.Pending > 0
            ? (true, Input(NotificationSeverity.Info, $"{who} has updates", $"{state.Summary}. Settings, Updates installs them."))
            : (true, null);
    }

    private async Task HostSignalAsync(Updates.HostUpdateState state, long? node, CancellationToken ct)
    {
        var (known, input) = HostUpdateSignal(state, node);
        if (input is not null)
        {
            await _hub.RaiseAsync(input, ct);
        }
        else if (known)
        {
            await _hub.ResolveAsync(NotificationHub.Self, HostSignalKey(node), ct);
        }
    }

    private async Task AppsAsync(SystemConfig config, CancellationToken ct)
    {
        var apps = await _db.InstalledApps.AsNoTracking().Where(a => a.Lifecycle == AppLifecycle.Installed && a.NodeId == null).ToListAsync(ct);
        var runtimes = await _services.GetRequiredService<AppService>().GetRuntimesAsync(ct);
        if (runtimes.Count == 0 && apps.Count > 0)
        {
            // Not one container answered (Docker or MatDock cannot be asked right now): that says nothing about the apps.
            return;
        }

        var busy = await _db.Jobs.AsNoTracking().Where(j => j.AppId != null && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running)).Select(j => j.AppId!.Value).ToListAsync(ct);
        foreach (var app in apps)
        {
            var key = "app.down:" + app.Slug;
            var state = runtimes.TryGetValue(app.Slug, out var runtime) ? runtime.State : RuntimeState.Missing;
            var down = IsDown(state) && !busy.Contains(app.Id);
            if (_memory.Strike(key, down) >= DownStrikes)
            {
                var what = app.IsCore ? "The engine" : "The app";
                await _hub.RaiseAsync(new NotificationInput(NotificationKinds.AppDown, app.IsCore ? NotificationSeverity.Error : NotificationSeverity.Warning,
                    $"{app.Name} is down",
                    state == RuntimeState.Missing ? $"{what} has no containers." : $"{what} needs attention: {runtime?.Summary ?? "it does not run"}.",
                    $"/Apps/Details?id={app.Id}", key), ct);
            }
            else if (!down)
            {
                await _hub.ResolveAsync(NotificationHub.Self, key, ct);
            }
        }
    }

    /// <summary>An app is down when its containers are gone or one of them is broken; one a person stopped is not.</summary>
    public static bool IsDown(RuntimeState state) => state is RuntimeState.Missing or RuntimeState.Unhealthy;

    private async Task ReachAsync(SystemConfig config, CancellationToken ct)
    {
        if (config.Reach is { Status: ReachCheck.Home } reach && !string.IsNullOrWhiteSpace(config.BaseDomain))
        {
            await _hub.RaiseAsync(new NotificationInput(NotificationKinds.ReachFailed, NotificationSeverity.Warning, "Your apps are reached only at home",
                $"The check of {reach.CheckedAt.ToLocalTime():yyyy-MM-dd HH:mm} found the web ports closed and no tunnel. Settings, Address checks again.",
                "/Settings/Address", "reach"), ct);
        }
        else if (config.Reach is { Status: ReachCheck.Anywhere })
        {
            await _hub.ResolveAsync(NotificationHub.Self, "reach", ct);
        }
    }

    private async Task CertificatesAsync(SystemConfig config, CancellationToken ct)
    {
        var matcad = await _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.CatalogId == EngineIds.Matcad && a.Lifecycle == AppLifecycle.Installed, ct);
        if (matcad is null)
        {
            return;
        }

        var state = await _services.GetRequiredService<PlatformClient>().GetStateAsync(matcad, ct);
        foreach (var (signal, title) in CertificateSignals(state))
        {
            var key = "certificate:" + signal.Key;
            if (signal.Level is "warn" or "error")
            {
                await _hub.RaiseAsync(new NotificationInput(NotificationKinds.Certificate, signal.Level == "error" ? NotificationSeverity.Error : NotificationSeverity.Warning,
                    title, signal.Text, $"/Engines?id={EngineIds.Matcad}", key), ct);
            }
            else if (signal.Level == "ok")
            {
                await _hub.ResolveAsync(NotificationHub.Self, key, ct);
            }
        }
    }

    /// <summary>A level and words of Matcad's state about its certificates.</summary>
    public sealed record CertificateSignal(string Key, string? Level, string Text);

    /// <summary>What Matcad's platform state says of its certificates (<c>certificateExpiry</c>, <c>certificateErrors</c>), with the title of a notification.</summary>
    public static List<(CertificateSignal Signal, string Title)> CertificateSignals(IReadOnlyDictionary<string, PlatformValue> state)
    {
        var result = new List<(CertificateSignal, string)>();
        if (state.TryGetValue("certificateExpiry", out var expiry))
        {
            var when = expiry.Value.ValueKind == JsonValueKind.String && DateTimeOffset.TryParse(expiry.Value.GetString(), out var at) ? at : (DateTimeOffset?)null;
            var text = expiry.Text ?? (when is { } w ? $"The first certificate ends on {w.ToLocalTime():yyyy-MM-dd}. Matcad renews them itself; if it cannot, look at its certificates." : "Look at Matcad's certificates.");
            result.Add((new CertificateSignal("expiry", expiry.Level?.Trim().ToLowerInvariant(), text), "A certificate is close to its end"));
        }

        if (state.TryGetValue("certificateErrors", out var errors))
        {
            var count = errors.Value.ValueKind == JsonValueKind.Number && errors.Value.TryGetInt32(out var n) ? n : 0;
            result.Add((new CertificateSignal("errors", errors.Level?.Trim().ToLowerInvariant(), errors.Text ?? $"{count} certificate{(count == 1 ? "" : "s")} could not be made."),
                "Matcad could not make a certificate"));
        }

        return result;
    }

    /// <summary>The key of the notification about the records Matddns could not update (one for all of them; its words name them).</summary>
    public const string DnsRecordsKey = "dns.records";

    private const string ZoneTtlPrefix = "dns.ttl:";

    /// <summary>
    /// The records of MatOS in Matddns (docs/ARCHITECTURE.md "Notifications"): one notification naming every record whose last update failed and the reason the
    /// provider gave, resolved once they all succeed again; and a warning per zone whose TTL Matddns read above <see cref="DnsProviders.MaxZoneTtl"/>
    /// (Netcup's default is a day: a new address arrives that late). Without Matddns nothing is asked and nothing is resolved.
    /// </summary>
    private async Task DnsAsync(SystemConfig config, CancellationToken ct)
    {
        var matddns = _services.GetRequiredService<MatddnsClient>();
        if (!await matddns.IsInstalledAsync(ct))
        {
            return;
        }

        if (DnsRecordsSignal(await matddns.RuleStatesAsync(ct)) is { } failed)
        {
            await _hub.RaiseAsync(failed, ct);
        }
        else
        {
            await _hub.ResolveAsync(NotificationHub.Self, DnsRecordsKey, ct);
        }

        var open = await _hub.OpenKeysAsync(NotificationHub.Self, ZoneTtlPrefix, ct);
        var provider = config.UsesHostedAddress ? null : DnsProviders.Find(config.Dns.Provider);
        foreach (var signal in ZoneTtlSignals(await matddns.ZoneTtlsAsync(DnsPublisher.GroupName, Mattiverse.GroupName, ct), provider))
        {
            await _hub.RaiseAsync(signal, ct);
            open.Remove(signal.DedupeKey!);
        }

        foreach (var stale in open)
        {
            await _hub.ResolveAsync(NotificationHub.Self, stale, ct);
        }
    }

    /// <summary>
    /// What the rules of Matddns tell an administrator, pure: null when no rule of MatOS (<c>managedBy</c>) failed its last run, else one notification that names
    /// the records with the reasons (<see cref="MatddnsRuleState.Describe"/>).
    /// </summary>
    public static NotificationInput? DnsRecordsSignal(IEnumerable<MatddnsRuleState> rules)
    {
        var failed = rules.Where(r => Owner.IsOurs(r.ManagedBy) && r.Failed).ToList();
        if (failed.Count == 0)
        {
            return null;
        }

        var hosts = failed.Select(r => r.Hostname ?? r.Id).Distinct().ToList();
        return new NotificationInput(NotificationKinds.Dns, NotificationSeverity.Error,
            hosts.Count == 1 ? $"The DNS record {hosts[0]} could not be updated" : $"{hosts.Count} DNS records could not be updated",
            $"{MatddnsRuleState.Describe(failed)}. Matddns tries again every five minutes; if the account is wrong, correct it in Settings, General.",
            $"/Engines?id={EngineIds.Matddns}", DnsRecordsKey);
    }

    /// <summary>
    /// A warning per zone whose TTL is above <see cref="DnsProviders.MaxZoneTtl"/>, pure: the records keep an old address that long after the internet address
    /// changed. The words say where to set 300 seconds (Netcup: its CCP).
    /// </summary>
    public static List<NotificationInput> ZoneTtlSignals(IEnumerable<ZoneTtl> zones, DnsProvider? provider)
    {
        var where = provider?.Id == "netcup" ? "in Netcup's CCP (Domains, DNS)" : $"at {provider?.Name ?? "your DNS provider"}";
        return zones.Where(z => z.Ttl > DnsProviders.MaxZoneTtl)
            .Select(z => new NotificationInput(NotificationKinds.Dns, NotificationSeverity.Warning,
                $"The zone {z.Zone} keeps its addresses for {Duration(z.Ttl)}",
                $"When your internet address changes, visitors reach the old one for up to {Duration(z.Ttl)}. Set the TTL of the zone to 300 seconds {where}.",
                "/Settings", ZoneTtlPrefix + z.Zone))
            .ToList();
    }

    private static string Duration(int seconds)
        => seconds % 86400 == 0 ? $"{seconds / 86400} day{(seconds == 86400 ? "" : "s")}"
            : seconds % 3600 == 0 ? $"{seconds / 3600} hours"
            : $"{seconds / 60} minutes";

    private async Task NodesAsync(SystemConfig config, CancellationToken ct)
    {
        var nodes = await _services.GetRequiredService<NodeService>().ListAsync(ct, fresh: true);
        foreach (var node in nodes.Where(n => !n.IsLocal))
        {
            var key = "node.down:" + node.Id;
            var down = node.Enabled && !node.IsOnline;
            if (_memory.Strike(key, down) >= DownStrikes)
            {
                await _hub.RaiseAsync(new NotificationInput(NotificationKinds.NodeDown, NotificationSeverity.Error, $"The node {node.Name} cannot be reached",
                    node.Message ?? $"MatDock reports it as {node.StatusText.ToLowerInvariant()}. Its apps do not run until it is back.",
                    $"/Settings/Node?id={node.Id}", key), ct);
            }
            else if (!down)
            {
                await _hub.ResolveAsync(NotificationHub.Self, key, ct);
            }
        }
    }
}

/// <summary>How many looks in a row each thing was bad (a singleton): an app that restarts once is no notification.</summary>
public sealed class SignalMemory
{
    private readonly ConcurrentDictionary<string, int> _strikes = new(StringComparer.Ordinal);

    /// <summary>Counts one look: bad adds one, good starts again at none. Returns the looks in a row it was bad.</summary>
    public int Strike(string key, bool bad) => bad ? _strikes.AddOrUpdate(key, 1, (_, n) => n + 1) : _strikes.AddOrUpdate(key, 0, (_, _) => 0);
}

/// <summary>Runs <see cref="SystemSignals"/> five minutes after the start and then every five minutes.</summary>
public sealed class NotificationWatcher : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NotificationWatcher> _logger;

    public NotificationWatcher(IServiceScopeFactory scopes, ILogger<NotificationWatcher> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(Every, stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<SystemSignals>().CheckAsync(m => _logger.LogInformation("{Message}", m), stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "The look for MatOS's own notifications failed.");
                }

                await Task.Delay(Every, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }
}
