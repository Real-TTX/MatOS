using System.Collections.Concurrent;
using System.Threading.Channels;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Jobs;

/// <summary>
/// Where a job waits. The jobs of one lane run one after the other; the lanes run side by side. <see cref="Main"/> is every job that works with Docker's stacks (they
/// must not overlap); <see cref="Builder"/> is the App Builder's work, which waits minutes for the AI and builds an image, and queues what it deploys in the main lane
/// (docs/ARCHITECTURE.md "The App Builder").
/// </summary>
public enum JobLane
{
    Main = 0,
    Builder = 1,
}

/// <summary>
/// The queue behind <see cref="JobService"/>: job ids waiting for the worker, per lane, the work to do for each, and the jobs that run now (so a person can
/// cancel one, and Activity can say how long it runs and how many wait behind it).
/// </summary>
public sealed class JobQueue
{
    private readonly Channel<long> _channel = Channel.CreateUnbounded<long>();
    private readonly Channel<long> _builder = Channel.CreateUnbounded<long>();
    private readonly ConcurrentDictionary<long, JobLane> _lanes = new();

    /// <summary>The work of every job that waits (taken off when the worker starts it, or when it is cancelled before).</summary>
    public ConcurrentDictionary<long, Func<JobContext, Task>> Work { get; } = new();

    /// <summary>The jobs that run now, one per lane at most.</summary>
    public ConcurrentDictionary<long, RunningJob> Running { get; } = new();

    public void Enqueue(long id, Func<JobContext, Task> work, JobLane lane = JobLane.Main)
    {
        _lanes[id] = lane;
        Work[id] = work;
        (lane == JobLane.Builder ? _builder : _channel).Writer.TryWrite(id);
    }

    private readonly ConcurrentDictionary<long, TaskCompletionSource> _saving = new();
    private long _tickets;

    /// <summary>
    /// A job is being written (<see cref="JobService.EnqueueAsync"/>): from before its row is saved until its work is here. The clean-up after a restart
    /// waits for the ones that were under way when it read the rows (<see cref="SavedAsync"/>), so a row whose work is a moment away is never taken for one an
    /// earlier MatOS left.
    /// </summary>
    public long BeginSave()
    {
        var ticket = Interlocked.Increment(ref _tickets);
        _saving[ticket] = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return ticket;
    }

    public void EndSave(long ticket)
    {
        if (_saving.TryRemove(ticket, out var done))
        {
            done.TrySetResult();
        }
    }

    /// <summary>Waits for every job write that is under way now (not for later ones), at most <paramref name="atMost"/>.</summary>
    public async Task SavedAsync(TimeSpan atMost, CancellationToken ct = default)
    {
        var now = _saving.Values.Select(t => t.Task).ToList();
        if (now.Count > 0)
        {
            await Task.WhenAny(Task.WhenAll(now), Task.Delay(atMost, ct));
        }
    }

    public IAsyncEnumerable<long> ReadAllAsync(CancellationToken ct, JobLane lane = JobLane.Main)
        => (lane == JobLane.Builder ? _builder : _channel).Reader.ReadAllAsync(ct);

    /// <summary>The lane of a job of this process (<see cref="JobLane.Main"/> when it does not know it).</summary>
    public JobLane LaneOf(long id) => _lanes.TryGetValue(id, out var lane) ? lane : JobLane.Main;

    /// <summary>The job is over: its lane is not needed any more.</summary>
    public void Forget(long id) => _lanes.TryRemove(id, out _);

    /// <summary>How many jobs of <paramref name="lane"/> wait (only those queued before <paramref name="before"/>, when given).</summary>
    public int WaitingIn(JobLane lane, long? before = null)
        => Work.Keys.Count(id => LaneOf(id) == lane && (before is null || id < before));

    /// <summary>The job that runs in <paramref name="lane"/>, if any.</summary>
    public RunningJob? RunningIn(JobLane lane) => Running.Values.FirstOrDefault(r => r.Lane == lane);
}

/// <summary>A job the worker runs now: since when, and its way to be cancelled (by a person, or its time limit).</summary>
public sealed class RunningJob
{
    private readonly CancellationTokenSource _cancel;

    public RunningJob(long id, JobLane lane, DateTime startedAt, TimeSpan limit, CancellationTokenSource cancel)
    {
        Id = id;
        Lane = lane;
        StartedAt = startedAt;
        Limit = limit;
        _cancel = cancel;
    }

    public long Id { get; }

    public JobLane Lane { get; }

    public DateTime StartedAt { get; }

