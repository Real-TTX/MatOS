namespace MatOS.Core.Updates;

/// <summary>
/// A state of Settings, Updates in one word or two, with its tone (the toolkit's pill: <c>ok</c>, <c>accent</c>, <c>warn</c>, <c>error</c>, <c>busy</c>, or none).
/// <paramref name="Key"/> is stable for the browser checks (<c>uptodate</c>, <c>waiting</c>, <c>failed</c>, <c>checking</c>, <c>updating</c>, ...).
/// </summary>
public sealed record UpdateBadge(string Key, string Label, string Tone)
{
    /// <summary>A block with something to do or to read opens by itself.</summary>
    public bool Opens => Key is UpdateBadges.Waiting or UpdateBadges.Failed or UpdateBadges.Updating or UpdateBadges.Queued or UpdateBadges.Restart;
}

/// <summary>
/// The states of Settings, Updates, pure (docs/ARCHITECTURE.md "Settings, Updates"): of one app, of the block Apps, of MatOS and of this computer; the folded
/// line of a block says only this one.
/// </summary>
public static class UpdateBadges
{
    public const string UpToDate = "uptodate";
    public const string Waiting = "waiting";
    public const string Failed = "failed";
    public const string Checking = "checking";
    public const string Updating = "updating";
    public const string Queued = "queued";
    public const string Unknown = "unknown";
    public const string Off = "off";

    /// <summary>An app whose image is only on this machine: the App Builder brings its versions (<see cref="AppUpdateState.BuiltHere"/>).</summary>
    public const string Here = "here";
    public const string Unsure = "unsure";
    public const string Restart = "restart";
    public const string Unavailable = "unavailable";

    /// <summary>A node MatDock does not reach now: it is not asked, and Update all leaves it out.</summary>
    public const string Offline = "offline";

    /// <summary>
    /// One app: what runs for it first (its update, in line in a job of several, a look of it), then how its last update ended when that failed, then what the
    /// last look found, whatever the app's choice for the night (an app set to off is not looked for by itself, but *Check this app* looks, and what it found
    /// shows). Only an app set to off that was never looked at says so instead of a state.
    /// </summary>
    public static UpdateBadge ForApp(AppUpdateState? state, string effective, bool updating, bool queued, bool checking)
    {
        if (updating)
        {
            return new(Updating, "Updating", "busy");
        }

        if (queued)
        {
            return new(Queued, "In line", "busy");
        }

        if (checking)
        {
            return new(Checking, "Checking", "busy");
        }

        if (state is { UpdateOk: false })
        {
            return new(Failed, "Failed", "error");
        }

        if (state is { BuiltHere: true })
        {
            return new(Here, "Built here", string.Empty);
        }

        if (state?.CheckedAt is null)
        {
            return effective == AppUpdatePolicy.Off ? new(Off, "Not looked for", string.Empty) : new(Unknown, "Not checked yet", string.Empty);
        }

        if (state.Pending)
        {
            return new(Waiting, state.Items.Count == 1 ? "1 update" : $"{state.Items.Count} updates", "accent");
        }

        return state.Problems.Count > 0 ? new(Unsure, "Could not check", "warn") : new(UpToDate, "Up to date", "ok");
    }

    /// <summary>The block Apps folded: an update that runs, a look, the apps that wait, a failed one, else up to date (or not looked for yet).</summary>
    public static UpdateBadge ForApps(IReadOnlyCollection<UpdateBadge> apps, bool checking, bool checkedEver)
    {
        if (apps.Any(a => a.Key is Updating or Queued))
        {
            return new(Updating, "Updating", "busy");
        }

        if (checking)
        {
            return new(Checking, "Checking", "busy");
        }

        var waiting = apps.Count(a => a.Key == Waiting);
        if (waiting > 0)
        {
            return new(Waiting, waiting == 1 ? "1 waiting" : $"{waiting} waiting", "accent");
        }

        if (apps.Any(a => a.Key == Failed))
        {
            return new(Failed, "Failed", "error");
        }

        if (!checkedEver)
        {
            return new(Unknown, "Not checked yet", string.Empty);
        }

        return apps.Any(a => a.Key == Unsure) ? new(Unsure, "Could not check all", "warn") : new(UpToDate, "Up to date", "ok");
    }

    /// <summary>
    /// The apps in one line under the block's head, only what the pill does not say: <c>2 with updates, 1 failed, 1 could not be checked</c>; null when every
    /// app is up to date (the pill says that already).
    /// </summary>
    public static string? AppsLine(IReadOnlyCollection<UpdateBadge> apps)
    {
        var parts = new List<string>();
        void Add(int n, string text)
        {
            if (n > 0)
            {
                parts.Add($"{n} {text}");
            }
        }

        Add(apps.Count(a => a.Key is Updating), "updating");
        Add(apps.Count(a => a.Key is Queued), "in line");
        Add(apps.Count(a => a.Key == Waiting), "with updates");
        Add(apps.Count(a => a.Key == Failed), "failed");
        Add(apps.Count(a => a.Key == Unsure), "could not be checked");
        Add(apps.Count(a => a.Key == Unknown), "not checked yet");
        return parts.Count == 0 ? null : char.ToUpperInvariant(parts[0][0]) + string.Join(", ", parts)[1..] + ".";
    }

