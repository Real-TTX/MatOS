using MatOS.Core.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace MatOS.Core.Updates;

/// <summary>What *Update all* (Settings, Updates) decides from: what the last looks found and what runs now.</summary>
public sealed class UpdateAllInput
{
    /// <summary>The installed apps and engines, in the order of the night (<see cref="AutoUpdate.Order"/>: the engines first).</summary>
    public IReadOnlyList<long> Installed { get; init; } = [];

    public UpdateSettings Settings { get; init; } = new();

    /// <summary>The apps with an update of their own queued or running: they are not taken twice.</summary>
    public IReadOnlySet<long> BusyApps { get; init; } = new HashSet<long>();

    /// <summary>A check or an install of this computer waits or runs, or it restarts.</summary>
    public bool HostBusy { get; init; }

    /// <summary>MatOS updates itself already (its job, or the helper has not reported yet).</summary>
    public bool SelfBusy { get; init; }
}

/// <summary>What *Update all* does, in this order: the apps (engines first), this computer, MatOS itself last.</summary>
/// <param name="Apps">The apps with something new that are looked for (not off), in the order of the night.</param>
/// <param name="Host">The updates of this computer are installed: MatOS can (apt, MatDock answered, the check worked) and some wait.</param>
/// <param name="HostPending">How many updates wait on this computer.</param>
/// <param name="HostRestart">This computer needs a restart afterwards (now already, or it will once the updates are in): never done by Update all.</param>
/// <param name="Self">A newer MatOS is there: it updates itself last and restarts.</param>
public sealed record UpdateAllPlan(IReadOnlyList<long> Apps, bool Host, int HostPending, bool HostRestart, bool Self)
{
    /// <summary>How many things wait: each app, this computer, MatOS.</summary>
    public int Count => Apps.Count + (Host ? 1 : 0) + (Self ? 1 : 0);

    public bool Empty => Count == 0;

    /// <summary>The screen locks while it runs (MatOS or this computer are updated; apps alone never lock it).</summary>
    public bool LocksScreen => Host || Self;
}

/// <summary>
/// *Update all* on Settings, Updates (docs/ARCHITECTURE.md "Settings, Updates"), pure apart from <see cref="Job"/>: one job that updates everything that waits, in a
/// safe order. First the apps and engines (each as *Update* does it, a backup first when chosen; one that fails does not stop the others), then this computer
/// (only when MatOS can update it unattended: apt on the host, MatDock answered, the check worked; a restart it needs afterwards stays a click of its own, it stops
/// every app), and MatOS itself last, because it restarts. If Docker is among the updates of this computer, Docker restarts with MatOS in it and the part of
/// MatOS is left for the next click.
/// </summary>
public static class UpdateAll
{
    public const string JobTitle = "Update all";

    public static UpdateAllPlan Plan(UpdateAllInput input)
    {
        var settings = input.Settings;
        var apps = AppUpdateRules.Waiting(settings, input.Installed).Where(id => !input.BusyApps.Contains(id)).ToList();
        var host = settings.Host;
        var takeHost = !input.HostBusy && host.Manageable && host.Pending > 0;
        var self = !input.SelfBusy && settings.Pending is null && settings.Check?.Available == true;
        return new UpdateAllPlan(apps, takeHost, takeHost ? host.Pending : 0, host.Manageable && host.RebootRequired, self);
    }

    /// <summary>The headline of the page: <c>3 updates available</c>, <c>Everything is up to date</c>.</summary>
    public static string Headline(UpdateAllPlan plan)
        => plan.Count switch
        {
            0 => "Everything is up to date",
            1 => "1 update available",
            var n => $"{n} updates available",
        };