    /// <summary>How long it may run (<see cref="JobLimits"/>).</summary>
    public TimeSpan Limit { get; }

    /// <summary>Who cancelled it, or null.</summary>
    public string? CancelledBy { get; private set; }

    /// <summary>Cancels its work (<see cref="JobContext.Cancellation"/>); the worker ends it as "Cancelled by <paramref name="who"/>".</summary>
    public void Cancel(string who)
    {
        CancelledBy ??= who;
        try
        {
            _cancel.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended in the meantime.
        }
    }
}

/// <summary>
/// How long a job may run before the worker cancels it (it never blocks its lane for good). Generous: a job that still makes progress is never cut off in
/// a normal case. The jobs that copy data, build images or update many things at once get more time.
/// </summary>
public static class JobLimits
{
    public static readonly TimeSpan Default = TimeSpan.FromHours(1);

    public static TimeSpan For(JobKind kind) => kind switch
    {
        // An app started, stopped or restarted.
        JobKind.Start or JobKind.Stop or JobKind.Restart => TimeSpan.FromMinutes(30),

        // Images are pulled (an install, a redeploy) or a backup comes first (uninstall).
        JobKind.Install or JobKind.Uninstall or JobKind.Redeploy or JobKind.Network => TimeSpan.FromHours(2),

        // An image of the App Builder: the AI writes for minutes, Docker builds, the app is tried; and fixed a few times.
        JobKind.Build => TimeSpan.FromHours(3),

        // Update all and the night: every app, the updates of this computer (MatDock follows them for 45 minutes), MatOS last.
        JobKind.Update => TimeSpan.FromHours(6),

        // Data copied: a backup, a restore, a move to another node, a volume, the files of the file manager.
        JobKind.Backup or JobKind.Restore or JobKind.Move or JobKind.Volume or JobKind.Files => TimeSpan.FromHours(12),

        _ => Default,
    };

    /// <summary>A limit in words: <c>2 h</c>, <c>30 min</c>, <c>45 s</c>.</summary>
    public static string Words(TimeSpan limit)
        => limit.TotalHours >= 1 && limit.Minutes == 0 ? $"{(int)limit.TotalHours} h"
            : limit.TotalMinutes >= 1 && limit.Seconds == 0 ? $"{(int)limit.TotalMinutes} min"
            : $"{Math.Max(1, (int)Math.Round(limit.TotalSeconds))} s";
}

/// <summary>What <see cref="JobService.CancelAsync"/> did.</summary>
public enum JobCancel
{
    /// <summary>The job is over (or unknown): nothing to cancel.</summary>
    NotActive = 0,

    /// <summary>It was waiting: it will never run.</summary>
    Dropped = 1,

    /// <summary>It runs: its work was told to stop, and the worker ends it in a moment.</summary>
    Stopping = 2,
}

/// <summary>
/// How a job that waits or runs is doing (<see cref="JobService.ProgressOf"/>), so a queue that is stuck is seen on Activity: how long the one in front has
/// run, when it last wrote to its log, how many wait behind it.
/// </summary>
/// <param name="Known">This MatOS runs it or has its work waiting; false: nothing would ever end it (Cancel does).</param>
public sealed record JobProgress(bool Running, DateTime? StartedAt, DateTime? LastWrite, int WaitingBehind, int WaitingBefore, TimeSpan Limit, bool Known)
{
    /// <summary>One line: <c>Running for 12 min · last output 5 s ago · 2 waiting behind it</c>, or where a waiting job is in the line.</summary>
    public string Describe(DateTime nowUtc)
    {
        if (!Known)
        {
            return "Not in the queue of this MatOS any more: Cancel ends it";
        }

        if (!Running)
        {
            return WaitingBefore switch
            {
                0 => "Next in line",
                1 => "Waiting for 1 task before it",
                var n => $"Waiting for {n} tasks before it",
            };
        }

        var parts = new List<string> { "Running for " + Span(nowUtc - (StartedAt ?? nowUtc)) };
        parts.Add(LastWrite is { } at ? $"last output {Span(nowUtc - at)} ago" : "no output yet");
        if (WaitingBehind > 0)
        {
            parts.Add($"{WaitingBehind} waiting behind it");
        }

        return string.Join(" · ", parts);
    }

    /// <summary>A time span in words: <c>45 s</c>, <c>12 min</c>, <c>2 h 5 min</c>.</summary>
    public static string Span(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        return span.TotalSeconds < 60 ? $"{(int)span.TotalSeconds} s"
            : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes} min"
            : $"{(int)span.TotalHours} h {span.Minutes} min";
    }
}

