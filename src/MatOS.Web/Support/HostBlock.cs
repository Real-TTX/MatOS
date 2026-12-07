using MatOS.Core.Entities;
using MatOS.Core.Updates;

namespace MatOS.Web.Support;

/// <summary>
/// The operating system of one computer as a block of Settings, Updates and of the page of a node (<c>Shared/_HostBlock</c>; docs/ARCHITECTURE.md "Settings,
/// Updates"): this computer or a node, what its last look found, what runs for it and what can be done (Install updates, Check now for a node, Restart…).
/// </summary>
public sealed class HostBlock
{
    public required HostTarget Target { get; init; }

    public required HostUpdateState State { get; init; }

    /// <summary>A check or an install of this computer that waits or runs (its log is the job's), or null.</summary>
    public Job? Job { get; init; }

    /// <summary>A job of several updates that waits or runs (*Update all*, the night) will update it: it is not offered on its own meanwhile.</summary>
    public bool InLine { get; init; }

    /// <summary>Updates are installed on it: by a job of this MatOS, one whose end nobody saw yet, or Update all in its part.</summary>
    public bool Installing { get; init; }

    /// <summary>It restarts (asked for, not back yet).</summary>
    public bool Restarting { get; init; }

    /// <summary>The last install that ended, for its log.</summary>
    public Job? LastInstall { get; init; }

    /// <summary>The apps of MatOS on the node (named by the question before its restart).</summary>
    public IReadOnlyList<string> Apps { get; init; } = [];

    public UpdateBadge Badge { get; init; } = new(UpdateBadges.Unknown, string.Empty, string.Empty);

    /// <summary>The restart only pretends (Development: MatDock is never asked).</summary>
    public bool Simulated { get; init; }

    /// <summary>The interval of the live parts (<c>data-live</c>) while anything runs on the page, else null.</summary>
    public string? Live { get; set; }

    /// <summary>Open whatever its state (the page of a node, which shows only this block).</summary>
    public bool AlwaysOpen { get; set; }

    public bool IsLocal => Target.IsLocal;

    public long? Node => Target.Node;

    public bool Checking => Job is not null && Job.Title == HostUpdateService.CheckTitleOf(Target);

    public bool Busy => Job is not null || Installing || Restarting || InLine;

    /// <summary>MatOS can restart it (MatDock answers about it): *Restart…* is offered in its block, always.</summary>
    public bool RestartOffered => HostRestartRules.Offered(State);

    /// <summary>Why MatOS cannot update it, in plain words, or null (<see cref="UpdateBadges.HostReason"/>).</summary>
    public string? Reason => UpdateBadges.HostReason(State);

    /// <summary>The id of its block: <c>upd-host</c> for this computer (the browser checks hold on to it), <c>upd-node-&lt;id&gt;</c> for a node.</summary>
    public string ElementId => IsLocal ? "upd-host" : $"upd-node-{Node}";

    /// <summary>The question before *Restart…* (<see cref="HostRestartRules.ConfirmFor"/>).</summary>
    public string Confirm => HostRestartRules.ConfirmFor(Target, Apps);

    /// <summary>What the headline and its notes read of a node.</summary>
    public UpdateNodeBlock Summary => new(Target.Name, Badge, Reason);

    /// <summary>The block of <paramref name="target"/> from its state and the update jobs that wait or run.</summary>
    /// <param name="active">The update jobs that wait or run.</param>
    /// <param name="installingInBatch">A job of several updates is in its part now.</param>
    public static HostBlock Build(HostTarget target, HostUpdateState state, IReadOnlyList<Job> active, bool inLine, bool installingInBatch, Job? lastInstall,
        IReadOnlyList<string> apps, bool simulated, DateTime nowUtc)
    {
        var install = HostUpdateService.InstallTitleOf(target);
        var check = HostUpdateService.CheckTitleOf(target);
        var job = active.FirstOrDefault(j => j.Title == install || j.Title == check);
        var installing = job?.Title == install || state.Installing(nowUtc) || installingInBatch;
        return new HostBlock
        {
            Target = target,
            State = state,
            Job = job,
            InLine = inLine,
            Installing = installing,
            Restarting = state.Restarting(nowUtc),
            LastInstall = job is null ? lastInstall : null,
            Apps = apps,
            Simulated = simulated,
            Badge = UpdateBadges.ForHost(state, nowUtc, installing, job?.Title == check, inLine),
        };
    }
}
