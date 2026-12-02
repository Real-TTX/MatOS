using MatOS.Core.Entities;

namespace MatOS.Core.Backups;

/// <summary>The state of a backup task in one word, as the task list shows it (docs/ARCHITECTURE.md "Backup tasks").</summary>
public enum TaskState
{
    /// <summary>It never ran, and no backup of it is known.</summary>
    NeverRun,

    Succeeded,

    /// <summary>Its last run failed, or a part of it (one app of several).</summary>
    Failed,

    Running,
}

/// <summary>
/// One run of a task: the backups it made, close together in time (MatDock keeps one backup per app and per volume, not the run). <see cref="Key"/> is the id of
/// its first backup, so a run can be named in an address.
/// </summary>
public sealed record BackupRunGroup(string Key, DateTime StartedUtc, DateTime EndedUtc, IReadOnlyList<BackupItem> Items)
{
    public bool Running => Items.Any(i => i.Status == BackupStatus.Running);

    public int FailedCount => Items.Count(i => i.Status == BackupStatus.Failed);

    public bool Ok => !Running && FailedCount == 0;

    /// <summary>What the run wrote: the size of the backups that succeeded.</summary>
    public long Bytes => Items.Where(i => i.Status == BackupStatus.Succeeded).Sum(i => i.SizeBytes);

    /// <summary>The backups of the run that can be restored.</summary>
    public IEnumerable<BackupItem> Restorable => Items.Where(i => i.Status == BackupStatus.Succeeded);
}

/// <summary>How far a run is: <see cref="Done"/> of <see cref="Total"/> apps and volumes (<see cref="Total"/> 0: not known), and what is copied now.</summary>
public sealed record TaskProgress(int Done, int Total, string? Now)
{
    /// <summary>The share done in percent, or null when it cannot be said.</summary>
    public int? Percent => Total > 0 && Done < Total ? (int)Math.Round(100.0 * Done / Total) : null;
}

/// <summary>What of an app or a volume a task holds: its key (<c>app:&lt;slug&gt;</c>, <c>volume:&lt;name&gt;</c>), its name, its versions, the newest one.</summary>
public sealed record TaskSubject(string Key, string Name, bool IsVolume, string CatalogId, int Versions, BackupItem? Latest, long Bytes);

/// <summary>The strip on top of the backups: what is protected, the last backup that worked, what needs attention, the space used.</summary>
public sealed record BackupOverview(int ProtectedApps, int TotalApps, DateTime? LastSuccessUtc, IReadOnlyList<string> Attention, long SpaceUsed, int Versions, int Targets);

/// <summary>
/// The backups seen as tasks, like Synology's Hyper Backup (docs/ARCHITECTURE.md "Backup tasks"): a task is a plan (<see cref="BackupPlan"/>) with the backups it
/// made, grouped into its runs; the backups that no plan made (by hand, before an update) are the task <see cref="OtherId"/>. Pure: the pages give it the lists.
/// </summary>
public static class BackupTasks
{
    /// <summary>The id of the task of the backups that no plan made.</summary>
    public const string OtherId = "other";

    /// <summary>How long it may be from one backup of a run to the next before a new run starts, when a plan's rhythm does not say.</summary>
    public static readonly TimeSpan DefaultGap = TimeSpan.FromMinutes(45);

    /// <summary>The gap between two runs of a plan: a run every day or less often has hours; an expression of its own (maybe hourly) a short one.</summary>
    public static TimeSpan GapFor(PlanWhen when) => when.Repeat switch
    {
        PlanRepeat.Daily or PlanRepeat.Weekly or PlanRepeat.Monthly => TimeSpan.FromHours(3),
        PlanRepeat.Cron => TimeSpan.FromMinutes(20),
        _ => DefaultGap,
    };

    /// <summary>The key of an app or a volume: <c>app:&lt;slug&gt;</c> or <c>volume:&lt;name&gt;</c>.</summary>
    public static string SubjectKey(BackupItem item) => item.IsVolume ? "volume:" + item.Volume : "app:" + item.AppSlug;

    /// <summary>
    /// Whether a backup was made by a plan: the backup names its plan (MatDock's <c>scheduleName</c>; MatOS's own runner writes it into the note,
    /// <see cref="LocalBackupProvider.PlanOfNote"/>) and comes from the plan's engine. A backup of a plan that was deleted belongs to none.
    /// </summary>
    public static bool Belongs(BackupPlan plan, BackupItem item)
        => item.PlanName is { } name && string.Equals(name, plan.Name, StringComparison.Ordinal) && item.Engine == plan.Engine;

    /// <summary>The backups of a plan, newest first.</summary>
    public static List<BackupItem> Of(BackupPlan plan, IEnumerable<BackupItem> all)
        => all.Where(i => Belongs(plan, i)).OrderByDescending(i => i.CreatedUtc).ToList();