/// <summary>A snapshot of a job's log for the UI.</summary>
/// <param name="Facts">How it is doing while it waits or runs (<see cref="JobProgress.Describe"/>), else null.</param>
public sealed record JobLogChunk(JobStatus Status, string Text, int Offset, bool Finished, string? Error, string? Facts = null);

/// <summary>Creates jobs (a database row plus the work to run) and reads their state and log.</summary>
public sealed class JobService
{
    private readonly MatOSDbContext _db;
    private readonly JobQueue _queue;
    private readonly JobLogStore _logs;

    private readonly Logging.AuditLog? _audit;

    private readonly ILogger<JobService> _logger;

    private readonly Builder.BuilderLive? _builderLive;

    public JobService(MatOSDbContext db, JobQueue queue, JobLogStore logs, Logging.AuditLog? audit = null, ILogger<JobService>? logger = null,
        Builder.BuilderLive? builderLive = null)
    {
        _builderLive = builderLive;
        _logger = logger ?? NullLogger<JobService>.Instance;
        _audit = audit;
        _db = db;
        _queue = queue;
        _logs = logs;
    }

    /// <summary>Records the job and hands the work to the background worker. Returns the job id.</summary>
    public async Task<long> EnqueueAsync(JobKind kind, string title, InstalledApp? app, Func<JobContext, Task> work, CancellationToken ct = default, JobLane lane = JobLane.Main)
    {
        var job = new Job
        {
            Kind = kind,
            Title = title,
            AppId = app?.Id,
            AppSlug = app?.Slug,
            Status = JobStatus.Queued,
        };
        _db.Jobs.Add(job);
        var ticket = _queue.BeginSave();
        try
        {
            await SaveAndQueueAsync(job, kind, title, app, work, lane, ct);
        }
        finally
        {
            _queue.EndSave(ticket);
        }

        return job.Id;
    }

