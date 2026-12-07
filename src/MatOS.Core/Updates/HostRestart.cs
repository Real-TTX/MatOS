using System.Collections.Concurrent;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatOS.Core.Updates;

/// <summary>How <see cref="HostRestartService.RestartAsync"/> ended.</summary>
public enum HostRestartOutcome
{
    /// <summary>The computer restarts: for this computer the update screen locks every page and waits for it (a node locks nothing).</summary>
    Started = 0,

    /// <summary>Tasks wait or run: the person is asked whether to restart anyway (<see cref="HostRestartAnswer.Jobs"/> names them).</summary>
    AskFirst = 1,

    /// <summary>Not now, or not here (updates are installed, MatDock does not answer); <see cref="HostRestartAnswer.Message"/> says why.</summary>
    Refused = 2,

    /// <summary>MatDock was asked and refused or failed.</summary>
    Failed = 3,
}

/// <summary>A task that waits or runs as the question names it: its job and its words (<c>Back up Vaultwarden</c>, <c>Update all (waiting)</c>).</summary>
public sealed record HostRestartJob(long Id, string Words);

/// <param name="Jobs">The tasks that wait or run (with <see cref="HostRestartOutcome.AskFirst"/>): the person answers with their ids (<c>seen</c>).</param>
public sealed record HostRestartAnswer(HostRestartOutcome Outcome, string Message, IReadOnlyList<HostRestartJob> Jobs)
{
    public static HostRestartAnswer Go { get; } = new(HostRestartOutcome.Started, HostRestartRules.StartedMessage, []);
}

/// <summary>
/// When MatOS restarts a computer (docs/ARCHITECTURE.md "Restart this computer"), pure: this computer or a node, only when MatDock answers about its host; never
/// while its updates are installed or while it restarts already; and while tasks wait or run only when the person says so after seeing them (they are
/// interrupted). For a node the tasks are those of its apps and those of no app (Update all, the night): MatOS itself goes on.
/// </summary>
public static class HostRestartRules
{
    /// <summary>The confirmation, the words of every place that offers it for this computer (Settings, Updates; the menu of MatOS).</summary>
    public const string Confirm = "The computer restarts in a few seconds. MatOS and every app stop and are away for a few minutes; they start again by themselves. "
                                  + "Somebody using an app now loses what they have not saved.";

    public const string StartedMessage = "This computer restarts. MatOS and your apps are away for a few minutes and come back by themselves.";

    public const string CannotMessage = "MatOS cannot restart this computer: MatDock does not answer about it.";

    public const string InstallingMessage = "Updates are being installed on this computer: restart it when they are done.";

    public const string RestartingMessage = "This computer is restarting already.";

    /// <summary>MatOS can restart this computer or a node: MatDock answers about its host (not one another MatDock looks after; a node that is offline is not asked).</summary>
    public static bool Offered(HostUpdateState state) => state.Reach == HostReach.Ok && state.Supported;

    /// <summary>
    /// The confirmation of <paramref name="target"/>: for this computer <see cref="Confirm"/>; for a node it names the apps of MatOS on it that stop
    /// (<paramref name="apps"/>), MatOS itself goes on.
    /// </summary>
    public static string ConfirmFor(HostTarget target, IReadOnlyCollection<string> apps)
        => target.IsLocal ? Confirm
            : $"{target.Name} restarts in a few seconds. "
              + (apps.Count == 0 ? "No app of MatOS runs on it; MatOS goes on. "
                  : $"{(apps.Count == 1 ? "Its app" : "Its apps")} {string.Join(", ", apps)} {(apps.Count == 1 ? "stops and is" : "stop and are")} away for a few minutes and "
                    + $"{(apps.Count == 1 ? "starts" : "start")} again by {(apps.Count == 1 ? "itself" : "themselves")}; MatOS goes on. ")
              + "Somebody using an app on it now loses what they have not saved.";

    public static string StartedFor(HostTarget target)
        => target.IsLocal ? StartedMessage : $"{target.Name} restarts. Its apps are away for a few minutes and come back by themselves.";

    public static string CannotFor(HostTarget target)
        => target.IsLocal ? CannotMessage : $"MatOS cannot restart {target.Name}: it is offline, or MatDock does not answer about it.";

    public static string InstallingFor(HostTarget target)
        => target.IsLocal ? InstallingMessage : $"Updates are being installed on {target.Name}: restart it when they are done.";

    public static string RestartingFor(HostTarget target) => target.IsLocal ? RestartingMessage : $"{target.Name} is restarting already.";

    /// <param name="installJob">An *Update this computer* job (of the node: *Update the node …*) waits or runs.</param>
    /// <param name="jobs">The tasks that wait or run now.</param>
    /// <param name="seen">
    /// The tasks the person was shown and restarts regardless of (<i>Restart anyway</i>), or null when they were asked nothing yet. A task that started since
    /// the question was asked is not among them: the person is asked again, naming it.
    /// </param>
    public static HostRestartAnswer Decide(HostUpdateState state, DateTime nowUtc, bool installJob, IReadOnlyList<HostRestartJob> jobs, IReadOnlyCollection<long>? seen)
        => Decide(state, nowUtc, installJob, jobs, seen, HostTarget.Local);