    /// <summary>What waits, in the order it is done: <c>2 apps, this computer (12 updates), MatOS</c>; null when nothing does.</summary>
    public static string? Parts(UpdateAllPlan plan)
    {
        var parts = new List<string>();
        if (plan.Apps.Count > 0)
        {
            parts.Add(plan.Apps.Count == 1 ? "1 app" : $"{plan.Apps.Count} apps");
        }

        if (plan.Host)
        {
            parts.Add($"this computer ({(plan.HostPending == 1 ? "1 update" : $"{plan.HostPending} updates")})");
        }

        if (plan.Self)
        {
            parts.Add("MatOS");
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>The question before it starts: what is done, in which order, and what is away meanwhile.</summary>
    public static string Confirm(UpdateAllPlan plan, bool backupFirst)
    {
        var steps = new List<string>();
        if (plan.Apps.Count > 0)
        {
            steps.Add((plan.Apps.Count == 1 ? "the app" : $"the {plan.Apps.Count} apps") + (backupFirst ? ", each backed up first" : string.Empty));
        }

        if (plan.Host)
        {
            steps.Add("this computer (if Docker is among its updates, every app restarts for a moment, MatOS too)");
        }

        if (plan.Self)
        {
            steps.Add("MatOS itself, which restarts and is away for a minute");
        }

        var text = "Update everything that waits? " + Order(steps) + ".";
        if (plan.HostRestart)
        {
            text += " This computer needs a restart afterwards: that stays your click, it stops every app for a few minutes.";
        }

        return text;
    }

    private static string Order(List<string> steps)
        => steps.Count switch
        {
            0 => "Nothing waits",
            1 => char.ToUpperInvariant(steps[0][0]) + steps[0][1..],
            _ => "First " + steps[0] + string.Concat(steps.Skip(1).Select((s, i) => (i == steps.Count - 2 ? ", last " : ", then ") + s)),
        };

    /// <summary>Which part a running *Update all* is in, from its log: <c>apps</c>, <c>host</c> or <c>matos</c>.</summary>
    public static string Phase(string log)
    {
        var host = log.LastIndexOf(AutoUpdate.HostSection, StringComparison.Ordinal);
        var self = log.LastIndexOf(AutoUpdate.SelfSection, StringComparison.Ordinal);
        return self > host ? "matos" : host >= 0 ? "host" : "apps";
    }

    /// <summary>The job: the parts of <paramref name="plan"/> one after the other, with the lines of the night (the update screen reads them).</summary>
    public static Func<JobContext, Task> Job(UpdateAllPlan plan, bool backupFirst)
        => async ctx =>
        {
            var services = ctx.Services;
            var ct = ctx.Cancellation;
            var failed = new List<string>();
            var updated = 0;
            string? computer = null;
            var restarting = false;

            if (plan.Apps.Count > 0)
            {
                var run = await services.GetRequiredService<AppUpdateService>().UpdateManyAsync(plan.Apps, backupFirst, ctx.Log, ct);
                updated = run.Updated;
                failed.AddRange(run.Failed);
            }

            if (plan.Host)
            {
                ctx.Log(AutoUpdate.HostSection);
                var host = services.GetRequiredService<HostUpdateService>();
                try
                {
                    var state = await host.CheckAsync(ctx.Log, ct);
                    if (state.Manageable && state.Pending > 0)
                    {
                        state = await host.InstallAsync(ctx.Log, ct);
                        computer = "This computer was updated.";
                    }

                    if (state.RebootRequired)
                    {
                        ctx.Log("This computer needs a restart to finish: Settings, Updates restarts it.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ctx.Log($"This computer could not be updated: {ex.Message}");
                    failed.Add("this computer");
                }
            }

            if (plan.Self)
            {
                ctx.Log(AutoUpdate.SelfSection);
                try
                {
                    restarting = await services.GetRequiredService<SelfUpdateService>().RunAsync(ctx.Log, unattended: false, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    ctx.Log($"MatOS could not be updated: {ex.Message}");
                    failed.Add("MatOS");
                }
            }

            var status = AutoUpdate.Summary(updated, failed, restarting, computer);
            ctx.Log(status);
            if (failed.Count > 0)
            {
                throw new InvalidOperationException(status);
            }
        };
}
