using MatOS.Core.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Updates;

/// <summary>A node as *Update all* sees it: its id and name, whether MatDock reaches it, what its last look found and whether something runs on it already.</summary>
public sealed record UpdateAllNodeInput(long Id, string Name, bool Online, HostUpdateState State, bool Busy = false);

/// <summary>A node whose operating system *Update all* updates: how many updates wait, and whether it needs a restart already.</summary>
public sealed record UpdateAllNode(long Id, string Name, int Pending, bool Restart);

/// <summary>The block of a node on Settings, Updates as the headline and its notes read it: its name, its state in one word and why MatOS cannot update it.</summary>
public sealed record UpdateNodeBlock(string Name, UpdateBadge Badge, string? Reason = null);

/// <summary>What *Update all* (Settings, Updates) decides from: what the last looks found and what runs now.</summary>
public sealed class UpdateAllInput
{
    /// <summary>The installed apps and engines, in the order of the night (<see cref="AutoUpdate.Order"/>: the engines first).</summary>
    public IReadOnlyList<long> Installed { get; init; } = [];

    public UpdateSettings Settings { get; init; } = new();

    /// <summary>The apps with an update queued or running (their own, or in a job of several): they are not taken twice.</summary>
    public IReadOnlySet<long> BusyApps { get; init; } = new HashSet<long>();

    /// <summary>A check or an install of this computer waits or runs, or it restarts, or a job of several updates it.</summary>
    public bool HostBusy { get; init; }

    /// <summary>MatOS updates itself already (its job, the helper has not reported yet, or a job of several updates it last).</summary>
    public bool SelfBusy { get; init; }

    /// <summary>The nodes (not this machine), in the order of the page (by name).</summary>
    public IReadOnlyList<UpdateAllNodeInput> Nodes { get; init; } = [];
}

/// <summary>What *Update all* does, in this order: the apps (engines first), the nodes, this computer, MatOS itself last.</summary>
/// <param name="Apps">The apps it updates, in the order of the night: those with something new, and those whose look could not tell (<see cref="Unsure"/>).</param>
/// <param name="Host">The updates of this computer are installed: MatOS can (apt, MatDock answered, the check worked) and some wait.</param>
/// <param name="HostPending">How many updates wait on this computer.</param>
/// <param name="HostRestart">This computer needs a restart already (an update before asked for it). Update all never restarts it; whether the updates it installs
/// will need one is known only once they are in, so the question says that it may.</param>
/// <param name="Self">A newer MatOS is there: it updates itself last and restarts.</param>
public sealed record UpdateAllPlan(IReadOnlyList<long> Apps, bool Host, int HostPending, bool HostRestart, bool Self)
{
    /// <summary>How many of <see cref="Apps"/> could not be checked (a private image, a registry that did not answer): updated all the same, as at night.</summary>
    public int Unsure { get; init; }

    /// <summary>The nodes whose operating system it updates (before this computer), each as MatOS can update it unattended with something waiting.</summary>
    public IReadOnlyList<UpdateAllNode> Nodes { get; init; } = [];

    /// <summary>The nodes it leaves out because MatDock does not reach them now (a note says so).</summary>
    public IReadOnlyList<string> Offline { get; init; } = [];

    /// <summary>How many things it takes: each app, each node, this computer, MatOS (the number on its button).</summary>
    public int Count => Apps.Count + Nodes.Count + (Host ? 1 : 0) + (Self ? 1 : 0);

    /// <summary>How many of them are known to have something new (the headline counts these).</summary>
    public int Updates => Count - Unsure;

    public bool Empty => Count == 0;

    /// <summary>The screen locks while it runs (MatOS or this computer are updated; apps and nodes alone never lock it: MatOS stays).</summary>
    public bool LocksScreen => Host || Self;

    /// <summary>What the job takes, for the page while it waits or runs (<see cref="UpdateBatches"/>).</summary>
    public UpdateBatch Batch => new(Apps, Host, Self, Nodes.Select(n => n.Id).ToList());
}

