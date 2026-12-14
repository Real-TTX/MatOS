using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Updates;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>The download of MatOS's new image never hangs the update (and with it the update screen) for hours: a silent <c>docker pull</c> is stopped.</summary>
public class SelfUpdatePullTests
{
    /// <summary>A docker that prints its lines with a pause between them, then (optionally) says nothing until it is stopped.</summary>
    private sealed class FakeCli(TimeSpan pause, int lines, bool hangAfter) : DockerCli(Options.Create(new MatOSOptions()), NullLogger<DockerCli>.Instance)
    {
        public List<string> Args { get; } = [];

        public override async Task<int> StreamAsync(IEnumerable<string> args, Action<string> onLine, string? workingDirectory = null, CancellationToken ct = default)
        {
            Args.AddRange(args);
            for (var i = 0; i < lines; i++)
            {
                await Task.Delay(pause, ct);
                onLine($"layer{i}: Download complete");
            }

            if (hangAfter)
            {
                await Task.Delay(Timeout.Infinite, ct);
            }

            return 0;
        }
    }

    [Fact]
    public async Task A_pull_that_says_nothing_for_too_long_is_stopped_with_the_reason()
    {
        var cli = new FakeCli(TimeSpan.FromMilliseconds(10), 2, hangAfter: true);
        var log = new List<string>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => SelfUpdateService.PullAsync(cli, "ghcr.io/real-ttx/matos:latest", log.Add, TimeSpan.FromMilliseconds(300), CancellationToken.None));

        Assert.Contains("hung", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ghcr.io/real-ttx/matos:latest", ex.Message, StringComparison.Ordinal);
        Assert.Equal(["pull", "ghcr.io/real-ttx/matos:latest"], cli.Args);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public async Task A_pull_that_keeps_reporting_may_take_longer_than_the_limit_in_all()
    {
        // 8 lines 100 ms apart: 800 ms in all, never 300 ms without a line.
        var cli = new FakeCli(TimeSpan.FromMilliseconds(100), 8, hangAfter: false);
        var log = new List<string>();

        var exit = await SelfUpdateService.PullAsync(cli, "ghcr.io/real-ttx/matos:latest", log.Add, TimeSpan.FromMilliseconds(300), CancellationToken.None);

        Assert.Equal(0, exit);
        Assert.Equal(8, log.Count);
    }

    [Fact]
    public async Task A_cancelled_job_is_a_cancellation_not_a_hung_download()
    {
        var cli = new FakeCli(TimeSpan.FromMilliseconds(10), 1, hangAfter: true);
        using var job = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => SelfUpdateService.PullAsync(cli, "ghcr.io/real-ttx/matos:latest", _ => { }, TimeSpan.FromMinutes(5), job.Token));
    }

    [Fact]
    public void The_limit_leaves_a_slow_line_time()
        => Assert.True(SelfUpdateService.PullStallLimit >= TimeSpan.FromMinutes(10));
}
