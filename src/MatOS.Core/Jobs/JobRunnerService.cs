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
/// </summary>
public sealed class JobRunnerService : BackgroundService
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(3);

    private readonly IServiceScopeFactory _scopes;
    private readonly JobQueue _queue;
    private readonly JobLogStore _logs;
    private readonly ILogger<JobRunnerService> _logger;

    public JobRunnerService(IServiceScopeFactory scopes, JobQueue queue, JobLogStore logs, ILogger<JobRunnerService> logger)
    {
        _scopes = scopes;
        _queue = queue;
        _logs = logs;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await RecoverInterruptedAsync(stoppingToken);

        await Task.WhenAll(RunLaneAsync(JobLane.Main, stoppingToken), RunLaneAsync(JobLane.Builder, stoppingToken));
    }

    /// <summary>The jobs of one lane, one after the other (<see cref="JobLane"/>).</summary>
    private async Task RunLaneAsync(JobLane lane, CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var id in _queue.ReadAllAsync(stoppingToken, lane))
            {
                await RunAsync(id, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
    }

    private async Task RecoverInterruptedAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();

        var interrupted = await db.Jobs
            .Where(j => j.Status == JobStatus.Queued || j.Status == JobStatus.Running)
            .ToListAsync(ct);
        foreach (var job in interrupted)
        {
            job.Status = JobStatus.Failed;
            job.Error = "Interrupted: MatOS was restarted while this job was running.";
            job.FinishedAt = DateTime.UtcNow;
        }

        var stuckApps = await db.InstalledApps
            .Where(a => a.Lifecycle == AppLifecycle.Installing || a.Lifecycle == AppLifecycle.Removing)
            .ToListAsync(ct);
        foreach (var app in stuckApps)
        {
            app.Lifecycle = AppLifecycle.Failed;
            app.StatusMessage = "Interrupted: MatOS was restarted during the install. Retry or remove the app.";
        }

        // A version of the App Builder that was being written or built: its job is gone, so it failed (the app stays on the version before).
        var stuckVersions = await db.BuiltVersions
            .Where(v => v.State == Builder.BuildState.Queued || v.State == Builder.BuildState.Writing || v.State == Builder.BuildState.Building)
            .ToListAsync(ct);
        foreach (var version in stuckVersions)
        {
            version.State = Builder.BuildState.Failed;
            version.Error = "Interrupted: MatOS was restarted while this version was written or built. Ask again.";
        }

        // An answer of the AI that was waiting or being written: the same, or the app would stay busy for good.
        var stuckMessages = await db.BuiltMessages
            .Where(m => m.State == Builder.BuilderMessageState.Waiting || m.State == Builder.BuilderMessageState.Writing)
            .ToListAsync(ct);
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

    private async Task RunAsync(long id, CancellationToken stoppingToken)
    {
        if (!_queue.Work.TryRemove(id, out var work))
        {
            return;
        }

        // A job may wait for an engine that is being redeployed; a page never does (see EngineClient.StartGrace).
        EngineClient.InJob.Value = true;
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == id, stoppingToken);
        if (job is null)
        {
            return;
        }

        job.Status = JobStatus.Running;
        job.StartedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(stoppingToken);

        // Every line written while the job runs says which job and which app (the Logs page, the log of an app).
        using var logScope = _logger.BeginScope(new Dictionary<string, object?> { [Logging.LogScope.JobIdKey] = id, [Logging.LogScope.AppKey] = job.AppSlug });
        _logger.LogInformation("Job {JobId} started: {Title}", id, job.Title);
        _logs.Start(id);
        var context = new JobContext(id, job.AppSlug, scope.ServiceProvider, _logs, stoppingToken);
        using var flushTimer = new PeriodicTimer(FlushInterval);
        using var flushStop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var flushTask = FlushLoopAsync(id, flushTimer, flushStop.Token);

        string? error = null;
        try
        {
            context.Log($"▶ {job.Title}");
            await work(context);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            error = "Cancelled: MatOS is shutting down.";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Job {JobId} ({Title}) failed.", id, job.Title);
            error = Logging.LogRedactor.Redact(ex.Message);
        }

        await flushStop.CancelAsync();
        await flushTask;

        context.Log(error is null ? "✔ Done." : $"✘ Failed: {error}");
        if (error is null)
        {
            _logger.LogInformation("Job {JobId} done in {Elapsed}: {Title}", id, DateTime.UtcNow - job.StartedAt, job.Title);
        }
        else
        {
            _logger.LogWarning("Job {JobId} failed after {Elapsed}: {Title}: {Error}", id, DateTime.UtcNow - job.StartedAt, job.Title, error);
        }

        var log = _logs.Snapshot(id);
        if (log.Length > Job.MaxLogLength)
        {
            log = "… (earlier output trimmed)\n" + log[^Job.MaxLogLength..];
        }

        // The job may have changed the tracked entities of this scope; write the result on a fresh read of the row.
        db.ChangeTracker.Clear();
        await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(
            s => s
                .SetProperty(j => j.Status, error is null ? JobStatus.Succeeded : JobStatus.Failed)
                .SetProperty(j => j.Error, error)
                .SetProperty(j => j.Log, log)
                .SetProperty(j => j.FinishedAt, DateTime.UtcNow)
                .SetProperty(j => j.UpdateDate, DateTime.UtcNow),
            CancellationToken.None);

        _logs.Remove(id);
    }

    /// <summary>Writes the growing log to the database every few seconds, so a crash keeps what was done so far.</summary>
    private async Task FlushLoopAsync(long id, PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            while (await timer.WaitForNextTickAsync(ct))
            {
                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
                var snapshot = _logs.Snapshot(id);
                await db.Jobs.Where(j => j.Id == id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Log, snapshot), ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The job ended.
        }
    }
}