    private async Task SaveAndQueueAsync(Job job, JobKind kind, string title, InstalledApp? app, Func<JobContext, Task> work, JobLane lane, CancellationToken ct)
    {
        // The worker writes the job before it the moment it is queued (two jobs queued by one click: Check now): SQLite can answer "database is locked" at once
        // then instead of waiting. The row is written again a moment later rather than failing the click.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await _db.SaveChangesAsync(ct);
                break;
            }
            catch (DbUpdateException ex) when (attempt < 5 && ex.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 5 or 6 })
            {
                _logger.LogDebug(ex, "The database was busy while a job was saved: attempt {Attempt} again", attempt + 1);
                await Task.Delay(TimeSpan.FromMilliseconds(150 * attempt), ct);
            }
        }

        // Who asked for it (a person through a page, the API or MCP, else MatOS itself): the audit log names every job queued (docs/ARCHITECTURE.md "Logging").
        _audit?.Record(AuditActionOf(kind), title, "Queued as job " + job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), app?.Slug);
        _logs.Start(job.Id);
        _queue.Enqueue(job.Id, work, lane);
    }

    /// <summary>The action of the audit log a job stands for (<c>app.install</c>); a kind without its own words is <c>job.&lt;kind&gt;</c>.</summary>
    public static string AuditActionOf(JobKind kind) => kind switch
    {
        JobKind.Install => "app.install",
        JobKind.Update => "app.update",
        JobKind.Uninstall => "app.uninstall",
        JobKind.Start => "app.start",
        JobKind.Stop => "app.stop",
        JobKind.Restart => "app.restart",
        JobKind.Move => "app.move",
        JobKind.Redeploy => "app.folders",
        JobKind.Network => "app.networks",
        JobKind.Backup => "backup.run",
        JobKind.Restore => "backup.restore",
        JobKind.Volume => "volume.assign",
        JobKind.Build => "builder.build",
        JobKind.Source => "source.fetch",
        JobKind.Files => "files.job",
        _ => "job." + kind.ToString().ToLowerInvariant(),
    };

    /// <summary>
    /// Takes a job off the queue before the worker reaches it: it ends as failed with <paramref name="reason"/>. False when it is not waiting any more (the
    /// worker took it, or it never was queued here).
    /// </summary>
    public async Task<bool> CancelQueuedAsync(long id, string reason, CancellationToken ct = default)
    {
        if (!_queue.Work.TryRemove(id, out _))
        {
            return false;
        }

        var now = DateTime.UtcNow;
        await DbBusy.RetryAsync(_db, () => _db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(
            s => s
                .SetProperty(j => j.Status, JobStatus.Failed)
                .SetProperty(j => j.Error, reason)
                .SetProperty(j => j.FinishedAt, now)
                .SetProperty(j => j.UpdateDate, now),
            ct), _logger, ct);
        _logs.Remove(id);
        _queue.Forget(id);
        return true;
    }

    /// <summary>The words of a job a person cancelled while it ran.</summary>
    public static string CancelledWhileRunning(string who) => $"Cancelled by {who}.";

    /// <summary>The words of a job a person cancelled before it started.</summary>
    public static string CancelledBeforeStart(string who) => $"Cancelled by {who} before it started.";

    /// <summary>
    /// The question before Cancel, one for a job that waits and one that runs (a waiting job may start while the question is on the page): what is dropped,
    /// what is stopped, and that what was done stays.
    /// </summary>
    public static string CancelQuestion(string title)
        => $"{title}: if it is waiting, it will not run; if it runs, it stops now and what it did so far stays as it is. A task that does not stop by itself is left behind after half a minute.";

    /// <summary>A job a person (or MatOS's shutdown) cancelled: Activity shows it as cancelled, not as failed.</summary>
    public static bool WasCancelled(Job job) => job.Status == JobStatus.Failed && job.Error?.StartsWith("Cancelled", StringComparison.Ordinal) == true;

    /// <summary>
    /// Cancel on Activity (an administrator, docs/ARCHITECTURE.md "How a long task runs"): a job that waits never runs and its work is dropped; a job that runs has its
    /// <see cref="JobContext.Cancellation"/> cancelled, and the worker ends it as "Cancelled by <paramref name="who"/>". A job whose row says it waits or runs
    /// but that this MatOS does not run (nothing would ever end it) is ended at once. Written to the audit log.
    /// </summary>
    public async Task<JobCancel> CancelAsync(long id, string who, CancellationToken ct = default)
    {
        var job = await GetAsync(id, ct);
        if (job is null || job.Status is JobStatus.Succeeded or JobStatus.Failed)
        {
            return JobCancel.NotActive;
        }

        // Running first: the worker registers a job before it takes its work, so a job is always in one of the two.
        if (_queue.Running.TryGetValue(id, out var running))
        {
            running.Cancel(who);
            Audit(job, "Cancelled while it ran");
            return JobCancel.Stopping;
        }

        var reason = CancelledBeforeStart(who);
        if (await CancelQueuedAsync(id, reason, ct))
        {
            await SettleAsync(_db, job, started: false, reason, _builderLive, _logger, ct);
            Audit(job, "Cancelled before it started");
            return JobCancel.Dropped;
        }

        if (_queue.Running.TryGetValue(id, out running))
        {
            running.Cancel(who);
            Audit(job, "Cancelled while it ran");
            return JobCancel.Stopping;
        }

        // Neither waiting nor running here (its lane stopped under it in an older MatOS): nothing would end it, so it ends now.
        var now = DateTime.UtcNow;
        var orphan = CancelledWhileRunning(who) + " It was not running any more.";
        var ended = await DbBusy.RetryAsync(_db, () => _db.Jobs.Where(j => j.Id == id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running)).ExecuteUpdateAsync(
            s => s
                .SetProperty(j => j.Status, JobStatus.Failed)
                .SetProperty(j => j.Error, orphan)
                .SetProperty(j => j.FinishedAt, now)
                .SetProperty(j => j.UpdateDate, now),
            ct), _logger, ct);
        if (ended == 0)
        {
            return JobCancel.NotActive;
        }

        _logs.Remove(id);
        await SettleAsync(_db, job, started: job.Status == JobStatus.Running, orphan, _builderLive, _logger, ct);
        Audit(job, "Cancelled; it was not running any more");
        return JobCancel.Dropped;
    }

    private void Audit(Job job, string detail)
        => _audit?.Record("job.cancel", job.Title, detail + " (job " + job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")", job.AppSlug);

    /// <summary>
    /// What a job that was cancelled (or stopped at its time limit) leaves behind is not left "in progress", as a restart of MatOS does for every job
    /// (<see cref="JobRunnerService"/>). Its app is failed (Retry or Remove) only when this job owns the app's state: an install (its *installing* is set when it
    /// is queued) and, once it ran, an uninstall or a restore (they set *removing* or *installing* when they start); a cancelled backup or update of an app
    /// that another job installs, restores or removes leaves the app alone. The App Builder's version or answer of the job is failed, also when the job never
    /// started or stopped before it wrote its id (the builder writes it when the job starts), and the app is no longer held by the job
    /// (<see cref="Builder.BuilderLive.Release"/>).
    /// </summary>
    /// <param name="started">The job ran (cancelled while running, or at its time limit); false: dropped before it started.</param>
    public static async Task SettleAsync(MatOSDbContext db, Job job, bool started, string reason, Builder.BuilderLive? live, ILogger? logger = null,
        CancellationToken ct = default)
    {
        db.ChangeTracker.Clear();
        var jobId = job.Id;
        if (job.AppId is { } id && OwnsAppState(job.Kind, started))
        {
            var message = reason + " Retry or remove the app.";
            await DbBusy.RetryAsync(db, () => db.InstalledApps
                .Where(a => a.Id == id && (a.Lifecycle == AppLifecycle.Installing || a.Lifecycle == AppLifecycle.Removing))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.Lifecycle, AppLifecycle.Failed).SetProperty(a => a.StatusMessage, message), ct), logger, ct);
        }

        // The builder's rows of this job; and of its app the ones without a job id yet (one job of the builder at a time per app, BuilderService.Busy).
        var built = live?.AppOf(jobId) ?? -1;
        await DbBusy.RetryAsync(db, () => db.BuiltVersions
            .Where(v => (v.JobId == jobId || (v.JobId == null && v.BuiltAppId == built))
                        && (v.State == Builder.BuildState.Queued || v.State == Builder.BuildState.Writing || v.State == Builder.BuildState.Building))
            .ExecuteUpdateAsync(s => s.SetProperty(v => v.State, Builder.BuildState.Failed).SetProperty(v => v.Error, reason), ct), logger, ct);
        await DbBusy.RetryAsync(db, () => db.BuiltMessages
            .Where(m => (m.JobId == jobId || (m.JobId == null && m.BuiltAppId == built))
                        && (m.State == Builder.BuilderMessageState.Waiting || m.State == Builder.BuilderMessageState.Writing))
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.State, Builder.BuilderMessageState.Failed).SetProperty(m => m.Error, reason), ct), logger, ct);
        live?.Release(jobId);
    }

    /// <summary>Whether a job of <paramref name="kind"/> owns its app's *installing* or *removing* (<see cref="SettleAsync"/>).</summary>
    public static bool OwnsAppState(JobKind kind, bool started)
        => started ? kind is JobKind.Install or JobKind.Uninstall or JobKind.Restore : kind == JobKind.Install;

    /// <summary>How a job that waits or runs is doing, for Activity (null when it is over).</summary>
    public JobProgress? ProgressOf(Job job)
    {
        if (job.Status is not (JobStatus.Queued or JobStatus.Running))
        {
            return null;
        }

        var lane = _queue.LaneOf(job.Id);
        if (_queue.Running.TryGetValue(job.Id, out var running))
        {
            return new JobProgress(true, running.StartedAt, _logs.LastWrite(job.Id), _queue.WaitingIn(lane), 0, running.Limit, true);
        }

        var known = _queue.Work.ContainsKey(job.Id);
        var before = _queue.WaitingIn(lane, job.Id) + (_queue.RunningIn(lane) is null ? 0 : 1);
        return new JobProgress(job.Status == JobStatus.Running, job.StartedAt, null, 0, before, JobLimits.Default, known);
    }

    public Task<Job?> GetAsync(long id, CancellationToken ct = default)
        => _db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, ct);

    /// <summary>The newest job of an app that is still queued or running, if any.</summary>
    public Task<Job?> GetActiveAsync(long appId, CancellationToken ct = default)
        => _db.Jobs.AsNoTracking()
            .Where(j => j.AppId == appId && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running))
            .OrderByDescending(j => j.Id)
            .FirstOrDefaultAsync(ct);

    public Task<int> CountActiveAsync(CancellationToken ct = default)
        => _db.Jobs.CountAsync(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running, ct);

    /// <summary>The log of a job from <paramref name="offset"/> on: live from memory while it runs, from the database afterwards.</summary>
    public async Task<JobLogChunk?> ReadLogAsync(long id, int offset, CancellationToken ct = default)
    {
        var job = await GetAsync(id, ct);
        if (job is null)
        {
            return null;
        }

        var finished = job.Status is JobStatus.Succeeded or JobStatus.Failed;
        var live = _logs.Read(id, offset);
        if (live is not null && !finished)
        {
            return new JobLogChunk(job.Status, live.Value.Text, live.Value.Offset, false, null, ProgressOf(job)?.Describe(DateTime.UtcNow));
        }

        var full = finished ? job.Log : _logs.Snapshot(id);
        var from = Math.Clamp(offset, 0, full.Length);
        return new JobLogChunk(job.Status, full[from..], full.Length, finished, job.Error, ProgressOf(job)?.Describe(DateTime.UtcNow));
    }
}