/// <summary>The headline of Settings, Updates and the tone of its mark (<c>accent</c> updates, <c>ok</c>, <c>warn</c>, <c>error</c>, or none).</summary>
public sealed record UpdateHeadline(string Text, string Tone);

/// <summary>
/// *Update all* on Settings, Updates (docs/ARCHITECTURE.md "Settings, Updates"), pure apart from <see cref="Job"/>: one job that updates everything that waits, in a
/// safe order. First the apps and engines with something new, and those whose look could not tell (a private image: as the night does), each as *Update* does it
/// (a backup first when chosen and it has something new; one that fails does not stop the others), then each node that MatDock reaches (one that fails does not
/// stop the others; one that is offline is left out with a note), then this computer (only when MatOS can update it unattended: apt on the host, MatDock
/// answered, the check worked; a restart it needs afterwards stays a click of its own, it stops every app), and MatOS itself last, because it restarts. If Docker
/// is among the updates of this computer, Docker restarts with MatOS in it and the part of MatOS is left for the next click.
/// </summary>
public static class UpdateAll
{
    /// <summary>The log of Update all (the job's scope names the job).</summary>
    private static ILogger LoggerOf(IServiceProvider services)
        => services.GetService<ILoggerFactory>()?.CreateLogger(typeof(UpdateAll)) ?? NullLogger.Instance;

    public const string JobTitle = "Update all";

    public static UpdateAllPlan Plan(UpdateAllInput input)
    {
        var settings = input.Settings;
        var apps = new List<long>();
        var unsure = 0;
        foreach (var id in input.Installed.Where(id => !input.BusyApps.Contains(id)))
        {
            // Something new is taken whatever the app's choice for the night (off is about the night; this is a click, and the page shows it as waiting).
            if (settings.Apps.GetValueOrDefault(AppUpdatePolicy.Key(id))?.Pending == true)
            {
                apps.Add(id);
            }
            else if (AppUpdateRules.Unsure(settings, id))
            {
                apps.Add(id);
                unsure++;
            }
        }

        var nodes = new List<UpdateAllNode>();
        var offline = new List<string>();
        foreach (var node in input.Nodes)
        {
            if (!node.Online || node.State.Reach == HostReach.Offline)
            {
                offline.Add(node.Name);
            }
            else if (!node.Busy && node.State.Manageable && node.State.Pending > 0)
            {
                nodes.Add(new UpdateAllNode(node.Id, node.Name, node.State.Pending, node.State.RebootRequired));
            }
        }

        var host = settings.Host;
        var takeHost = !input.HostBusy && host.Manageable && host.Pending > 0;
        var self = !input.SelfBusy && settings.Pending is null && settings.Check?.Available == true;
        return new UpdateAllPlan(apps, takeHost, takeHost ? host.Pending : 0, host.Manageable && host.RebootRequired, self)
        {
            Unsure = unsure,
            Nodes = nodes,
            Offline = offline,
        };
    }

