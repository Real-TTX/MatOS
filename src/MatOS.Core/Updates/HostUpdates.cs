using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Jobs;
using MatOS.Core.Nodes;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Updates;

/// <summary>Whether MatOS could ask about the updates of a computer (<see cref="HostUpdateState.Reach"/>).</summary>
public static class HostReach
{
    /// <summary>MatDock answered.</summary>
    public const string Ok = "ok";

    /// <summary>MatDock answers, but its version has no updates of the host yet (an API before version 7).</summary>
    public const string Outdated = "outdated";

    /// <summary>MatDock is not there or did not answer.</summary>
    public const string Unavailable = "unavailable";

    /// <summary>A node MatDock does not reach now (offline or switched off): it is not asked, so a VM that is down never slows a page.</summary>
    public const string Offline = "offline";
}

/// <summary>
/// The computer whose operating system is meant (docs/ARCHITECTURE.md "The updates of this computer"): this computer (<see cref="Node"/> null), or a node by
/// MatDock's id of its environment, with its name and whether MatDock reaches it now.
/// </summary>
public sealed record HostTarget(long? Node, string Name, bool Online = true)
{
    /// <summary>The computer MatOS runs on.</summary>
    public static HostTarget Local { get; } = new(null, "This computer");

    public bool IsLocal => Node is null;

    /// <summary>How a sentence names it: <c>this computer</c>, or the name of the node.</summary>
    public string Words => IsLocal ? "this computer" : Name;

    /// <summary>How a heading names it: <c>This computer</c>, or the name of the node.</summary>
    public string Title => IsLocal ? "This computer" : Name;

    /// <summary>A node from MatDock's list (this machine is <see cref="Local"/>).</summary>
    public static HostTarget Of(NodeInfo node) => node.IsLocal ? Local : new HostTarget(node.Id, node.Name, node.IsOnline);
}

/// <summary>
/// The updates of the operating system of a computer as MatOS last saw them, read from MatDock (docs/ARCHITECTURE.md "The updates of this computer"): what its
/// last check found, the last upgrade MatOS started and a restart it asked for. This computer's is <c>SystemConfig.Updates.Host</c>, a node's is in
/// <c>SystemConfig.Updates.Nodes</c> by its id. Kept so the home screen's mark and the menu's badge need no request.
/// </summary>
public sealed class HostUpdateState
{
    /// <summary>How long a restart may take before MatOS stops waiting for the computer on the page.</summary>
    public static readonly TimeSpan RestartWait = TimeSpan.FromMinutes(15);

    /// <summary>How long an upgrade counts as running when nobody saw its end (MatDock follows it for 30 minutes).</summary>
    public static readonly TimeSpan RunWait = TimeSpan.FromMinutes(45);

    /// <summary>The name of the node as MatOS last read it; null for this computer.</summary>
    public string? Name { get; set; }

    /// <summary>When MatOS last asked MatDock (UTC).</summary>
    public DateTime? ReadAt { get; set; }

    /// <summary><see cref="HostReach"/>.</summary>
    public string Reach { get; set; } = HostReach.Unavailable;

    /// <summary>Why MatOS could not ask (with <see cref="HostReach.Unavailable"/>).</summary>
    public string? ReachError { get; set; }

    /// <summary>MatDock can look at this host (not another MatDock's).</summary>
    public bool Supported { get; set; }

    /// <summary>When MatDock last looked at the host (UTC); null before its first look.</summary>
    public DateTime? CheckedAt { get; set; }

    /// <summary>The name of the operating system (<c>Debian GNU/Linux 13 (trixie)</c>).</summary>
    public string? Os { get; set; }

    /// <summary>The host has apt: MatOS can update it. Without (Docker Desktop, Alpine) it says who does.</summary>
    public bool Apt { get; set; }

    public bool ListsStale { get; set; }

    public int Pending { get; set; }

    public int Security { get; set; }

    public bool RebootRequired { get; set; }

    public string? DockerVersion { get; set; }

    public string? DockerTarget { get; set; }

    /// <summary>What the check could not do (the host's message).</summary>
    public string? Error { get; set; }

    /// <summary>The upgrade MatOS started last (MatDock's systemd unit on the host), so its end is found after a restart of Docker and MatOS too.</summary>
    public string? RunUnit { get; set; }

    public DateTime? RunStartedAt { get; set; }

    public bool RunFinished { get; set; }

    public int? RunExitCode { get; set; }

    /// <summary>When MatOS asked for a restart of this computer (UTC).</summary>
    public DateTime? RestartRequestedAt { get; set; }