    /// <summary>The backups no plan made (by hand, before an update, of a plan that is gone), newest first.</summary>
    public static List<BackupItem> Unplanned(IEnumerable<BackupItem> all, IReadOnlyCollection<BackupPlan> plans)
        => all.Where(i => !plans.Any(p => Belongs(p, i))).OrderByDescending(i => i.CreatedUtc).ToList();

    /// <summary>
    /// The runs of a task, newest first: backups that follow each other within <paramref name="gap"/> are one run, until an app or a volume comes a second
    /// time (a run backs each up once: Back up now soon after the night, or an expression that runs often, is a run of its own).
    /// </summary>
    public static List<BackupRunGroup> Runs(IEnumerable<BackupItem> items, TimeSpan gap)
    {
        var runs = new List<BackupRunGroup>();
        var current = new List<BackupItem>();
        var subjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.OrderBy(i => i.CreatedUtc).ThenBy(i => i.Id, StringComparer.Ordinal))
        {
            if (current.Count > 0 && (item.CreatedUtc - current[^1].CreatedUtc > gap || subjects.Contains(SubjectKey(item))))
            {
                runs.Add(Group(current));
                current = [];
                subjects.Clear();
            }

            current.Add(item);
            subjects.Add(SubjectKey(item));
        }

        if (current.Count > 0)
        {
            runs.Add(Group(current));
        }