    /// <summary>
    /// The headline of the page from the plan and the state of the blocks (<see cref="UpdateBadges"/>): updates first, then what went wrong or could not be
    /// checked (a node that is offline among it), a restart, never looked; only when nothing of that is left <c>Everything is up to date</c>. A computer MatOS
    /// cannot update (the engines, another MatDock, not Debian or Ubuntu) is said as such instead of counted as up to date.
    /// </summary>
    public static UpdateHeadline Headline(UpdateAllPlan plan, UpdateBadge self, UpdateBadge host, UpdateBadge apps, IReadOnlyList<UpdateNodeBlock>? nodes = null)
    {
        nodes ??= [];
        if (plan.Updates > 0)
        {
            return new(plan.Updates == 1 ? "1 update available" : $"{plan.Updates} updates available", "accent");
        }

        var blocks = new List<UpdateBadge> { self, host, apps };
        blocks.AddRange(nodes.Select(n => n.Badge));
        if (blocks.Any(b => b.Key == UpdateBadges.Failed))
        {
            return new("An update did not work", "error");
        }

        if (plan.Unsure > 0 || blocks.Any(b => b.Key is UpdateBadges.Unsure or UpdateBadges.Offline))
        {
            return new("Not everything could be checked", "warn");
        }

        var restarts = nodes.Where(n => n.Badge.Key == UpdateBadges.Restart).Select(n => n.Name).ToList();
        var restartCount = restarts.Count + (host.Key == UpdateBadges.Restart ? 1 : 0);
        if (restartCount > 1)
        {
            return new($"{restartCount} computers need a restart", "warn");
        }

        if (host.Key == UpdateBadges.Restart)
        {
            return new("This computer needs a restart", "warn");
        }

        if (restarts.Count == 1)
        {
            return new($"{restarts[0]} needs a restart", "warn");
        }

        if (blocks.Any(b => b.Key == UpdateBadges.Unknown))
        {
            return new("Not checked yet", string.Empty);
        }

        return host.Key is UpdateBadges.Unavailable or UpdateBadges.Off || nodes.Any(n => n.Badge.Key is UpdateBadges.Unavailable or UpdateBadges.Off)
            ? new("MatOS and your apps are up to date", "ok")
            : new("Everything is up to date", "ok");
    }

    /// <summary>
    /// The lines under the headline: what did not work, what could not be checked, why this computer or a node is left out (offline among it), a restart; each
    /// says where to look. Empty when all is well.
    /// </summary>
    public static List<string> Notes(UpdateAllPlan plan, UpdateBadge self, UpdateBadge host, int failedApps, int unsureApps, string? hostReason,
        IReadOnlyList<UpdateNodeBlock>? nodes = null)
    {
        var notes = new List<string>();
        if (failedApps > 0)
        {
            notes.Add((failedApps == 1 ? "The last update of 1 app did not work" : $"The last updates of {failedApps} apps did not work") + ": see Apps; Update tries again.");
        }

        if (self.Key == UpdateBadges.Failed)
        {
            notes.Add($"The last update of MatOS did not work ({self.Label.ToLowerInvariant()}): see MatOS.");
        }

        if (unsureApps > 0)
        {
            notes.Add((unsureApps == 1 ? "1 app could not be checked" : $"{unsureApps} apps could not be checked")
                      + (plan.Unsure > 0 ? "; Update all updates " + (plan.Unsure == 1 ? "it" : "them") + " anyway, as the night does." : "; see Apps."));
        }

        if (self.Key == UpdateBadges.Unsure)
        {
            notes.Add("MatOS could not look for a newer version of itself: see MatOS.");
        }

        foreach (var node in nodes ?? [])
        {
            var name = node.Name;
            switch (node.Badge.Key)
            {
                case UpdateBadges.Offline:
                    notes.Add($"{name} is offline: it was not checked, and Update all leaves it out.");
                    break;
                case UpdateBadges.Unsure:
                    notes.Add($"{name} could not be checked: see {name}.");
                    break;
                case UpdateBadges.Failed:
                    notes.Add($"The last install on {name} did not work: see {name}.");
                    break;
                case UpdateBadges.Unavailable or UpdateBadges.Off when node.Reason is not null:
                    notes.Add(node.Reason);
                    break;
                case UpdateBadges.Restart:
                    notes.Add($"{name} needs a restart to finish its updates: your click, under {name}.");
                    break;
            }
        }

        if (host.Key == UpdateBadges.Unsure)
        {
            notes.Add("This computer could not be checked: see This computer.");
        }
        else if (host.Key == UpdateBadges.Failed)
        {
            notes.Add("The last install on this computer did not work: see This computer.");
        }
        else if (host.Key is UpdateBadges.Unavailable or UpdateBadges.Off && hostReason is not null)
        {
            notes.Add(hostReason);
        }
        else if (host.Key == UpdateBadges.Restart)
        {
            notes.Add("This computer needs a restart to finish its updates: your click, under This computer.");
        }

        return notes;
    }