    /// <summary>MatDock still remembers the restart (it has not restarted with the computer yet).</summary>
    public bool RestartPending { get; set; }

    /// <summary>The things MatOS can do here: MatDock answers about a host with apt that it could check.</summary>
    [JsonIgnore]
    public bool Manageable => Reach == HostReach.Ok && Supported && CheckedAt is not null && Apt && Error is null;

    /// <summary>The last upgrade MatOS started ended and did not work (until a newer one).</summary>
    [JsonIgnore]
    public bool LastRunFailed => RunUnit is not null && RunFinished && RunExitCode is not 0;

    /// <summary>An upgrade MatOS started runs (or nobody saw its end yet, and it is not long ago).</summary>
    public bool Installing(DateTime nowUtc) => RunUnit is not null && !RunFinished && RunStartedAt is { } started && nowUtc - started < RunWait;

    /// <summary>The computer was asked to restart and has not come back yet (MatDock is away, or still remembers the order).</summary>
    public bool Restarting(DateTime nowUtc)
        => RestartRequestedAt is { } asked && nowUtc - asked < RestartWait && (Reach != HostReach.Ok || RestartPending);

    /// <summary>Worth a mark for an administrator: security updates wait, or the computer waits for a restart to finish an update.</summary>
    [JsonIgnore]
    public bool NeedsAttention => Manageable && (Security > 0 || RebootRequired);

    /// <summary>What the mark says (for a screen reader), or null.</summary>
    [JsonIgnore]
    public string? Notice => !NeedsAttention ? null
        : Security > 0 ? (Security == 1 ? $"a security update for {Who}" : $"{Security} security updates for {Who}")
        : $"{Who} needs a restart";

    /// <summary>How a sentence names the computer: <c>this computer</c>, or the name of the node.</summary>
    [JsonIgnore]
    public string Who => Name ?? "this computer";

    /// <summary>Takes over MatDock's answer of <c>GET /api/v1/host/updates</c>.</summary>
    public void Apply(JsonObject view, DateTime nowUtc)
    {
        ReadAt = nowUtc;
        Reach = HostReach.Ok;
        ReachError = null;
        Supported = view["supported"]?.GetValue<bool>() ?? false;
        CheckedAt = view["checkedAt"]?.GetValue<DateTime>().ToUniversalTime();
        Os = view["os"]?.GetValue<string>();
        Apt = view["apt"]?.GetValue<bool>() ?? false;
        ListsStale = view["listsStale"]?.GetValue<bool>() ?? false;
        Pending = view["pending"]?.GetValue<int>() ?? 0;
        Security = view["security"]?.GetValue<int>() ?? 0;
        RebootRequired = view["rebootRequired"]?.GetValue<bool>() ?? false;
        DockerVersion = view["dockerVersion"]?.GetValue<string>();
        DockerTarget = view["dockerTarget"]?.GetValue<string>();
        Error = view["error"]?.GetValue<string>();
        RestartPending = view["rebootRequestedAt"] is not null;
        if (RunUnit is not null && view["lastRun"] is JsonObject run && run["unit"]?.GetValue<string>() == RunUnit && run["finished"]?.GetValue<bool>() == true)
        {
            RunFinished = true;
            RunExitCode = run["exitCode"]?.GetValue<int>();
        }
    }

    /// <summary>MatOS could not ask: <paramref name="outdated"/> when MatDock answered but has no such API.</summary>
    public void Unreachable(bool outdated, string? error, DateTime nowUtc)
    {
        ReadAt = nowUtc;
        Reach = outdated ? HostReach.Outdated : HostReach.Unavailable;
        ReachError = outdated ? null : error;
    }

    /// <summary>A node MatDock does not reach now: not asked; what it last answered stays for the page.</summary>
    public void Offline(DateTime nowUtc)
    {
        ReadAt = nowUtc;
        Reach = HostReach.Offline;
        ReachError = null;
    }

    /// <summary>One line for the page and the log: <c>12 updates, 3 for security · restart needed</c>.</summary>
    [JsonIgnore]
    public string Summary
    {
        get
        {
            if (Pending == 0)
            {
                return RebootRequired ? "Up to date · restart needed" : "Up to date";
            }

            var text = Pending == 1 ? "1 update" : $"{Pending} updates";
            if (Security > 0)
            {
                text += Security == Pending ? (Pending == 1 ? ", for security" : ", all for security") : $", {Security} for security";
            }

            return RebootRequired ? text + " · restart needed" : text;
        }
    }
}

