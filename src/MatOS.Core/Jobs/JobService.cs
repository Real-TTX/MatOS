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

/// <summary>The queue behind <see cref="JobService"/>: job ids waiting for the worker, per lane, and the work to do for each.</summary>
public sealed class JobQueue
{
    private readonly Channel<long> _channel = Channel.CreateUnbounded<long>();
    private readonly Channel<long> _builder = Channel.CreateUnbounded<long>();

    public ConcurrentDictionary<long, Func<JobContext, Task>> Work { get; } = new();

    public void Enqueue(long id, Func<JobContext, Task> work, JobLane lane = JobLane.Main)
    {
        Work[id] = work;
        (lane == JobLane.Builder ? _builder : _channel).Writer.TryWrite(id);
    }

    public IAsyncEnumerable<long> ReadAllAsync(CancellationToken ct, JobLane lane = JobLane.Main)
        => (lane == JobLane.Builder ? _builder : _channel).Reader.ReadAllAsync(ct);
}

/// <summary>A snapshot of a job's log for the UI.</summary>
public sealed record JobLogChunk(JobStatus Status, string Text, int Offset, bool Finished, string? Error);

/// <summary>Creates jobs (a database row plus the work to run) and reads their state and log.</summary>
public sealed class JobService
{
    private readonly MatOSDbContext _db;
    private readonly JobQueue _queue;
    private readonly JobLogStore _logs;

    private readonly Logging.AuditLog? _audit;

    private readonly ILogger<JobService> _logger;

    public JobService(MatOSDbContext db, JobQueue queue, JobLogStore logs, Logging.AuditLog? audit = null, ILogger<JobService>? logger = null)
    {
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
        return job.Id;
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
        await _db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(
            s => s
                .SetProperty(j => j.Status, JobStatus.Failed)
                .SetProperty(j => j.Error, reason)
                .SetProperty(j => j.FinishedAt, now)
                .SetProperty(j => j.UpdateDate, now),
            ct);
        _logs.Remove(id);
        return true;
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
            return new JobLogChunk(job.Status, live.Value.Text, live.Value.Offset, false, null);
        }

        var full = finished ? job.Log : _logs.Snapshot(id);
        var from = Math.Clamp(offset, 0, full.Length);
        return new JobLogChunk(job.Status, full[from..], full.Length, finished, job.Error);
    }
}