    /// <summary>What it takes, in the order it is done: <c>2 apps, vm1 (3 updates), this computer (12 updates), MatOS</c>; null when nothing.</summary>
    public static string? Parts(UpdateAllPlan plan)
    {
        var parts = new List<string>();
        if (plan.Apps.Count > 0)
        {
            parts.Add((plan.Apps.Count == 1 ? "1 app" : $"{plan.Apps.Count} apps")
                      + (plan.Unsure == 0 ? string.Empty : plan.Apps.Count == 1 ? " (it could not be checked)" : $" ({plan.Unsure} could not be checked)"));
        }

        foreach (var node in plan.Nodes)
        {
            parts.Add($"{node.Name} ({UpdatesWord(node.Pending)})");
        }

        if (plan.Host)
        {
            parts.Add($"this computer ({UpdatesWord(plan.HostPending)})");
        }

        if (plan.Self)
        {
            parts.Add("MatOS");
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    private static string UpdatesWord(int n) => n == 1 ? "1 update" : $"{n} updates";

    /// <summary>The question before it starts: what is done, in which order, and what is away meanwhile.</summary>
    public static string Confirm(UpdateAllPlan plan, bool backupFirst)
    {
        var steps = new List<string>();
        if (plan.Apps.Count > 0)
        {
            var apps = plan.Apps.Count == 1 ? "the app" : $"the {plan.Apps.Count} apps";
            if (plan.Unsure > 0)
            {
                apps += plan.Apps.Count == 1 ? " (it could not be checked)" : $" ({plan.Unsure} of them could not be checked)";
            }

            steps.Add(apps + (backupFirst ? ", each backed up first when it has something new" : string.Empty));
        }

        foreach (var node in plan.Nodes)
        {
            steps.Add($"{node.Name} (if Docker is among its updates, its apps restart for a moment)");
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
        if (plan.Host)
        {
            text += plan.HostRestart
                ? " This computer needs a restart already; Update all does not restart it: that stays your click, it stops every app for a few minutes."
                : " If its updates need a restart, Update all does not do it: that stays your click, it stops every app for a few minutes.";
        }

        if (plan.Nodes.Count > 0)
        {
            var restart = plan.Nodes.Where(n => n.Restart).Select(n => n.Name).ToList();
            text += restart.Count > 0
                ? $" {string.Join(", ", restart)} {(restart.Count == 1 ? "needs" : "need")} a restart already; Update all does not restart a node: that stays your click."
                : plan.Host ? " Nor does it restart a node."
                : " If the updates of a node need a restart, Update all does not do it: that stays your click, it stops the apps on it for a few minutes.";
        }

        if (plan.Offline.Count > 0)
        {
            text += $" {string.Join(", ", plan.Offline)} {(plan.Offline.Count == 1 ? "is" : "are")} offline and left out.";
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

    /// <summary>Which part a running *Update all* is in, from its log: <c>apps</c>, <c>nodes</c>, <c>host</c> or <c>matos</c>.</summary>
    public static string Phase(string log)
    {
        var host = log.LastIndexOf(AutoUpdate.HostSection + "\n", StringComparison.Ordinal);
        if (host < 0 && log.EndsWith(AutoUpdate.HostSection, StringComparison.Ordinal))
        {
            host = log.Length - AutoUpdate.HostSection.Length;
        }

        var self = log.LastIndexOf(AutoUpdate.SelfSection, StringComparison.Ordinal);
        var node = log.LastIndexOf(AutoUpdate.NodeSectionPrefix, StringComparison.Ordinal);
        var last = Math.Max(host, Math.Max(self, node));
        return last < 0 ? "apps" : last == self ? "matos" : last == host ? "host" : "nodes";
    }

    /// <summary>The nodes a running job of several updates has begun, from its log (<see cref="AutoUpdate.NodeSection"/>), in order; the last is the one now.</summary>
    public static List<string> NodesStarted(string log)
        => log.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith(AutoUpdate.NodeSectionPrefix, StringComparison.Ordinal))
            .Select(l => l[AutoUpdate.NodeSectionPrefix.Length..].Trim())
            .ToList();

    /// <summary>The job: the parts of <paramref name="plan"/> one after the other, with the lines of the night (the update screen reads them).</summary>
    public static Func<JobContext, Task> Job(UpdateAllPlan plan, bool backupFirst)
        => async ctx =>
        {
            var services = ctx.Services;
            services.GetService<UpdateBatches>()?.Set(ctx.JobId, plan.Batch);
            var ct = ctx.Cancellation;
            var failed = new List<string>();
            var updated = 0;
            var computers = new List<string>();
            var restarting = false;

            if (plan.Apps.Count > 0)
            {
                var run = await services.GetRequiredService<AppUpdateService>().UpdateManyAsync(plan.Apps, backupFirst, ctx.Log, ct);
                updated = run.Updated;
                failed.AddRange(run.Failed);
            }

            // The nodes, one after the other: one that fails or went offline meanwhile does not stop the others. Nothing locks the screen: MatOS stays.
            foreach (var node in plan.Nodes)
            {
                ctx.Log(AutoUpdate.NodeSection(node.Name));
                var outcome = await UpdateNodeAsync(services, ctx.Log, node.Id, node.Name, restartWhenNeeded: false, ct);
                if (outcome.Updated)
                {
                    computers.Add(node.Name);
                }

                if (outcome.Failed is { } what)
                {
                    failed.Add(what);
                }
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
                        computers.Add(AutoUpdate.ThisComputer);
                    }

                    if (state.RebootRequired)
                    {
                        ctx.Log("This computer needs a restart to finish: Settings, Updates restarts it.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoggerOf(services).LogWarning(ex, "This computer could not be updated by Update all");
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
                    LoggerOf(services).LogWarning(ex, "MatOS could not be updated by Update all");
                    ctx.Log($"MatOS could not be updated: {ex.Message}");
                    failed.Add("MatOS");
                }
            }

            var status = AutoUpdate.Summary(updated, failed, restarting, AutoUpdate.ComputersUpdated(computers));
            ctx.Log(status);
            if (failed.Count > 0)
            {
                throw new InvalidOperationException(status);
            }
        };

    /// <summary>How the part of one node ended: whether updates were installed, and what failed (null: nothing).</summary>
    public sealed record NodeOutcome(bool Updated, string? Failed, bool NeedsRestart);

    /// <summary>
    /// The part of one node, of Update all and the night: a look, the install when something waits, with <paramref name="restartWhenNeeded"/> its restart
    /// when an update needs it. Never throws (a failure is said in the log and returned), so the next node follows.
    /// </summary>
    public static async Task<NodeOutcome> UpdateNodeAsync(IServiceProvider services, Action<string> log, long node, string name, bool restartWhenNeeded, CancellationToken ct)
    {
        var host = services.GetRequiredService<HostUpdateService>();
        var updated = false;
        try
        {
            var state = await host.CheckAsync(log, ct, node);
            if (state.Reach == HostReach.Offline)
            {
                log($"{name} is offline: left out.");
                return new NodeOutcome(false, null, false);
            }

            if (state.Manageable && state.Pending > 0)
            {
                state = await host.InstallAsync(log, ct, node);
                updated = true;
            }

            if (state.Manageable && state.RebootRequired)
            {
                if (!restartWhenNeeded)
                {
                    log($"{name} needs a restart to finish: Settings, Updates restarts it.");
                    return new NodeOutcome(updated, null, true);
                }

                log($"--- Restarting {name}");
                try
                {
                    await host.RestartAsync(ct, node);
                    log($"{name} restarts to finish its update.");
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoggerOf(services).LogWarning(ex, "The node {Node} could not be restarted by the automatic updates", name);
                    log($"{name} could not be restarted: {ex.Message}");
                    return new NodeOutcome(updated, $"the restart of {name}", true);
                }
            }

            return new NodeOutcome(updated, null, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LoggerOf(services).LogWarning(ex, "The node {Node} could not be updated", name);
            log($"{name} could not be updated: {ex.Message}");
            return new NodeOutcome(updated, name, false);
        }
    }
}
