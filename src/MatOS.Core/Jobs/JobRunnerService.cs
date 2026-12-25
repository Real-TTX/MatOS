using MatOS.Core.Engines;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Jobs;

/// <summary>
/// The background worker: runs the queued jobs one after the other (Docker operations on the same host must not overlap),
/// keeps their log, and records how they ended. Jobs that were still running when the container stopped are marked failed; the ones of the first start
/// are queued again (<see cref="Setup.SetupService.ResumeAsync"/>).
/// The queue never gets stuck (docs/ARCHITECTURE.md "How a long task runs"): whatever goes wrong around a job (the database busy when it is marked running, its log not
/// written) fails that job and the lane goes on with the next; a lane that ends anyway starts again; a job has a time limit (<see cref="JobLimits"/>) and can
/// be cancelled (<see cref="JobService.CancelAsync"/>); a job whose work does not stop when it is cancelled is left behind after <see cref="StopGrace"/>.
/// </summary>
public sealed class JobRunnerService : BackgroundService
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(3);

    private readonly IServiceScopeFactory _scopes;
    private readonly JobQueue _queue;
    private readonly JobLogStore _logs;
    private readonly ILogger<JobRunnerService> _logger;
    private readonly Builder.BuilderLive? _builderLive;

    public JobRunnerService(IServiceScopeFactory scopes, JobQueue queue, JobLogStore logs, ILogger<JobRunnerService> logger, Builder.BuilderLive? builderLive = null)
    {
        _builderLive = builderLive;
        _scopes = scopes;
        _queue = queue;
        _logs = logs;
        _logger = logger;
    }

    /// <summary>How long a job of a kind may run (<see cref="JobLimits.For"/>; shorter in tests).</summary>
    public Func<JobKind, TimeSpan> LimitOf { get; init; } = JobLimits.For;

    /// <summary>How long the work of a cancelled job gets to stop before the lane goes on without it.</summary>
    public TimeSpan StopGrace { get; init; } = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _recovered = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Done once the clean-up after a restart ran (or failed); the lanes start then.</summary>
    public Task Recovered => _recovered.Task;

    /// <summary>How long a lane waits before it starts again after it ended by an error.</summary>
    public TimeSpan LaneRestartPause { get; init; } = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // What a restart left behind is cleaned up first; if that fails, the jobs still run (they would wait for good otherwise).
        try
        {
            await RecoverInterruptedAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
        {
            _logger.LogError(ex, "The jobs interrupted by a restart could not be cleaned up; the queue runs regardless.");
        }
        finally
        {
            _recovered.TrySetResult();
        }

        await Task.WhenAll(KeepLaneAsync(JobLane.Main, stoppingToken), KeepLaneAsync(JobLane.Builder, stoppingToken));
    }

    /// <summary>Runs a lane until MatOS stops: a lane that ends by an error starts again.</summary>
    private async Task KeepLaneAsync(JobLane lane, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunLaneAsync(lane, stoppingToken);
                if (!stoppingToken.IsCancellationRequested)
                {
                    _logger.LogError("The {Lane} lane of the jobs ended by itself; it starts again.", lane);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "The {Lane} lane of the jobs stopped by an error; it starts again.", lane);
            }

            try
            {
                await Task.Delay(LaneRestartPause, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>The jobs of one lane, one after the other (<see cref="JobLane"/>). An error around one job fails that job, never the lane.</summary>
    private async Task RunLaneAsync(JobLane lane, CancellationToken stoppingToken)
    {
        await foreach (var id in _queue.ReadAllAsync(stoppingToken, lane))
        {
            try
            {
                await RunAsync(id, lane, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} could not be run; the lane goes on with the next.", id);
                await FailAsync(id, "MatOS could not run this task: " + Logging.LogRedactor.Redact(ex.Message));
            }
            finally
            {
                _queue.Running.TryRemove(id, out _);
                _queue.Work.TryRemove(id, out _);
                _queue.Forget(id);
                _builderLive?.Release(id);
            }
        }
    }

    /// <summary>Ends a job as failed, as far as the database lets it (best effort: the lane goes on either way).</summary>
    private async Task FailAsync(long id, string error)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
            var log = _logs.Snapshot(id);
            var now = DateTime.UtcNow;
            await DbBusy.RetryAsync(db, () => db.Jobs.Where(j => j.Id == id && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running)).ExecuteUpdateAsync(
                s => s
                    .SetProperty(j => j.Status, JobStatus.Failed)
                    .SetProperty(j => j.Error, error)
                    .SetProperty(j => j.Log, Trim(log + "✘ Failed: " + error + "\n"))
                    .SetProperty(j => j.FinishedAt, now)
                    .SetProperty(j => j.UpdateDate, now),
                CancellationToken.None), _logger, CancellationToken.None, tries: 8);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} could not be marked as failed.", id);
        }
        finally
        {
            _logs.Remove(id);
        }
    }

    private static string Trim(string log) => log.Length > Job.MaxLogLength ? "… (earlier output trimmed)\n" + log[^Job.MaxLogLength..] : log;

    /// <summary>
    /// What an earlier MatOS left, found by who holds it, never by the clock (a computer may come up with its clock behind): every job that waits or runs
    /// and is not held by this process (its work waits here or it runs here) was the earlier one's, and so are the apps and the builder's rows that no job of
    /// this process holds. Job writes under way are waited for first (<see cref="JobQueue.SavedAsync"/>), so a row whose work is a moment away is kept.
    /// </summary>
    private async Task RecoverInterruptedAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();

        // What may be stuck, read first: an app or a version a page sets up after this is not taken (its job comes after it).
        var stuckApps = await db.InstalledApps
            .Where(a => a.Lifecycle == AppLifecycle.Installing || a.Lifecycle == AppLifecycle.Removing)
            .ToListAsync(ct);
        var stuckVersions = await db.BuiltVersions
            .Where(v => v.State == Builder.BuildState.Queued || v.State == Builder.BuildState.Writing || v.State == Builder.BuildState.Building)
            .ToListAsync(ct);
        var stuckMessages = await db.BuiltMessages
            .Where(m => m.State == Builder.BuilderMessageState.Waiting || m.State == Builder.BuilderMessageState.Writing)
            .ToListAsync(ct);
        var active = await db.Jobs
            .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
            .ToListAsync(ct);

        // A job written a moment ago hands its work over now: wait for those, then whatever this process holds is its own.
        await _queue.SavedAsync(TimeSpan.FromSeconds(10), ct);
        var held = _queue.Work.Keys.Concat(_queue.Running.Keys).ToHashSet();
        var interrupted = active.Where(j => !held.Contains(j.Id)).ToList();
        var heldList = held.ToList();
        var heldJobs = heldList.Count == 0 ? [] : await db.Jobs.AsNoTracking().Where(j => heldList.Contains(j.Id)).ToListAsync(ct);
        var heldApps = heldJobs.Where(j => j.AppId is not null && JobService.OwnsAppState(j.Kind, j.Status == JobStatus.Running)).Select(j => j.AppId!.Value).ToHashSet();
        var heldBuilt = (_builderLive?.QueuedApps ?? []).Concat(held.Select(id => _builderLive?.AppOf(id)).OfType<long>()).ToHashSet();
        stuckApps = stuckApps.Where(a => !heldApps.Contains(a.Id)).ToList();
        stuckVersions = stuckVersions.Where(v => !(v.JobId is { } job && held.Contains(job)) && !heldBuilt.Contains(v.BuiltAppId)).ToList();
        stuckMessages = stuckMessages.Where(m => !(m.JobId is { } job && held.Contains(job)) && !heldBuilt.Contains(m.BuiltAppId)).ToList();

        foreach (var job in interrupted)
        {
            job.Status = JobStatus.Failed;
            job.Error = "Interrupted: MatOS was restarted while this job was running.";
            job.FinishedAt = DateTime.UtcNow;
        }

        foreach (var app in stuckApps)
        {
            app.Lifecycle = AppLifecycle.Failed;
            app.StatusMessage = "Interrupted: MatOS was restarted during the install. Retry or remove the app.";
        }

        // A version of the App Builder that was being written or built: its job is gone, so it failed (the app stays on the version before).
        foreach (var version in stuckVersions)
        {
            version.State = Builder.BuildState.Failed;
            version.Error = "Interrupted: MatOS was restarted while this version was written or built. Ask again.";
        }

        // An answer of the AI that was waiting or being written: the same, or the app would stay busy for good.
        foreach (var message in stuckMessages)
        {
            message.State = Builder.BuilderMessageState.Failed;
            message.Error = "Interrupted: MatOS was restarted while the AI was answering. Ask again.";
        }

        if (interrupted.Count > 0 || stuckApps.Count > 0 || stuckVersions.Count > 0 || stuckMessages.Count > 0)
        {
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("Marked {Jobs} job(s) and {Apps} app(s) as interrupted after a restart.", interrupted.Count, stuckApps.Count);
        }

        // A backup or restore of MatOS's own runner that was cut off: its app starts again, half a restore goes back.
        if (scope.ServiceProvider.GetService<Backups.BackupService>() is { } backups)
        {
            try
            {
                await backups.SettleInterruptedAsync(ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "A backup interrupted by a restart could not be settled; the next start tries again.");
            }
        }

        // The first start goes on by itself: its lines that were waiting or running are queued again, in the order of its plan.
        if (interrupted.Count > 0)
        {
            try
            {
                var resumed = await scope.ServiceProvider.GetRequiredService<Setup.SetupService>().ResumeAsync(interrupted.Select(j => j.Id).ToHashSet(), ct);
                if (resumed > 0)
                {
                    _logger.LogInformation("Queued {Count} step(s) of the first start again after a restart.", resumed);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The first start could not be resumed after a restart; its lines offer Try again.");
            }
        }
    }

    private async Task RunAsync(long id, JobLane lane, CancellationToken stoppingToken)
    {
        if (!_queue.Work.ContainsKey(id))
        {
            // Cancelled before it started.
            return;
        }

        // A job may wait for an engine that is being redeployed; a page never does (see EngineClient.StartGrace).
        EngineClient.InJob.Value = true;
        var scope = _scopes.CreateScope();
        Task? work = null;
        try
        {
            var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
            var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == id, stoppingToken);
            if (job is null)
            {
                _queue.Work.TryRemove(id, out _);
                _logger.LogWarning("Job {JobId} is not in the database (any more); it is skipped.", id);
                return;
            }

            // Registered as running before its work is taken: Cancel always finds it in one of the two (JobService.CancelAsync).
            var limit = LimitOf(job.Kind);
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var startedAt = DateTime.UtcNow;
            var running = new RunningJob(id, lane, startedAt, limit, cancel);
            _queue.Running[id] = running;
            if (!_queue.Work.TryRemove(id, out var run))
            {
                return;
            }

            await DbBusy.RetryAsync(db, () => db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(
                s => s.SetProperty(j => j.Status, JobStatus.Running).SetProperty(j => j.StartedAt, startedAt).SetProperty(j => j.UpdateDate, startedAt),
                stoppingToken), _logger, stoppingToken, tries: 8);
            job.StartedAt = startedAt;
            cancel.CancelAfter(limit);

            // Every line written while the job runs says which job and which app (the Logs page, the log of an app).
            using var logScope = _logger.BeginScope(new Dictionary<string, object?> { [Logging.LogScope.JobIdKey] = id, [Logging.LogScope.AppKey] = job.AppSlug });
            _logger.LogInformation("Job {JobId} started: {Title}", id, job.Title);
            _logs.Start(id);
            var context = new JobContext(id, job.AppSlug, scope.ServiceProvider, _logs, cancel.Token);
            using var flushTimer = new PeriodicTimer(FlushInterval);
            using var flushStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var flushTask = FlushLoopAsync(id, flushTimer, flushStop.Token);

            context.Log($"▶ {job.Title}");
            try
            {
                work = run(context);
            }
            catch (Exception ex)
            {
                work = Task.FromException(ex);
            }

            try
            {
                await work.WaitAsync(cancel.Token);
            }
            catch
            {
                // Read from the task below: it failed, or it was cancelled and is given a moment to stop.
            }

            if (!work.IsCompleted)
            {
                await Task.WhenAny(work, Task.Delay(stoppingToken.IsCancellationRequested ? TimeSpan.FromSeconds(5) : StopGrace, CancellationToken.None));
            }

            string? error = null;
            var settle = false;
            if (work.IsCompletedSuccessfully)
            {
                // Done (also when a cancel came a moment too late).
            }
            else if (stoppingToken.IsCancellationRequested)
            {
                error = "Cancelled: MatOS is shutting down.";
            }
            else if (running.CancelledBy is { } who)
            {
                error = JobService.CancelledWhileRunning(who);
                settle = true;
            }
            else if (cancel.IsCancellationRequested)
            {
                error = $"Took longer than {JobLimits.Words(limit)}: stopped.";
                settle = true;
            }
            else
            {
                // It ended (nothing cancelled it): its own exception, as it threw it.
                Exception failure = new InvalidOperationException("The task ended without saying why.");
                try
                {
                    await work;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }

                _logger.LogError(failure, "Job {JobId} ({Title}) failed.", id, job.Title);
                error = Logging.LogRedactor.Redact(failure.Message);
            }

            if (!work.IsCompleted)
            {
                context.Log($"The task did not stop within {JobLimits.Words(StopGrace)}; MatOS goes on with the next one and leaves it behind.");
                _logger.LogWarning("Job {JobId} did not stop when it was cancelled; the lane goes on without it.", id);
            }

            await flushStop.CancelAsync();
            await flushTask;

            context.Log(error is null ? "✔ Done." : $"✘ Failed: {error}");
            if (error is null)
            {
                _logger.LogInformation("Job {JobId} done in {Elapsed}: {Title}", id, DateTime.UtcNow - startedAt, job.Title);
            }
            else
            {
                _logger.LogWarning("Job {JobId} failed after {Elapsed}: {Title}: {Error}", id, DateTime.UtcNow - startedAt, job.Title, error);
            }

            var log = Trim(_logs.Snapshot(id));

            // The job may have changed the tracked entities of this scope; write the result on a fresh read of the row (a scope of its own when the work
            // was left behind: it still uses its scope).
            using var endScope = _scopes.CreateScope();
            var endDb = endScope.ServiceProvider.GetRequiredService<MatOSDbContext>();
            // What it left is settled first: whoever sees the job over sees its app and the builder's rows settled too.
            if (settle)
            {
                try
                {
                    await JobService.SettleAsync(endDb, job, started: true, error!, _builderLive, _logger, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "What job {JobId} left behind could not be marked as failed.", id);
                }
            }

            var finishedAt = DateTime.UtcNow;
            await DbBusy.RetryAsync(endDb, () => endDb.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(
                s => s
                    .SetProperty(j => j.Status, error is null ? JobStatus.Succeeded : JobStatus.Failed)
                    .SetProperty(j => j.Error, error)
                    .SetProperty(j => j.Log, log)
                    .SetProperty(j => j.FinishedAt, finishedAt)
                    .SetProperty(j => j.UpdateDate, finishedAt),
                CancellationToken.None), _logger, CancellationToken.None, tries: 8);

            _logs.Remove(id);
        }
        finally
        {
            if (work is null || work.IsCompleted)
            {
                scope.Dispose();
            }
            else
            {
                // Left behind: its scope goes when it ends at last.
                _ = work.ContinueWith(t =>
                {
                    _ = t.Exception;
                    scope.Dispose();
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }
    }

    /// <summary>Writes the growing log to the database every few seconds, so a crash keeps what was done so far. A write that fails is tried at the next tick.</summary>
    private async Task FlushLoopAsync(long id, PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
                    var snapshot = Trim(_logs.Snapshot(id));
                    await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Log, snapshot), ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogDebug(ex, "The log of job {JobId} could not be written; next time.", id);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The job ended.
        }
    }
}