    /// <summary>As <see cref="Decide(HostUpdateState, DateTime, bool, IReadOnlyList{HostRestartJob}, IReadOnlyCollection{long}?)"/>, for this computer or a node.</summary>
    public static HostRestartAnswer Decide(HostUpdateState state, DateTime nowUtc, bool installJob, IReadOnlyList<HostRestartJob> jobs, IReadOnlyCollection<long>? seen,
        HostTarget target)
    {
        if (!Offered(state))
        {
            return new HostRestartAnswer(HostRestartOutcome.Refused, CannotFor(target), []);
        }

        if (state.Restarting(nowUtc))
        {
            return new HostRestartAnswer(HostRestartOutcome.Refused, RestartingFor(target), []);
        }

        if (state.Installing(nowUtc) || installJob)
        {
            return new HostRestartAnswer(HostRestartOutcome.Refused, InstallingFor(target), []);
        }

        if (jobs.Count > 0 && (seen is null || jobs.Any(j => !seen.Contains(j.Id))))
        {
            return new HostRestartAnswer(HostRestartOutcome.AskFirst, AskMessage(jobs), jobs);
        }

        return target.IsLocal ? HostRestartAnswer.Go : new HostRestartAnswer(HostRestartOutcome.Started, StartedFor(target), []);
    }

    /// <summary>
    /// The tasks a restart of <paramref name="node"/> interrupts, of those that wait or run: on this computer (null) all of them; on a node those of its apps
    /// (<paramref name="nodeApps"/>) and those of no app (Update all, the night, a check), which may reach it.
    /// </summary>
    public static bool Touches(long? node, long? jobApp, IReadOnlySet<long> nodeApps) => node is null || jobApp is null || nodeApps.Contains(jobApp.Value);

