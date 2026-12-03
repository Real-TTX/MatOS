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
    /// <summary>The computer restarts: the update screen locks every page and waits for it.</summary>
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
/// When MatOS restarts this computer (docs/ARCHITECTURE.md "Restart this computer"), pure: only when MatDock answers about this host; never while its updates
/// are installed or while it restarts already; and while tasks wait or run only when the person says so after seeing them (they are interrupted).
/// </summary>
public static class HostRestartRules
{
    /// <summary>The confirmation, the words of every place that offers it (Settings, Updates; the menu of MatOS).</summary>
    public const string Confirm = "The computer restarts in a few seconds. MatOS and every app stop and are away for a few minutes; they start again by themselves. "
                                  + "Somebody using an app now loses what they have not saved.";

    public const string StartedMessage = "This computer restarts. MatOS and your apps are away for a few minutes and come back by themselves.";

    public const string CannotMessage = "MatOS cannot restart this computer: MatDock does not answer about it.";

    public const string InstallingMessage = "Updates are being installed on this computer: restart it when they are done.";

    public const string RestartingMessage = "This computer is restarting already.";

    /// <summary>MatOS can restart this computer: MatDock answers about this host (not one another MatDock looks after).</summary>
    public static bool Offered(HostUpdateState state) => state.Reach == HostReach.Ok && state.Supported;

    /// <param name="installJob">An *Update this computer* job waits or runs.</param>
    /// <param name="jobs">The tasks that wait or run now.</param>
    /// <param name="seen">
    /// The tasks the person was shown and restarts regardless of (<i>Restart anyway</i>), or null when they were asked nothing yet. A task that started since
    /// the question was asked is not among them: the person is asked again, naming it.
    /// </param>
    public static HostRestartAnswer Decide(HostUpdateState state, DateTime nowUtc, bool installJob, IReadOnlyList<HostRestartJob> jobs, IReadOnlyCollection<long>? seen)
    {
        if (!Offered(state))
        {
            return new HostRestartAnswer(HostRestartOutcome.Refused, CannotMessage, []);
        }

        if (state.Restarting(nowUtc))
        {
            return new HostRestartAnswer(HostRestartOutcome.Refused, RestartingMessage, []);
        }

        if (state.Installing(nowUtc) || installJob)
        {
            return new HostRestartAnswer(HostRestartOutcome.Refused, InstallingMessage, []);
        }

        if (jobs.Count > 0 && (seen is null || jobs.Any(j => !seen.Contains(j.Id))))
        {
            return new HostRestartAnswer(HostRestartOutcome.AskFirst, AskMessage(jobs), jobs);
        }

        return HostRestartAnswer.Go;
    }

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
/// A restart that only pretends (<see cref="MatOSOptions.SimulateHostRestart"/>, Development): MatDock is never asked; what MatOS reads about the host says
/// "restarts in a few seconds" for <see cref="PendingFor"/>, then "away" for <see cref="AwayFor"/>, then MatDock's real answer again, so the update screen
/// runs through a restart as it would.
/// </summary>
public sealed class HostRestartSimulation
{
    public static readonly TimeSpan PendingFor = TimeSpan.FromSeconds(6);

    public static readonly TimeSpan AwayFor = TimeSpan.FromSeconds(8);

    private DateTime? _startedAt;

    public HostRestartSimulation(IOptions<MatOSOptions> options)
    {
        Enabled = options.Value.SimulateHostRestart;
    }

    public bool Enabled { get; }

    /// <summary>A simulated restart began.</summary>
    public void Start(DateTime nowUtc) => _startedAt = nowUtc;

    /// <summary>Puts the simulated restart over what MatDock answered (<see cref="HostUpdateService.ReadAsync"/>).</summary>
    public void Apply(HostUpdateState state, DateTime nowUtc)
    {
        if (_startedAt is not { } started)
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
            _startedAt = null;
        }
    }
}

/// <summary>
/// *Restart this computer…* (an administrator, in Settings, Updates and in the menu of MatOS; docs/ARCHITECTURE.md "Restart this computer"): checks the rules
/// (<see cref="HostRestartRules"/>), asks MatDock (<see cref="HostUpdateService.RestartAsync"/>), locks every page with the update screen and writes the audit log.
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

    /// <summary>The tasks that wait or run now, with their words (<c>Back up Vaultwarden</c>, <c>Update all (waiting)</c>).</summary>
    public async Task<List<HostRestartJob>> ActiveJobsAsync(CancellationToken ct = default)
        => (await _db.Jobs.AsNoTracking()
                .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
                .OrderBy(j => j.Id)
                .Select(j => new { j.Id, j.Title, j.Status })
                .ToListAsync(ct))
            .Select(j => new HostRestartJob(j.Id, j.Status == JobStatus.Running ? j.Title : j.Title + " (waiting)"))
            .ToList();

    /// <param name="seen">The tasks the person was shown and restarts regardless of (<i>Restart anyway</i>); null when nothing was asked yet.</param>
    public async Task<HostRestartAnswer> RestartAsync(IReadOnlyCollection<long>? seen, CancellationToken ct = default)
    {
        var state = await _host.ReadAsync(ct);
        var jobs = await ActiveJobsAsync(ct);
        var installJob = await _db.Jobs.AsNoTracking()
            .AnyAsync(j => j.Title == HostUpdateService.InstallJobTitle && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running), ct);
        var answer = HostRestartRules.Decide(state, DateTime.UtcNow, installJob, jobs, seen);
        if (answer.Outcome == HostRestartOutcome.Refused)
        {
            _audit.Failed("host.restart", "This computer", answer.Message);
            return answer;
        }

        if (answer.Outcome != HostRestartOutcome.Started)
        {
            return answer;
        }

        try
        {
            await _host.RestartAsync(ct);
        }
        // MatDock refused, failed or did not answer in time (the order runs without the page: a page closed meanwhile changes nothing): written down either way.
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or OperationCanceledException or IOException)
        {
            _logger.LogWarning(ex, "This computer could not be restarted");
            var reason = Logging.LogRedactor.Redact(ex.Message);
            _audit.Failed("host.restart", "This computer", reason);
            return new HostRestartAnswer(HostRestartOutcome.Failed, $"This computer was not restarted: {reason}", []);
        }

        // MatDock took it (or the simulation): whatever happens to the request now, every page locks and the audit log has it.
        _screen.Invalidate();
        var detail = jobs.Count > 0 ? HostRestartRules.AskMessage(jobs) + " Restarted anyway." : null;
        if (_host.Simulated)
        {
            detail = "Simulated (Development): nothing restarts." + (detail is null ? string.Empty : " " + detail);
        }

        _audit.Record("host.restart", "This computer", detail);
        return answer;
    }
}
