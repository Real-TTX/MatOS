using System.Data.Common;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MatOS.Core.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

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
    public async Task A_job_without_its_row_is_skipped_quietly_and_the_lane_goes_on()
    {
        await using var h = await Harness.StartAsync();
        var ranMissing = false;
        h.Queue.Enqueue(987654, _ => { ranMissing = true; return Task.CompletedTask; });
        var next = await h.Jobs.EnqueueAsync(JobKind.Provision, "Next", null, _ => Task.CompletedTask);

        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(next)).Status);
        Assert.False(ranMissing);
        // Skipped with a warning, not as an error of the lane (which would try to fail a job that does not exist).
        Assert.Contains(h.Log.Lines, l => l.Level == LogLevel.Warning && l.Text.Contains("987654", StringComparison.Ordinal));
        Assert.DoesNotContain(h.Log.Lines, l => l.Level >= LogLevel.Error);
    }

    [Fact]
    public async Task A_job_whose_row_is_saved_but_whose_work_comes_a_moment_later_is_not_taken_for_an_interrupted_one()
    {
        await using var h = await Harness.StartAsync(start: false);
        // A page writes a job while the worker starts: the row is there, its work is handed over a moment later (JobService.EnqueueAsync).
        var ticket = h.Queue.BeginSave();
        var row = await h.Database.AddJobAsync("Being written", JobStatus.Queued);
        await h.Runner.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        h.Logs.Start(row.Id);
        h.Queue.Enqueue(row.Id, _ => Task.CompletedTask);
        h.Queue.EndSave(ticket);

        var ended = await h.WaitEndAsync(row.Id);
        Assert.Equal(JobStatus.Succeeded, ended.Status);
    }

    [Fact]
    public async Task What_an_earlier_MatOS_left_is_found_by_who_holds_it_not_by_its_date()
    {
        // The clock of a computer that restarted may be behind: the rows of the earlier MatOS are dated "later" than this start. They are taken all the same.
        await using var h = await Harness.StartAsync(start: false);
        var left = await h.Database.AddJobAsync("Left, dated in the future", JobStatus.Running);
        var app = new InstalledApp { Slug = "future", Name = "Future", CatalogId = "future", Lifecycle = AppLifecycle.Installing, ProjectName = "matos-future" };
        h.Database.Db.InstalledApps.Add(app);
        await h.Database.Db.SaveChangesAsync();
        var (built, version, message) = await h.BuiltAppAsync("future-build");
        var future = DateTime.UtcNow.AddDays(2);
        await h.Database.Db.Jobs.Where(j => j.Id == left.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.CreateDate, future).SetProperty(j => j.UpdateDate, future));
        await h.Database.Db.InstalledApps.Where(a => a.Id == app.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.UpdateDate, future));
        await h.Database.Db.BuiltVersions.Where(v => v.Id == version).ExecuteUpdateAsync(s => s.SetProperty(v => v.UpdateDate, future));

        await h.Runner.StartAsync(CancellationToken.None);

        Assert.StartsWith("Interrupted", (await h.WaitEndAsync(left.Id)).Error);
        await using var db = h.Database.NewContext();
        Assert.Equal(AppLifecycle.Failed, (await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == app.Id)).Lifecycle);
        Assert.Equal(BuildState.Failed, (await db.BuiltVersions.AsNoTracking().SingleAsync(v => v.Id == version)).State);
        Assert.Equal(BuilderMessageState.Failed, (await db.BuiltMessages.AsNoTracking().SingleAsync(m => m.Id == message)).State);
        Assert.False(h.Live.IsQueued(built));
    }

    [Fact]
    public async Task What_an_earlier_MatOS_left_is_interrupted_and_what_this_one_holds_is_not()
    {
        await using var h = await Harness.StartAsync(start: false);
        var left = await h.Database.AddJobAsync("Left by an earlier MatOS", JobStatus.Running);
        var leftApp = new InstalledApp { Slug = "left", Name = "Left", CatalogId = "left", Lifecycle = AppLifecycle.Installing, ProjectName = "matos-left" };
        var heldApp = new InstalledApp { Slug = "held", Name = "Held", CatalogId = "held", Lifecycle = AppLifecycle.Installing, ProjectName = "matos-held" };
        // Installing since the earlier MatOS; a backup of it queued now does not own that state, so the app is still taken.
        var backedUp = new InstalledApp { Slug = "backed", Name = "Backed", CatalogId = "backed", Lifecycle = AppLifecycle.Installing, ProjectName = "matos-backed" };
        h.Database.Db.InstalledApps.AddRange(leftApp, heldApp, backedUp);
        await h.Database.Db.SaveChangesAsync();
        var (built, version, _) = await h.BuiltAppAsync("held-build");
        var gate = new TaskCompletionSource();
        var held = await h.Jobs.EnqueueAsync(JobKind.Install, "Install Held", heldApp, _ => gate.Task);
        await h.Jobs.EnqueueAsync(JobKind.Backup, "Back up Backed", backedUp, _ => Task.CompletedTask);
        var build = await h.Jobs.EnqueueAsync(JobKind.Build, "Build Held", null, _ => gate.Task, lane: JobLane.Builder);
        h.Live.Queued(built, build);
        await h.Runner.StartAsync(CancellationToken.None);

        var interrupted = await h.WaitEndAsync(left.Id);
        Assert.StartsWith("Interrupted", interrupted.Error);
        await h.WaitAsync(held, j => j.Status == JobStatus.Running);
        await using (var db = h.Database.NewContext())
        {
            Assert.Equal(AppLifecycle.Failed, (await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == leftApp.Id)).Lifecycle);
            Assert.Equal(AppLifecycle.Installing, (await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == heldApp.Id)).Lifecycle);
            Assert.Equal(AppLifecycle.Failed, (await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == backedUp.Id)).Lifecycle);
            Assert.Equal(BuildState.Queued, (await db.BuiltVersions.AsNoTracking().SingleAsync(v => v.Id == version)).State);
        }

        gate.SetResult();
        Assert.Equal(JobStatus.Succeeded, (await h.WaitEndAsync(held)).Status);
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
        await h.UntilAsync(() => h.Logs.LastWrite(running) is not null, "the first line of its log");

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

    [Fact]
    public async Task Cancel_of_a_waiting_task_leaves_an_app_alone_that_another_task_installs()
    {
        await using var h = await Harness.StartAsync();
        var app = new InstalledApp { Slug = "restored", Name = "Restored", CatalogId = "restored", Lifecycle = AppLifecycle.Installing, ProjectName = "matos-restored" };
        h.Database.Db.InstalledApps.Add(app);
        await h.Database.Db.SaveChangesAsync();
        var restore = await h.Jobs.EnqueueAsync(JobKind.Restore, "Restore Restored", app, ctx => Task.Delay(Timeout.Infinite, ctx.Cancellation));
        var backup = await h.Jobs.EnqueueAsync(JobKind.Backup, "Back up Restored", app, _ => Task.CompletedTask);
        await h.WaitAsync(restore, j => j.Status == JobStatus.Running);

        Assert.Equal(JobCancel.Dropped, await h.Jobs.CancelAsync(backup, "Matthias"));
        await using (var db = h.Database.NewContext())
        {
            Assert.Equal(AppLifecycle.Installing, (await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == app.Id)).Lifecycle);
        }

        // The restore owns the state: stopping it fails the app (Retry or Remove).
        Assert.Equal(JobCancel.Stopping, await h.Jobs.CancelAsync(restore, "Matthias"));
        await h.WaitEndAsync(restore);
        await using (var db = h.Database.NewContext())
        {
            Assert.Equal(AppLifecycle.Failed, (await db.InstalledApps.AsNoTracking().SingleAsync(a => a.Id == app.Id)).Lifecycle);
        }
    }

    [Theory]
    [InlineData(JobKind.Install, false, true)]
    [InlineData(JobKind.Install, true, true)]
    [InlineData(JobKind.Uninstall, false, false)]
    [InlineData(JobKind.Uninstall, true, true)]
    [InlineData(JobKind.Restore, false, false)]
    [InlineData(JobKind.Restore, true, true)]
    [InlineData(JobKind.Backup, true, false)]
    [InlineData(JobKind.Update, true, false)]
    public void Only_the_job_that_owns_an_apps_state_settles_it(JobKind kind, bool started, bool owns)
        => Assert.Equal(owns, JobService.OwnsAppState(kind, started));

    [Fact]
    public async Task Cancel_of_a_waiting_build_frees_the_app_and_fails_its_version()
    {
        await using var h = await Harness.StartAsync();
        var (built, version, message) = await h.BuiltAppAsync("waiting-build");
        // Another job of the builder's lane runs: the build waits behind it.
        var other = await h.Jobs.EnqueueAsync(JobKind.Build, "Build something else", null, ctx => Task.Delay(Timeout.Infinite, ctx.Cancellation), lane: JobLane.Builder);
        var build = await h.Jobs.EnqueueAsync(JobKind.Build, "Build version 1 of Waiting", null, _ => Task.CompletedTask, lane: JobLane.Builder);
        h.Live.Queued(built, build);
        await h.WaitAsync(other, j => j.Status == JobStatus.Running);

        Assert.Equal(JobCancel.Dropped, await h.Jobs.CancelAsync(build, "Matthias"));

        Assert.False(h.Live.IsQueued(built));
        await using (var db = h.Database.NewContext())
        {
            var v = await db.BuiltVersions.AsNoTracking().SingleAsync(x => x.Id == version);
            Assert.Equal(BuildState.Failed, v.State);
            Assert.Equal("Cancelled by Matthias before it started.", v.Error);
            Assert.Equal(BuilderMessageState.Failed, (await db.BuiltMessages.AsNoTracking().SingleAsync(x => x.Id == message)).State);
        }

        await h.Jobs.CancelAsync(other, "Matthias");
    }

    [Fact]
    public async Task Cancel_of_a_build_before_it_wrote_its_id_fails_its_version()
    {
        await using var h = await Harness.StartAsync();
        var (built, version, _) = await h.BuiltAppAsync("early-build");
        var build = await h.Jobs.EnqueueAsync(JobKind.Build, "Build version 1 of Early", null, ctx => Task.Delay(Timeout.Infinite, ctx.Cancellation), lane: JobLane.Builder);
        h.Live.Queued(built, build);
        await h.WaitAsync(build, j => j.Status == JobStatus.Running);

        Assert.Equal(JobCancel.Stopping, await h.Jobs.CancelAsync(build, "Matthias"));
        await h.WaitEndAsync(build);

        Assert.False(h.Live.IsQueued(built));
        Assert.Null(h.Live.AppOf(build));
        await using var db = h.Database.NewContext();
        Assert.Equal(BuildState.Failed, (await db.BuiltVersions.AsNoTracking().SingleAsync(x => x.Id == version)).State);
    }

    [Fact]
    public async Task A_job_of_the_builder_that_ends_lets_go_of_its_app()
    {
        await using var h = await Harness.StartAsync();
        // Use an earlier version (RunUseAsync writes no job id): queued, run, over.
        var use = await h.Jobs.EnqueueAsync(JobKind.Build, "Use version 1 of Used", null, _ => Task.CompletedTask, lane: JobLane.Builder);
        h.Live.Queued(4242, use);
        await h.WaitEndAsync(use);
        await h.UntilAsync(() => h.Live.AppOf(use) is null, "the hold released");
        Assert.False(h.Live.IsQueued(4242));
    }

    [Fact]
    public void A_line_of_a_job_that_is_over_brings_its_log_back_nowhere()
    {
        var logs = new JobLogStore();
        logs.Start(5);
        logs.Append(5, "working");
        Assert.NotNull(logs.LastWrite(5));
        logs.Remove(5);

        // The work the worker left behind writes on.
        logs.Append(5, "still working");
        Assert.False(logs.IsLive(5));
        Assert.Null(logs.LastWrite(5));
        Assert.Equal(string.Empty, logs.Snapshot(5));
    }

    [Fact]
    public void A_note_that_comes_after_the_job_is_over_holds_nothing()
    {
        var live = new BuilderLive();
        live.Release(77);
        live.Queued(9, 77);
        Assert.False(live.IsQueued(9));
        Assert.Null(live.AppOf(77));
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

        public BuilderLive Live { get; } = new();

        public ListLogger<JobRunnerService> Log { get; } = new();

        public static async Task<Harness> StartAsync(TimeSpan? limit = null, TimeSpan? grace = null, bool start = true, params IInterceptor[] interceptors)
        {
            var h = new Harness { Database = await TestDatabase.CreateAsync(interceptors) };
            var services = new ServiceCollection();
            services.AddScoped(_ => h.Database.NewContext());
            h._services = services.BuildServiceProvider();
            h.Runner = new JobRunnerService(h._services.GetRequiredService<IServiceScopeFactory>(), h.Queue, h.Logs, h.Log, h.Live)
            {
                LimitOf = _ => limit ?? TimeSpan.FromMinutes(5),
                StopGrace = grace ?? TimeSpan.FromSeconds(5),
                LaneRestartPause = TimeSpan.FromMilliseconds(50),
            };
            h.Jobs = new JobService(h.Database.Db, h.Queue, h.Logs, builderLive: h.Live);
            if (start)
            {
                // (what a test sets up afterwards is this process's, not left by an earlier one)
                await h.Runner.StartAsync(CancellationToken.None);
                await h.Runner.Recovered;
            }

            return h;
        }

        /// <summary>A built app with a version waiting to be built and a question waiting for the AI, neither with a job id yet (the builder writes it when its job starts).</summary>
        public async Task<(long App, long Version, long Message)> BuiltAppAsync(string slug)
        {
            var app = new BuiltApp { Slug = slug, Name = slug };
            Database.Db.BuiltApps.Add(app);
            await Database.Db.SaveChangesAsync();
            var version = new BuiltVersion { BuiltAppId = app.Id, Number = 1, Prompt = "An app", State = BuildState.Queued };
            var message = new BuiltMessage { BuiltAppId = app.Id, Kind = BuilderMessageKind.Ask, Text = "?", State = BuilderMessageState.Waiting };
            Database.Db.BuiltVersions.Add(version);
            Database.Db.BuiltMessages.Add(message);
            await Database.Db.SaveChangesAsync();
            return (app.Id, version.Id, message.Id);
        }

        public async Task UntilAsync(Func<bool> condition, string what)
        {
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while (!condition())
            {
                if (DateTime.UtcNow > deadline)
                {
                    Assert.Fail("Waited in vain for " + what + ".");
                }

                await Task.Delay(20);
            }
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

    /// <summary>A logger that keeps what it is told.</summary>
    internal sealed class ListLogger<T> : ILogger<T>
    {
        private readonly List<(LogLevel Level, string Text)> _lines = [];

        public IReadOnlyList<(LogLevel Level, string Text)> Lines
        {
            get
            {
                lock (_lines)
                {
                    return _lines.ToList();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add((logLevel, formatter(state, exception)));
            }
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