        runs.Reverse();
        return runs;
    }

    /// <summary>The backups that are one run alone each (the task <see cref="OtherId"/>: every backup by hand is its own run), newest first.</summary>
    public static List<BackupRunGroup> Singles(IEnumerable<BackupItem> items)
        => items.OrderByDescending(i => i.CreatedUtc).Select(i => Group([i])).ToList();

    private static BackupRunGroup Group(List<BackupItem> items)
        => new(items[0].Id, items[0].CreatedUtc, items[^1].CreatedUtc, items.OrderBy(i => i.Subject, StringComparer.OrdinalIgnoreCase).ToList());

    /// <summary>
    /// The state of a plan: running (the engine says so, or a backup of it is being made), else how its last run ended (the engine's word, else its newest run),
    /// else never run.
    /// </summary>
    public static TaskState StateOf(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
    {
        if (plan.Running || runs.FirstOrDefault()?.Running == true)
        {
            return TaskState.Running;
        }

        if (plan.LastRun?.Ok is { } ok)
        {
            return ok ? TaskState.Succeeded : TaskState.Failed;
        }

        return runs.FirstOrDefault() is { } newest ? newest.Ok ? TaskState.Succeeded : TaskState.Failed : plan.LastRun is null ? TaskState.NeverRun : TaskState.Succeeded;
    }

    /// <summary>The state of the task <see cref="OtherId"/>: how its newest backup ended.</summary>
    public static TaskState StateOfOther(IReadOnlyList<BackupItem> items) => items.FirstOrDefault()?.Status switch
    {
        null => TaskState.NeverRun,
        BackupStatus.Running => TaskState.Running,
        BackupStatus.Failed => TaskState.Failed,
        _ => TaskState.Succeeded,
    };

    /// <summary>When a task last ran: the engine's word, else its newest backup.</summary>
    public static DateTime? LastRunAt(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
        => plan.LastRun?.AtUtc is { } at && (runs.FirstOrDefault() is not { } newest || at >= newest.StartedUtc) ? at : runs.FirstOrDefault()?.StartedUtc;

    /// <summary>How much the newest run wrote: the engine's word, else the run's backups.</summary>
    public static long? LastRunBytes(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
        => plan.LastRun?.Bytes ?? runs.FirstOrDefault(r => !r.Running)?.Bytes;

    /// <summary>How many apps and volumes one run of a plan backs up (<paramref name="installedApps"/>: the apps there are now, for a plan of all apps).</summary>
    public static int Expected(BackupPlan plan, int installedApps)
        => (plan.What.AllApps ? installedApps : plan.What.Apps.Count) + plan.What.Volumes.Count;

    /// <summary>
    /// How far a running plan is. The engine does not say: the backups of the newest run that are done count, out of what the plan backs up, and the one being
    /// made names what is copied now. The engine marks the last run when it ends, so a run that started after that mark is this one; a run before it is done
    /// (0 so far). Null when the plan does not run.
    /// </summary>
    public static TaskProgress? ProgressOf(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs, int installedApps, DateTime nowUtc)
    {
        var newest = runs.FirstOrDefault();
        if (!plan.Running && newest?.Running != true)
        {
            return null;
        }

        var total = Expected(plan, installedApps);
        var current = newest is null ? null
            : plan.LastRun is { } last ? (newest.StartedUtc > last.AtUtc ? newest : null)
            : newest.Running || nowUtc - newest.EndedUtc < GapFor(plan.When) ? newest : null;
        var done = current?.Items.Count(i => i.Status != BackupStatus.Running) ?? 0;
        var now = current?.Items.FirstOrDefault(i => i.Status == BackupStatus.Running)?.Subject;
        return new TaskProgress(Math.Min(done, total), total, now);
    }

    /// <summary>The apps and volumes in a task's backups, for the version browser: the newest first within apps, then volumes, by name.</summary>
    public static List<TaskSubject> Subjects(IEnumerable<BackupItem> items)
        => items.GroupBy(SubjectKey)
            .Select(g =>
            {
                var list = g.OrderByDescending(i => i.CreatedUtc).ToList();
                var first = list[0];
                return new TaskSubject(g.Key, first.Subject, first.IsVolume, first.CatalogId, list.Count(i => i.Status == BackupStatus.Succeeded),
                    list.FirstOrDefault(i => i.Status == BackupStatus.Succeeded), list.Where(i => i.Status == BackupStatus.Succeeded).Sum(i => i.SizeBytes));
            })
            .OrderBy(s => s.IsVolume)
            .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>The apps a plan protects: every installed app for a plan of all apps, else its own (those still installed).</summary>
    public static IEnumerable<string> AppsOf(BackupPlan plan, IReadOnlyCollection<string> installed)
        => plan.What.AllApps ? installed : plan.What.Apps.Where(installed.Contains);

    /// <summary>
    /// The strip on top: the apps that a plan backs up on its own (on, not by hand only), the newest backup that worked, the tasks whose last run failed (and the
    /// apps whose newest backup by hand failed), the space the backups that worked take, how many there are, and on how many targets.
    /// </summary>
    public static BackupOverview Overview(IReadOnlyList<BackupPlan> plans, IReadOnlyList<BackupItem> all, IReadOnlyCollection<string> installed, Func<BackupPlan, TaskState> stateOf)
    {
        var protectedApps = plans.Where(p => p.Enabled && p.When.Repeat != PlanRepeat.Manual)
            .SelectMany(p => AppsOf(p, installed))
            .Distinct(StringComparer.Ordinal)
            .Count();
        var succeeded = all.Where(i => i.Status == BackupStatus.Succeeded).ToList();
        var attention = plans.Where(p => stateOf(p) == TaskState.Failed).Select(p => p.Name).ToList();
        attention.AddRange(Unplanned(all, plans)
            .GroupBy(SubjectKey)
            .Where(g => g.First().Status == BackupStatus.Failed)
            .Select(g => g.First().Subject));
        var targets = succeeded.Select(i => i.TargetName ?? string.Empty).Distinct(StringComparer.Ordinal).Count();
        return new BackupOverview(protectedApps, installed.Count, succeeded.Select(i => (DateTime?)i.CreatedUtc).Max(), attention, succeeded.Sum(i => i.SizeBytes),
            succeeded.Count, targets);
    }

    /// <summary>
    /// The bars of the chart of a task: its newest <paramref name="count"/> runs, oldest first, each as high as the share of the largest it wrote (a run that wrote
    /// nothing a stub), and its tone: <c>ok</c>, <c>warn</c> (some failed, some written), <c>error</c>, <c>busy</c>.
    /// </summary>
    public static List<(BackupRunGroup Run, int Percent, string Tone)> Chart(IReadOnlyList<BackupRunGroup> runs, int count)
    {
        var shown = runs.Take(count).Reverse().ToList();
        var max = Math.Max(1, shown.Select(r => r.Bytes).DefaultIfEmpty(0).Max());
        return shown.Select(r => (
            r,
            r.Bytes <= 0 ? 4 : Math.Max(6, (int)Math.Round(100.0 * r.Bytes / max)),
            r.Running ? "busy" : r.FailedCount == 0 ? "ok" : r.Bytes > 0 ? "warn" : "error")).ToList();
    }

    /// <summary>The state in a word for a pill: Succeeded, Failed, Running, Never run (Paused only says so when nothing else does).</summary>
    public static string Word(TaskState state) => state switch
    {
        TaskState.Succeeded => "Succeeded",
        TaskState.Failed => "Failed",
        TaskState.Running => "Running",
        _ => "Never run",
    };

    /// <summary>The tone of a state, as the toolkit names its tones (<c>ok</c>, <c>error</c>, <c>info</c>, <c>plain</c>).</summary>
    public static string Tone(TaskState state) => state switch
    {
        TaskState.Succeeded => "ok",
        TaskState.Failed => "error",
        TaskState.Running => "info",
        _ => "plain",
    };
}