    /// <summary>The tasks of a question as a form sends them back: their ids, comma separated (<c>12,15</c>).</summary>
    public static string SeenValue(IEnumerable<HostRestartJob> jobs)
        => string.Join(',', jobs.Select(j => j.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The tasks a form sends back (<see cref="SeenValue"/>): null when it sends none (nothing was asked yet).</summary>
    public static IReadOnlyCollection<long>? ParseSeen(string? value)
        => value is null ? null
            : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(v => long.TryParse(v, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : -1)
                .Where(id => id > 0)
                .ToHashSet();

    /// <summary>The question when tasks wait or run: <c>2 tasks are running: Back up Vaultwarden, Update all (waiting). They stop and count as interrupted.</c></summary>
    public static string AskMessage(IReadOnlyList<HostRestartJob> jobs)
        => (jobs.Count == 1 ? "1 task is running: " : $"{jobs.Count} tasks are running: ") + string.Join(", ", jobs.Select(j => j.Words))
           + ". A restart stops " + (jobs.Count == 1 ? "it; it counts as interrupted." : "them; they count as interrupted.");
}

/// <summary>
/// A restart that only pretends (<see cref="MatOSOptions.SimulateHostRestart"/>, Development): MatDock is never asked, for this computer and for a node alike;
/// what MatOS reads about that host says "restarts in a few seconds" for <see cref="PendingFor"/>, then "away" for <see cref="AwayFor"/>, then MatDock's real
/// answer again, so the update screen (this computer) and the page (a node) run through a restart as they would.
/// </summary>
public sealed class HostRestartSimulation
{
    public static readonly TimeSpan PendingFor = TimeSpan.FromSeconds(6);

    public static readonly TimeSpan AwayFor = TimeSpan.FromSeconds(8);

    /// <summary>When each simulated restart began, by the node (0: this computer; MatDock's ids start at 1).</summary>
    private readonly ConcurrentDictionary<long, DateTime> _started = new();

    public HostRestartSimulation(IOptions<MatOSOptions> options)
    {
        Enabled = options.Value.SimulateHostRestart;
    }

    public bool Enabled { get; }

    /// <summary>A simulated restart of this computer (null) or a node began.</summary>
    public void Start(DateTime nowUtc, long? node = null) => _started[node ?? 0] = nowUtc;

    /// <summary>Puts the simulated restart of this computer (null) or a node over what MatDock answered (<see cref="HostUpdateService.ReadAsync(HostTarget, CancellationToken)"/>).</summary>
    public void Apply(HostUpdateState state, DateTime nowUtc, long? node = null)
    {
        if (!_started.TryGetValue(node ?? 0, out var started))
        {
            return;
        }

        var elapsed = nowUtc - started;
        if (elapsed < PendingFor)
        {
            state.RestartPending = true;
        }
        else if (elapsed < PendingFor + AwayFor)
        {
            state.Unreachable(false, "Simulated: the computer is restarting.", nowUtc);
        }
        else
        {
            _started.TryRemove(node ?? 0, out _);
        }
    }
}

/// <summary>
/// *Restart this computer…* and *Restart &lt;node&gt;…* (an administrator, in Settings, Updates, the page of a node and the menu of MatOS; docs/ARCHITECTURE.md
/// "Restart this computer"): checks the rules (<see cref="HostRestartRules"/>), asks MatDock (<see cref="HostUpdateService.RestartAsync"/>), locks every page
/// with the update screen (only for this computer: a node never locks it, MatOS stays) and writes the audit log, naming the node.
/// </summary>
public sealed class HostRestartService
{
    private readonly HostUpdateService _host;
    private readonly MatOSDbContext _db;
    private readonly UpdateScreenCache _screen;
    private readonly Logging.AuditLog _audit;
    private readonly ILogger<HostRestartService> _logger;

    public HostRestartService(HostUpdateService host, MatOSDbContext db, UpdateScreenCache screen, Logging.AuditLog audit, ILogger<HostRestartService> logger)
    {
        _host = host;
        _db = db;
        _screen = screen;
        _audit = audit;
        _logger = logger;
    }

    /// <summary>The audit action of a restart: <c>host.restart</c> for this computer, <c>node.restart</c> for a node (the entry's target names it).</summary>
    public static string AuditAction(HostTarget target) => target.IsLocal ? "host.restart" : "node.restart";

    /// <summary>The names of the apps of MatOS on a node (for the question before its restart).</summary>
    public Task<List<string>> AppsOnAsync(long node, CancellationToken ct = default)
        => _db.InstalledApps.AsNoTracking().Where(a => a.NodeId == node).OrderBy(a => a.Name).Select(a => a.Name).ToListAsync(ct);

    /// <summary>
    /// The tasks that wait or run now that a restart of this computer (null) or of the node interrupts, with their words (<c>Back up Vaultwarden</c>,
    /// <c>Update all (waiting)</c>; <see cref="HostRestartRules.Touches"/>).
    /// </summary>
    public async Task<List<HostRestartJob>> ActiveJobsAsync(CancellationToken ct = default, long? node = null)
    {
        var nodeApps = node is { } id
            ? (await _db.InstalledApps.AsNoTracking().Where(a => a.NodeId == id).Select(a => a.Id).ToListAsync(ct)).ToHashSet()
            : new HashSet<long>();
        return (await _db.Jobs.AsNoTracking()
                .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
                .OrderBy(j => j.Id)
                .Select(j => new { j.Id, j.Title, j.Status, j.AppId })
                .ToListAsync(ct))
            .Where(j => HostRestartRules.Touches(node, j.AppId, nodeApps))
            .Select(j => new HostRestartJob(j.Id, j.Status == JobStatus.Running ? j.Title : j.Title + " (waiting)"))
            .ToList();
    }

    /// <param name="seen">The tasks the person was shown and restarts regardless of (<i>Restart anyway</i>); null when nothing was asked yet.</param>
    /// <param name="node">The node to restart; null: this computer.</param>
    public async Task<HostRestartAnswer> RestartAsync(IReadOnlyCollection<long>? seen, CancellationToken ct = default, long? node = null)
    {
        if (await _host.TargetAsync(node, ct) is not { } target)
        {
            const string unknown = "MatDock does not know this node (any more).";
            _audit.Failed("node.restart", $"Node {node}", unknown);
            return new HostRestartAnswer(HostRestartOutcome.Refused, unknown, []);
        }

        var action = AuditAction(target);
        var state = await _host.ReadAsync(target, ct);
        var jobs = await ActiveJobsAsync(ct, node);
        var installTitle = HostUpdateService.InstallTitleOf(target);
        var installJob = await _db.Jobs.AsNoTracking()
            .AnyAsync(j => j.Title == installTitle && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running), ct);
        var answer = HostRestartRules.Decide(state, DateTime.UtcNow, installJob, jobs, seen, target);
        if (answer.Outcome == HostRestartOutcome.Refused)
        {
            _audit.Failed(action, target.Title, answer.Message);
            return answer;
        }

        if (answer.Outcome != HostRestartOutcome.Started)
        {
            return answer;
        }

        try
        {
            await _host.RestartAsync(ct, node);
        }
        // MatDock refused, failed or did not answer in time (the order runs without the page: a page closed meanwhile changes nothing): written down either way.
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or IOException)
        {
            _logger.LogWarning(ex, "{Computer} could not be restarted", target.Title);
            var reason = Logging.LogRedactor.Redact(ex.Message);
            _audit.Failed(action, target.Title, reason);
            return new HostRestartAnswer(HostRestartOutcome.Failed, $"{target.Title} was not restarted: {reason}", []);
        }

        // MatDock took it (or the simulation): whatever happens to the request now, every page locks (this computer only: MatOS itself goes away) and the
        // audit log has it.
        if (target.IsLocal)
        {
            _screen.Invalidate();
        }

        var detail = jobs.Count > 0 ? HostRestartRules.AskMessage(jobs) + " Restarted anyway." : null;
        if (_host.Simulated)
        {
            detail = "Simulated (Development): nothing restarts." + (detail is null ? string.Empty : " " + detail);
        }

        _audit.Record(action, target.Title, detail);
        return answer;
    }
}
