using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>The download of MatOS's new image never hangs the update (and with it the update screen) for hours: a silent <c>docker pull</c> is stopped.</summary>
public class SelfUpdatePullTests
{
    private const string Image = "ghcr.io/real-ttx/matos:latest";

    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(20);

    /// <summary>A clock the test moves by hand: how busy the machine is makes no difference to the limit.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];

        private TimeSpan _now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            _now += by;
            foreach (var timer in _timers.ToList())
            {
                timer.FireWhenDue();
            }
        }

        private sealed class ManualTimer(ManualTime time, TimerCallback callback, object? state) : ITimer
        {
            private TimeSpan? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : time._now + dueTime;
                return true;
            }

            public void FireWhenDue()
            {
                if (_due <= time._now)
                {
                    _due = null;
                    callback(state);
                }
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    /// <summary>A docker that prints its lines with a pause between them, then (optionally) says nothing until it is stopped.</summary>
    private sealed class FakeCli(ManualTime time, TimeSpan pause, int lines, bool hangAfter) : DockerCli(Options.Create(new MatOSOptions()), NullLogger<DockerCli>.Instance)
    {
        public List<string> Args { get; } = [];

        /// <summary>Whether the pull was still left alone one second before the limit.</summary>
        public bool RanUpToTheLimit { get; private set; }

        public override async Task<int> StreamAsync(IEnumerable<string> args, Action<string> onLine, string? workingDirectory = null, CancellationToken ct = default)
        {
            Args.AddRange(args);
            for (var i = 0; i < lines; i++)
            {
                time.Advance(pause);
                ct.ThrowIfCancellationRequested();
                onLine($"layer{i}: Download complete");
            }

            if (hangAfter)
            {
                time.Advance(Limit - TimeSpan.FromSeconds(1));
                RanUpToTheLimit = !ct.IsCancellationRequested;
                time.Advance(TimeSpan.FromSeconds(1));

                // Stopped by now; a limit that does not work ends the test here instead of hanging it.
                await Task.Delay(Timeout.Infinite, ct).WaitAsync(TimeSpan.FromSeconds(30), CancellationToken.None);
            }

            return 0;
        }
    }

    [Fact]
    public async Task A_pull_that_says_nothing_for_too_long_is_stopped_with_the_reason()
    {
        var time = new ManualTime();
        var cli = new FakeCli(time, TimeSpan.FromMinutes(1), 2, hangAfter: true);
        var log = new List<string>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => SelfUpdateService.PullAsync(cli, Image, log.Add, Limit, CancellationToken.None, time));

        Assert.Contains("hung: Docker reported nothing for 20 minutes", ex.Message, StringComparison.Ordinal);
        Assert.Contains(Image, ex.Message, StringComparison.Ordinal);
        Assert.Equal(["pull", Image], cli.Args);
        Assert.Equal(2, log.Count);
        Assert.True(cli.RanUpToTheLimit);
    }

    [Fact]
    public async Task A_pull_that_keeps_reporting_may_take_longer_than_the_limit_in_all()
    {
        // 8 lines 19 minutes apart: two and a half hours in all, never 20 minutes without a line.
        var time = new ManualTime();
        var cli = new FakeCli(time, TimeSpan.FromMinutes(19), 8, hangAfter: false);
        var log = new List<string>();

        var exit = await SelfUpdateService.PullAsync(cli, Image, log.Add, Limit, CancellationToken.None, time);

        Assert.Equal(0, exit);
        Assert.Equal(8, log.Count);
    }

    [Fact]
    public async Task A_cancelled_job_is_a_cancellation_not_a_hung_download()
    {
        var time = new ManualTime();
        var cli = new FakeCli(time, TimeSpan.FromMinutes(1), 2, hangAfter: true);
        using var job = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => SelfUpdateService.PullAsync(cli, Image, _ => job.Cancel(), Limit, job.Token, time));
    }

    [Fact]
    public void The_limit_leaves_a_slow_line_time()
        => Assert.True(SelfUpdateService.PullStallLimit >= TimeSpan.FromMinutes(10));
}