/// <summary>
/// The updates of the operating system of this computer and of every node, through MatDock only (docs/ENGINES.md "MatDock", <c>/host/updates</c>, with
/// <c>?environment=</c> for a node): reading what its last check found, a new check, installing every update (a job; it follows the upgrade on the host even
/// when Docker, MatDock and MatOS restart) and the restart. A node that MatDock does not reach now is not asked (<see cref="HostReach.Offline"/>).
/// </summary>
public sealed class HostUpdateService
{
    public const string InstallJobTitle = "Update this computer";

    public const string CheckJobTitle = "Check this computer for updates";

    /// <summary>How often a job reads the upgrade from the host once MatDock's operation is gone (shorter in tests).</summary>
    public static TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    private readonly MatDockClient _matdock;
    private readonly SystemConfigService _config;
    private readonly ILogger<HostUpdateService> _logger;
    private readonly HostRestartSimulation? _simulation;
    private readonly NodeService? _nodes;

    public HostUpdateService(MatDockClient matdock, SystemConfigService config, ILogger<HostUpdateService> logger, HostRestartSimulation? simulation = null,
        NodeService? nodes = null)
    {
        _matdock = matdock;
        _config = config;
        _logger = logger;
        _simulation = simulation;
        _nodes = nodes;
    }

    /// <summary>A restart only pretends here (Development, <see cref="HostRestartSimulation"/>).</summary>
    public bool Simulated => _simulation?.Enabled == true;

    /// <summary>The job that installs the updates of <paramref name="target"/>: <c>Update this computer</c>, <c>Update the node vm1</c>.</summary>
    public static string InstallTitleOf(HostTarget target) => target.IsLocal ? InstallJobTitle : $"Update the node {target.Name}";

    /// <summary>The job that looks for the updates of <paramref name="target"/>.</summary>
    public static string CheckTitleOf(HostTarget target) => target.IsLocal ? CheckJobTitle : $"Check the node {target.Name} for updates";

    /// <summary>
    /// The computer <paramref name="node"/> stands for: this computer for null, else the node MatDock lists (with whether it reaches it now); null when MatDock
    /// does not know the node (any more).
    /// </summary>
    public async Task<HostTarget?> TargetAsync(long? node, CancellationToken ct = default)
    {
        if (node is null)
        {
            return HostTarget.Local;
        }

        if (_nodes is null)
        {
            return new HostTarget(node, $"Node {node}");
        }

        return await _nodes.FindAsync(node, ct) is { } found ? HostTarget.Of(found) : null;
    }

    /// <summary>Asks MatDock what its last check of this computer found (and how an upgrade MatOS started went) and keeps it; never throws.</summary>
    public Task<HostUpdateState> ReadAsync(CancellationToken ct = default) => ReadAsync(HostTarget.Local, ct);

    /// <summary>As <see cref="ReadAsync(CancellationToken)"/> for this computer (null) or a node; a node MatDock does not know is said so and not kept.</summary>
    public async Task<HostUpdateState> ReadAsync(long? node, CancellationToken ct = default)
    {
        if (await TargetAsync(node, ct) is { } target)
        {
            return await ReadAsync(target, ct);
        }

        var unknown = new HostUpdateState { Name = $"Node {node}" };
        unknown.Unreachable(false, "MatDock does not know this node (any more).", DateTime.UtcNow);
        return unknown;
    }

