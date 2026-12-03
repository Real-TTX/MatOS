using System.Data.Common;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>
/// The queue never gets stuck (<see cref="JobRunnerService"/>, docs/ARCHITECTURE.md "How a long task runs"): an error around a job (its row gone, the database refusing
/// the write that marks it running, work that throws before it awaits) fails that job and the lane goes on; a job over its time limit is stopped, also when
/// its work ignores the cancellation; Cancel drops a job that waits and stops one that runs (<see cref="JobService.CancelAsync"/>).
/// </summary>
public class JobRunnerTests
{
    [Fact]
    public async Task The_lane_goes_on_when_marking_a_job_running_fails()
    {
        var refuse = new RefuseJobUpdates(times: 1);
        await using var h = await Harness.StartAsync(interceptors: refuse);
        refuse.Armed = true;
        var ranFirst = false;
        var first = await h.Jobs.EnqueueAsync(JobKind.Provision, "First", null, _ => { ranFirst = true; return Task.CompletedTask; });
        var second = await h.Jobs.EnqueueAsync(JobKind.Provision, "Second", null, _ => Task.CompletedTask);

        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(second)).Status);
        var failed = await h.WaitEndAsync(first);
        Assert.Equal(JobStatus.Failed, failed.Status);
        Assert.StartsWith("MatOS could not run this task: ", failed.Error);
        Assert.False(ranFirst);
        Assert.Empty(h.Queue.Running);
    }

    [Fact]
    public async Task A_job_without_its_row_is_skipped_and_the_lane_goes_on()
    {
        await using var h = await Harness.StartAsync();
        var ranMissing = false;
        h.Queue.Enqueue(987654, _ => { ranMissing = true; return Task.CompletedTask; });
        var next = await h.Jobs.EnqueueAsync(JobKind.Provision, "Next", null, _ => Task.CompletedTask);

        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(next)).Status);
        Assert.False(ranMissing);
        Assert.False(h.Queue.Work.ContainsKey(987654));
    }

    [Fact]
    public async Task Work_that_throws_before_it_awaits_fails_its_job_only()
    {
        await using var h = await Harness.StartAsync();
        var broken = await h.Jobs.EnqueueAsync(JobKind.Provision, "Broken", null, _ => throw new InvalidOperationException("Nothing to connect."));
        var next = await h.Jobs.EnqueueAsync(JobKind.Provision, "Next", null, _ => Task.CompletedTask);

        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(next)).Status);
        var failed = await h.WaitEndAsync(broken);
        Assert.Equal("Nothing to connect.", failed.Error);
        Assert.Contains("✘ Failed: Nothing to connect.", failed.Log);
    }

    [Fact]
    public async Task A_job_over_its_time_limit_is_stopped_and_the_next_runs()
    {
        await using var h = await Harness.StartAsync(limit: TimeSpan.FromMilliseconds(300));
        var slow = await h.Jobs.EnqueueAsync(JobKind.Backup, "Back up Slow", null, ctx => Task.Delay(Timeout.Infinite, ctx.Cancellation));
        var next = await h.Jobs.EnqueueAsync(JobKind.Provision, "Next", null, _ => Task.CompletedTask);

        var stopped = await h.WaitEndAsync(slow);
        Assert.Equal(JobStatus.Failed, stopped.Status);
        Assert.Equal("Took longer than 1 s: stopped.", stopped.Error);
        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(next)).Status);
    }

    [Fact]
    public async Task Work_that_ignores_the_cancellation_is_left_behind()
    {
        await using var h = await Harness.StartAsync(limit: TimeSpan.FromMilliseconds(200), grace: TimeSpan.FromMilliseconds(200));
        var never = new TaskCompletionSource();
        var stuck = await h.Jobs.EnqueueAsync(JobKind.Provision, "Stuck", null, _ => never.Task);
        var next = await h.Jobs.EnqueueAsync(JobKind.Provision, "Next", null, _ => Task.CompletedTask);

        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(next)).Status);
        var left = await h.WaitEndAsync(stuck);
        Assert.StartsWith("Took longer than", left.Error);
        Assert.Contains("leaves it behind", left.Log);
        never.SetResult();
    }

    [Fact]
    public async Task Cancel_drops_a_waiting_job_and_stops_the_running_one()
    {
        await using var h = await Harness.StartAsync();
        var app = new InstalledApp { Slug = "waits", Name = "Waits", CatalogId = "waits", Lifecycle = AppLifecycle.Installing, ProjectName = "matos-waits" };
        h.Database.Db.InstalledApps.Add(app);
        await h.Database.Db.SaveChangesAsync();

        var running = await h.Jobs.EnqueueAsync(JobKind.Provision, "Runs long", null, ctx => Task.Delay(Timeout.Infinite, ctx.Cancellation));
        var ranWaiting = false;
        var waiting = await h.Jobs.EnqueueAsync(JobKind.Install, "Install Waits", app, _ => { ranWaiting = true; return Task.CompletedTask; });
        await h.WaitAsync(running, j => j.Status == JobStatus.Running);

        // Activity: how long the one in front runs, and what waits behind it.
        var front = h.Jobs.ProgressOf((await h.Jobs.GetAsync(running))!)!;
        Assert.True(front.Running);
        Assert.Equal(1, front.WaitingBehind);
        Assert.NotNull(front.LastWrite);
        Assert.Contains("1 waiting behind it", front.Describe(DateTime.UtcNow));
        Assert.Equal("Waiting for 1 task before it", h.Jobs.ProgressOf((await h.Jobs.GetAsync(waiting))!)!.Describe(DateTime.UtcNow));

        Assert.Equal(JobCancel.Dropped, await h.Jobs.CancelAsync(waiting, "Matthias"));
        var dropped = await h.WaitEndAsync(waiting);
        Assert.Equal("Cancelled by Matthias before it started.", dropped.Error);
        Assert.True(JobService.WasCancelled(dropped));
        Assert.False(h.Queue.Work.ContainsKey(waiting));
        await using (var db = h.Database.NewContext())
        {
            var settled = await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == app.Id);
            Assert.Equal(AppLifecycle.Failed, settled.Lifecycle);
        }

        Assert.Equal(JobCancel.Stopping, await h.Jobs.CancelAsync(running, "Matthias"));
        var stopped = await h.WaitEndAsync(running);
        Assert.Equal(JobStatus.Failed, stopped.Status);
        Assert.Equal("Cancelled by Matthias.", stopped.Error);
        Assert.Equal(JobCancel.NotActive, await h.Jobs.CancelAsync(running, "Matthias"));

        // The lane goes on, and the dropped job never ran.
        var after = await h.Jobs.EnqueueAsync(JobKind.Provision, "After", null, _ => Task.CompletedTask);
        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(after)).Status);
        Assert.False(ranWaiting);
    }

    [Fact]
    public async Task Cancel_ends_a_job_that_nothing_runs_any_more()
    {
        await using var database = await TestDatabase.CreateAsync();
        var orphan = await database.AddJobAsync("Lost in an old lane", JobStatus.Running);
        var jobs = new JobService(database.Db, new JobQueue(), new JobLogStore());

        Assert.False(jobs.ProgressOf(orphan)!.Known);
        Assert.Equal(JobCancel.Dropped, await jobs.CancelAsync(orphan.Id, "Matthias"));
        var ended = await jobs.GetAsync(orphan.Id);
        Assert.Equal(JobStatus.Failed, ended!.Status);
        Assert.StartsWith("Cancelled by Matthias.", ended.Error);
    }

    [Theory]
    [InlineData(JobKind.Start, 30 * 60)]
    [InlineData(JobKind.Provision, 60 * 60)]
    [InlineData(JobKind.Install, 2 * 3600)]
    [InlineData(JobKind.Build, 3 * 3600)]
    [InlineData(JobKind.Update, 6 * 3600)]
    [InlineData(JobKind.Backup, 12 * 3600)]
    public void Every_kind_has_a_generous_limit(JobKind kind, int seconds)
        => Assert.Equal(TimeSpan.FromSeconds(seconds), JobLimits.For(kind));

    [Fact]
    public void Limits_and_spans_in_words()
    {
        Assert.Equal("2 h", JobLimits.Words(TimeSpan.FromHours(2)));
        Assert.Equal("30 min", JobLimits.Words(TimeSpan.FromMinutes(30)));
        Assert.Equal("45 s", JobLimits.Words(TimeSpan.FromSeconds(45)));
        Assert.Equal("2 h 5 min", JobProgress.Span(TimeSpan.FromMinutes(125)));
        var now = new DateTime(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);
        var progress = new JobProgress(true, now.AddMinutes(-12), null, 0, 0, TimeSpan.FromHours(1), true);
        Assert.Equal("Running for 12 min · no output yet", progress.Describe(now));
    }

    /// <summary>The worker on a database of its own, with short limits.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private ServiceProvider _services = null!;

        public TestDatabase Database { get; private set; } = null!;

        public JobQueue Queue { get; } = new();

        public JobLogStore Logs { get; } = new();

        public JobRunnerService Runner { get; private set; } = null!;

        public JobService Jobs { get; private set; } = null!;

        public static async Task<Harness> StartAsync(TimeSpan? limit = null, TimeSpan? grace = null, params IInterceptor[] interceptors)
        {
            var h = new Harness { Database = await TestDatabase.CreateAsync(interceptors) };
            var services = new ServiceCollection();
            services.AddScoped(_ => h.Database.NewContext());
            h._services = services.BuildServiceProvider();
            h.Runner = new JobRunnerService(h._services.GetRequiredService<IServiceScopeFactory>(), h.Queue, h.Logs, NullLogger<JobRunnerService>.Instance)
            {
                LimitOf = _ => limit ?? TimeSpan.FromMinutes(5),
                StopGrace = grace ?? TimeSpan.FromSeconds(5),
                LaneRestartPause = TimeSpan.FromMilliseconds(50),
            };
            h.Jobs = new JobService(h.Database.Db, h.Queue, h.Logs);
            await h.Runner.StartAsync(CancellationToken.None);
            return h;
        }

        public async Task<Job> WaitAsync(long id, Func<Job, bool> until)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (true)
            {
                await using (var db = Database.NewContext())
                {
                    var job = await db.Jobs.AsNoTracking().SingleAsync(j => j.Id == id);
                    if (until(job))
                    {
                        return job;
                    }

                    if (DateTime.UtcNow > deadline)
                    {
                        Assert.Fail($"Job {id} stayed {job.Status} ({job.Error}).");
                    }
                }

                await Task.Delay(40);
            }
        }

        public Task<Job> WaitEndAsync(long id) => WaitAsync(id, j => j.Status is JobStatus.Succeeded or JobStatus.Failed);

        public async ValueTask DisposeAsync()
        {
            await Runner.StopAsync(CancellationToken.None);
            Runner.Dispose();
            await _services.DisposeAsync();
            await Database.DisposeAsync();
        }
    }

    /// <summary>Refuses the first <c>times</c> writes to a job's status, as SQLite does when its file is in trouble (not "busy": no retry helps).</summary>
    private sealed class RefuseJobUpdates(int times) : DbCommandInterceptor
    {
        private int _left = times;

        /// <summary>Off while the database is made (its migrations write too).</summary>
        public bool Armed { get; set; }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("UPDATE \"Job\"", StringComparison.Ordinal) && command.CommandText.Contains("\"Status\"", StringComparison.Ordinal)
                && Armed && Interlocked.Decrement(ref _left) >= 0)
            {
                throw new InvalidOperationException("disk I/O error");
            }

            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