    /// <summary>
    /// Why MatOS cannot update this computer or a node (<see cref="HostUpdateState.Name"/>), in plain words, or null when it can: the node is offline, the
    /// engines are too old, MatDock does not answer, another MatDock looks after it, or it is not Debian or Ubuntu.
    /// </summary>
    public static string? HostReason(HostUpdateState host)
    {
        if (host.Name is not { } node)
        {
            return host.Reach == HostReach.Outdated ? "This computer's updates show once the engines are up to date: update MatDock under Apps."
                : host.Reach != HostReach.Ok ? "MatDock does not answer right now, so this computer's updates cannot be read."
                : !host.Supported ? "This computer's system is looked after by another MatDock."
                : host.CheckedAt is not null && !host.Apt ? $"{host.Os ?? "This system"} is not updated by MatOS (it updates Debian and Ubuntu)."
                : null;
        }

        return host.Reach == HostReach.Offline ? $"{node} is offline: MatOS asks it again once MatDock reaches it."
            : host.Reach == HostReach.Outdated ? $"The updates of {node} show once the engines are up to date: update MatDock under Apps."
            : host.Reach != HostReach.Ok ? $"MatDock does not answer right now, so the updates of {node} cannot be read."
            : !host.Supported ? $"MatDock cannot look at the system of {node}."
            : host.CheckedAt is not null && !host.Apt ? $"{host.Os ?? "The system"} of {node} is not updated by MatOS (it updates Debian and Ubuntu)."
            : null;
    }

    /// <summary>MatOS: updating itself, a newer version, the last update failed or was put back (until a newer look), could not check, up to date.</summary>
    public static UpdateBadge ForSelf(UpdateSettings settings, bool updating, bool queued = false)
    {
        if (updating || settings.Pending is not null)
        {
            return new(Updating, "Updating", "busy");
        }

        if (queued)
        {
            return new(Queued, "In line", "busy");
        }

        var check = settings.Check;
        if (check?.Available == true)
        {
            return new(Waiting, "New version", "accent");
        }

        if (settings.Last is { IsSuccess: false } last && (check is null || last.At > check.CheckedAt))
        {
            return new(Failed, last.Outcome == SelfUpdateResult.RolledBack ? "Put back" : "Failed", "error");
        }

        if (check is null)
        {
            return new(Unknown, "Not checked yet", string.Empty);
        }

        return check.Error is not null ? new(Unsure, "Could not check", "warn") : new(UpToDate, "Up to date", "ok");
    }

    /// <summary>
    /// This computer or a node: restarting or installing, a look that runs, offline (a node MatDock does not reach: not asked), the updates that wait (for
    /// security first), a failed install, a restart that is needed, or why MatOS cannot say (the engines, another MatDock, no apt).
    /// </summary>
    public static UpdateBadge ForHost(HostUpdateState host, DateTime nowUtc, bool installing, bool checking, bool queued = false)
    {
        if (host.Restarting(nowUtc))
        {
            return new(Updating, "Restarting", "busy");
        }

        if (installing)
        {
            return new(Updating, "Installing", "busy");
        }

        if (queued)
        {
            return new(Queued, "In line", "busy");
        }

        if (checking)
        {
            return new(Checking, "Checking", "busy");
        }

        if (host.Reach == HostReach.Offline)
        {
            return new(Offline, "Offline", "warn");
        }

        if (host.Reach != HostReach.Ok || !host.Supported)
        {
            return new(Unavailable, host.Reach == HostReach.Outdated ? "Engines too old" : host.Reach != HostReach.Ok ? "No answer"
                : host.Name is null ? "Another MatDock" : "Not supported", string.Empty);
        }

        if (host.CheckedAt is null)
        {
            return new(Unknown, "Not checked yet", string.Empty);
        }

        if (!host.Apt)
        {
            return new(Off, "Not by MatOS", string.Empty);
        }

        if (host.Error is not null)
        {
            return new(Unsure, "Could not check", "warn");
        }

        if (host.Pending > 0)
        {
            return host.Security > 0
                ? new(Waiting, $"{host.Security} for security", "warn")
                : new(Waiting, host.Pending == 1 ? "1 update" : $"{host.Pending} updates", "accent");
        }

        if (host is { RunUnit: not null, RunFinished: true } && host.RunExitCode is not 0)
        {
            return new(Failed, "Failed", "error");
        }

        return host.RebootRequired ? new(Restart, "Restart needed", "warn") : new(UpToDate, "Up to date", "ok");
    }
}