    /// <summary>Asks MatDock about <paramref name="target"/> (a node it does not reach is not asked) and keeps the answer; never throws.</summary>
    public async Task<HostUpdateState> ReadAsync(HostTarget target, CancellationToken ct = default)
    {
        var node = target.Node;
        var state = (await _config.GetAsync(ct)).Updates.HostOf(node);
        state.Name = target.IsLocal ? null : target.Name;
        var now = DateTime.UtcNow;
        try
        {
            if (!target.Online)
            {
                // MatDock would wait for SSH: a node that is down is said as such, with what it answered last.
                state.Offline(now);
            }
            else if (!await _matdock.IsInstalledAsync(ct))
            {
                state.Unreachable(false, "MatDock is not installed.", now);
            }
            else if (await _matdock.GetHostUpdatesAsync(ct, node) is { } view)
            {
                state.Apply(view, now);
                if (state.RunUnit is { } unit && !state.RunFinished)
                {
                    // MatDock forgot the run (it restarted with Docker): the host still knows how it ended.
                    var (finished, exit, _) = await _matdock.GetHostRunAsync(unit, ct, node);
                    state.RunFinished = finished;
                    state.RunExitCode = exit;
                }
            }
            else
            {
                state.Unreachable(true, null, now);
            }

            _simulation?.Apply(state, now, node);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "MatDock did not say the updates of {Computer}", target.Words);
            state.Unreachable(IsOutdated(ex), ex.Message, now);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "MatDock did not answer for the updates of {Computer}", target.Words);
            state.Unreachable(false, ex.Message, now);
        }

        await SaveAsync(node, state, ct);
        return state;
    }

    /// <summary>
    /// Reads every node of <paramref name="nodes"/> (not this machine) one after the other, never in parallel (the engine clients share the request), and
    /// forgets the state of a node MatDock does not list any more (only when it listed some: an empty list is MatDock not answering).
    /// </summary>
    public async Task<List<(NodeInfo Node, HostUpdateState State)>> ReadNodesAsync(IReadOnlyList<NodeInfo> nodes, CancellationToken ct = default)
    {
        var read = new List<(NodeInfo, HostUpdateState)>();
        foreach (var node in nodes.Where(n => !n.IsLocal))
        {
            read.Add((node, await ReadAsync(HostTarget.Of(node), ct)));
        }

        if (nodes.Count > 0)
        {
            var known = nodes.Where(n => !n.IsLocal).Select(n => UpdateSettings.NodeKey(n.Id)).ToHashSet(StringComparer.Ordinal);
            var config = await _config.GetAsync(ct);
            if (config.Updates.Nodes.Keys.Any(k => !known.Contains(k)))
            {
                await _config.UpdateAsync(c =>
                {
                    foreach (var gone in c.Updates.Nodes.Keys.Where(k => !known.Contains(k)).ToList())
                    {
                        c.Updates.Nodes.Remove(gone);
                    }
                }, ct);
            }
        }

        await _config.UpdateAsync(c => c.Updates.NodesReadAt = DateTime.UtcNow, ct);
        return read;
    }

    /// <summary>MatDock answered, but not with the host's updates: a version before the API had them.</summary>
    public static bool IsOutdated(InvalidOperationException ex)
        => ex.Message.Contains("HTTP 404", StringComparison.Ordinal) || ex.Message.Contains("with JSON", StringComparison.Ordinal);

    /// <summary>Refreshes the package lists of this computer (null) or a node and looks again (a job: a minute is possible). A node that is offline is not asked.</summary>
    public async Task<HostUpdateState> CheckAsync(Action<string> log, CancellationToken ct, long? node = null)
    {
        var target = await TargetAsync(node, ct) ?? throw new InvalidOperationException("MatDock does not know this node (any more).");
        if (!target.Online)
        {
            log($"{target.Name} is offline: it is not asked.");
            return await ReadAsync(target, ct);
        }

        log($"Looking for updates of {target.Words} ...");
        var operation = await _matdock.StartHostCheckAsync(ct, node);
        try
        {
            await _matdock.WaitOperationAsync(operation, log, ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The look for updates of {Computer} failed", target.Words);
            log(ex.Message);
        }

        var state = await ReadAsync(target, ct);
        log(state.Manageable ? $"{target.Title}: {state.Summary}." : state.Error ?? $"{target.Title} cannot be updated by MatOS.");
        return state;
    }

    /// <summary>
    /// Installs every update of this computer (null) or a node (a job). Returns the state afterwards; throws when the upgrade failed. Docker may restart in the
    /// middle (and with it MatDock and MatOS when it is this computer): the upgrade goes on on the host, and the job, or the page after the restart, finds its end there.
    /// </summary>
    public async Task<HostUpdateState> InstallAsync(Action<string> log, CancellationToken ct, long? node = null)
    {
        var target = await TargetAsync(node, ct) ?? throw new InvalidOperationException("MatDock does not know this node (any more).");
        var state = await ReadAsync(target, ct);
        if (state.Installing(DateTime.UtcNow))
        {
            throw new InvalidOperationException($"The updates of {target.Words} are being installed already.");
        }

        if (state.Reach == HostReach.Offline)
        {
            throw new InvalidOperationException($"{target.Name} is offline: its updates wait until MatDock reaches it again.");
        }

        if (!state.Manageable)
        {
            throw new InvalidOperationException(state.Error ?? $"MatOS cannot update {target.Words}.");
        }

        var (operation, unit) = await _matdock.StartHostUpgradeAsync(ct, node);
        state.RunUnit = unit;
        state.RunStartedAt = DateTime.UtcNow;
        state.RunFinished = false;
        state.RunExitCode = null;
        await SaveAsync(node, state, ct);
        log(target.IsLocal
            ? "The updates are installed on this computer itself; if Docker is among them, every app restarts for a moment (MatOS too)."
            : $"The updates are installed on {target.Name} itself; if Docker is among them, its apps restart for a moment.");

        int? exit = null;
        try
        {
            var result = await _matdock.WaitOperationAsync(operation, log, ct);
            exit = result?["exitCode"]?.GetValue<int>();
        }
        catch (InvalidOperationException ex)
        {
            // Failed, or MatDock restarted with Docker and forgot the operation: the host knows.
            _logger.LogWarning(ex, "MatDock lost the update of {Computer}: the host says how it ended", target.Words);
            log(ex.Message);
            exit = await FollowOnHostAsync(unit, node, log, ct);
        }

        state = await ReadAsync(target, ct);
        state.RunFinished = exit is not null || state.RunFinished;
        state.RunExitCode = exit ?? state.RunExitCode;
        await SaveAsync(node, state, ct);
        if (state.RunExitCode is not 0)
        {
            throw new InvalidOperationException(state.RunExitCode is null
                ? "The updates did not report back in time; look again later."
                : $"Installing the updates failed (apt-get ended with {state.RunExitCode}).");
        }

        log($"{target.Title}: {state.Summary}.");
        if (state.RebootRequired)
        {
            log($"{target.Title} needs a restart to finish the update.");
        }

        return state;
    }

    /// <summary>Reads the upgrade from the host until it ended (MatDock may be away for a while: Docker restarts).</summary>
    private async Task<int?> FollowOnHostAsync(string unit, long? node, Action<string> log, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + HostUpdateState.RunWait;
        var shown = 0;
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                var (finished, exit, text) = await _matdock.GetHostRunAsync(unit, ct, node);
                var lines = text.Split('\n');
                foreach (var line in lines.Skip(shown).Where(l => l.Length > 0))
                {
                    log(line);
                }

                shown = Math.Max(shown, lines.Length);
                if (finished)
                {
                    return exit;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "The upgrade {Unit} could not be read yet.", unit);
            }

            await Task.Delay(PollInterval, ct);
        }

        return null;
    }

    /// <summary>
    /// Restarts this computer (null) or a node (MatDock waits a few seconds first). Refused while updates are installed. With <see cref="Simulated"/> MatDock is
    /// never asked: the restart only pretends (<see cref="HostRestartSimulation"/>).
    /// </summary>
    public async Task RestartAsync(CancellationToken ct, long? node = null)
    {
        var target = await TargetAsync(node, ct) ?? throw new InvalidOperationException("MatDock does not know this node (any more).");
        var state = await ReadAsync(target, ct);
        if (state.Installing(DateTime.UtcNow))
        {
            throw new InvalidOperationException(HostRestartRules.InstallingFor(target));
        }

        if (!HostRestartRules.Offered(state))
        {
            throw new InvalidOperationException(HostRestartRules.CannotFor(target));
        }

        if (_simulation is { Enabled: true } simulation)
        {
            simulation.Start(DateTime.UtcNow, node);
            _logger.LogWarning("{Computer} restarts: simulated (Development), MatDock is not asked.", target.Title);
        }
        else
        {
            // Once asked, the order is seen through: a page closed in the middle does not leave a restart that nobody waits for.
            await _matdock.RebootHostAsync(CancellationToken.None, node);
            _logger.LogWarning("{Computer} restarts (asked for over MatOS).", target.Title);
        }

        state.RestartRequestedAt = DateTime.UtcNow;
        state.RestartPending = true;
        try
        {
            await SaveAsync(node, state, CancellationToken.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // The computer restarts regardless (the caller still writes the audit log); only the update screen may not lock for it.
            _logger.LogError(ex, "The restart of {Computer} could not be noted in the settings; it restarts regardless.", target.Words);
        }
    }

    private Task SaveAsync(long? node, HostUpdateState state, CancellationToken ct) => _config.UpdateAsync(c => c.Updates.SetHost(node, state), ct);

    /// <summary>The job of *Install updates* (Settings, Updates) of this computer (null) or a node.</summary>
    public static Func<JobContext, Task> InstallJob(long? node = null)
        => ctx => ctx.Services.GetRequiredService<HostUpdateService>().InstallAsync(ctx.Log, ctx.Cancellation, node);

    /// <summary>The job of *Check now* of this computer (null) or a node.</summary>
    public static Func<JobContext, Task> CheckJob(long? node = null)
        => ctx => ctx.Services.GetRequiredService<HostUpdateService>().CheckAsync(ctx.Log, ctx.Cancellation, node);
}
