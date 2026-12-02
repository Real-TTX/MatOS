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

    /// <summary>Some of it failed, some of it was written.</summary>
    public bool Partly => !Running && FailedCount > 0 && Bytes > 0;

    /// <summary>What the run wrote: the size of the backups that succeeded.</summary>
    public long Bytes => Items.Where(i => i.Status == BackupStatus.Succeeded).Sum(i => i.SizeBytes);

    /// <summary>The backups of the run that can be restored.</summary>
    public IEnumerable<BackupItem> Restorable => Items.Where(i => i.Status == BackupStatus.Succeeded);

    /// <summary>How it went in a word, the same on every tab: Running, Succeeded, Partly failed, Failed.</summary>
    public string Word => Running ? "Running" : Ok ? "Succeeded" : Partly ? "Partly failed" : "Failed";

    /// <summary>Its tone, as the toolkit names them: <c>busy</c>, <c>ok</c>, <c>warn</c>, <c>error</c>.</summary>
    public string Tone => Running ? "busy" : Ok ? "ok" : Partly ? "warn" : "error";
}

/// <summary>How far a run is: <see cref="Done"/> of <see cref="Total"/> apps and volumes (<see cref="Total"/> 0: not known), and what is copied now.</summary>
public sealed record TaskProgress(int Done, int Total, string? Now)
{
    /// <summary>The share done in percent, or null when it cannot be said (nothing known, or all done while the engine finishes: an indeterminate meter).</summary>
    public int? Percent => Total > 0 && Done < Total ? (int)Math.Round(100.0 * Done / Total) : null;
}

/// <summary>What of an app or a volume a task holds: its key (<c>app:&lt;slug&gt;</c>, <c>volume:&lt;name&gt;</c>), its name, its versions, the newest one.</summary>
public sealed record TaskSubject(string Key, string Name, bool IsVolume, string CatalogId, int Versions, BackupItem? Latest, long Bytes);

/// <summary>The strip on top of the backups: what is protected, the last backup that worked, what needs attention, the space used.</summary>
public sealed record BackupOverview(int ProtectedApps, int TotalApps, DateTime? LastSuccessUtc, IReadOnlyList<string> Attention, long SpaceUsed, int Versions, int Targets);

/// <summary>An installed app as the tasks need it: its slug and the engine that runs it (a plan only backs up the apps of its own engine).</summary>
public sealed record InstalledRef(string Slug, string Engine);

/// <summary>
/// The backups seen as tasks, like Synology's Hyper Backup (docs/ARCHITECTURE.md "Backup tasks"): a task is a plan (<see cref="BackupPlan"/>) with the backups it
/// made, grouped into its runs; the backups that no plan made (by hand, before an update) are the task <see cref="OtherId"/>. Pure: the pages give it the lists.
/// </summary>
public static class BackupTasks
{
    /// <summary>The id of the task of the backups that no plan made.</summary>
    public const string OtherId = "other";

    /// <summary>
    /// How long it may be from one backup of a run to the next: a backup starts when the one before ends, and one large app can take hours. Runs are told apart
    /// by an app or a volume that comes a second time (<see cref="Runs"/>), so the gap only ends a run that stopped.
    /// </summary>
    public static readonly TimeSpan DefaultGap = TimeSpan.FromHours(6);

    /// <summary>The gap of a plan's runs (the same for every rhythm: see <see cref="DefaultGap"/>).</summary>
    public static TimeSpan GapFor(PlanWhen when) => DefaultGap;

    /// <summary>The key of an app or a volume: <c>app:&lt;slug&gt;</c> or <c>volume:&lt;name&gt;</c>.</summary>
    public static string SubjectKey(BackupItem item) => item.IsVolume ? "volume:" + item.Volume : "app:" + item.AppSlug;

    /// <summary>
    /// Whether a backup was made by a plan: the backup names its plan (MatDock's <c>scheduleName</c>; MatOS's own runner writes it into the note,
    /// <see cref="LocalBackupProvider.PlanOfNote"/>) and comes from the plan's engine. A backup of a plan that was deleted belongs to none. A plan keeps its name
    /// (the wizard does not rename one), so its history stays with it.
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
    /// time (a run backs each up once: Back up now soon after the night, or an expression that runs often, is a run of its own). Backups of the same moment are
    /// ordered by their id as a number where it is one.
    /// </summary>
    public static List<BackupRunGroup> Runs(IEnumerable<BackupItem> items, TimeSpan gap)
    {
        var runs = new List<BackupRunGroup>();
        var current = new List<BackupItem>();
        var subjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in items.OrderBy(i => i.CreatedUtc).ThenBy(i => IdNumber(i.Id)).ThenBy(i => i.Id, StringComparer.Ordinal))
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

    /// <summary>The number after the engine in an id (<c>matdock:12</c>, <c>matdock:v12</c>), so 9 comes before 10; long.MaxValue when there is none.</summary>
    private static long IdNumber(string id)
    {
        var raw = id[(id.IndexOf(':') + 1)..].TrimStart('v');
        return long.TryParse(raw, out var n) ? n : long.MaxValue;
    }

    /// <summary>The backups that are one run alone each (the task <see cref="OtherId"/>: every backup by hand is its own run), newest first.</summary>
    public static List<BackupRunGroup> Singles(IEnumerable<BackupItem> items)
        => items.OrderByDescending(i => i.CreatedUtc).Select(i => Group([i])).ToList();

    private static BackupRunGroup Group(List<BackupItem> items)
        => new(items[0].Id, items[0].CreatedUtc, items[^1].CreatedUtc, items.OrderBy(i => i.Subject, StringComparer.OrdinalIgnoreCase).ToList());

    /// <summary>
    /// The newest run that ended, when it is newer than the engine's mark of its last run (the engine marks a run when it ends; a run that started after
    /// the mark is one the engine has not told of yet). Null when the mark is the newest word.
    /// </summary>
    private static BackupRunGroup? NewerThanMark(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
        => runs.FirstOrDefault(r => !r.Running) is { } newest && (plan.LastRun is null || newest.StartedUtc > plan.LastRun.AtUtc) ? newest : null;

    /// <summary>
    /// The state of a plan: running (the engine says so, or a backup of it is being made); else how the newest run ended when it is newer than the engine's
    /// mark; else the engine's word, but a run of it where some app failed is Failed even when the engine's last word was good (MatOS's own runner keeps the word
    /// of the app that ended last); else never run.
    /// </summary>
    public static TaskState StateOf(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
    {
        if (plan.Running || runs.FirstOrDefault()?.Running == true)
        {
            return TaskState.Running;
        }

        if (NewerThanMark(plan, runs) is { } newer)
        {
            return newer.Ok ? TaskState.Succeeded : TaskState.Failed;
        }

        var newest = runs.FirstOrDefault(r => !r.Running);
        if (plan.LastRun?.Ok == false || newest?.FailedCount > 0)
        {
            return TaskState.Failed;
        }

        return plan.LastRun is not null || newest is not null ? TaskState.Succeeded : TaskState.NeverRun;
    }

    /// <summary>The state of the task <see cref="OtherId"/>: how its newest backup ended.</summary>
    public static TaskState StateOfOther(IReadOnlyList<BackupItem> items) => items.FirstOrDefault()?.Status switch
    {
        null => TaskState.NeverRun,
        BackupStatus.Running => TaskState.Running,
        BackupStatus.Failed => TaskState.Failed,
        _ => TaskState.Succeeded,
    };

    /// <summary>When a task last ran: the newest run when it is newer than the engine's mark, else the mark, else the newest run.</summary>
    public static DateTime? LastRunAt(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
        => NewerThanMark(plan, runs)?.StartedUtc ?? plan.LastRun?.AtUtc ?? runs.FirstOrDefault()?.StartedUtc;

    /// <summary>How much the last run wrote, from the same run as <see cref="LastRunAt"/>.</summary>
    public static long? LastRunBytes(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs)
        => NewerThanMark(plan, runs)?.Bytes ?? plan.LastRun?.Bytes ?? runs.FirstOrDefault(r => !r.Running)?.Bytes;

    /// <summary>
    /// The apps a plan backs up, of those installed now: a plan only backs up the apps of its own engine (MatDock its stacks, MatOS's own runner the apps it
    /// runs itself, MatDock among them), so a plan of all apps holds the installed apps of its engine, a plan of chosen apps those of them still installed there.
    /// </summary>
    public static IEnumerable<string> AppsOf(BackupPlan plan, IReadOnlyCollection<InstalledRef> installed)
        => installed.Where(a => a.Engine == plan.Engine && (plan.What.AllApps || plan.What.Apps.Contains(a.Slug, StringComparer.Ordinal))).Select(a => a.Slug);

    /// <summary>How many apps and volumes one run of a plan backs up now.</summary>
    public static int Expected(BackupPlan plan, IReadOnlyCollection<InstalledRef> installed)
        => AppsOf(plan, installed).Count() + plan.What.Volumes.Count;

    /// <summary>
    /// How far a running plan is. The engine does not say: the backups of the newest run that are done count, out of what the plan backs up, and the one being
    /// made names what is copied now. The newest run is this one when a backup of it is being made, or when it started after the engine's mark of the last run
    /// (the engine marks a run when it ends, so a run before the mark is done and the new one has made nothing yet). Null when the plan does not run.
    /// </summary>
    public static TaskProgress? ProgressOf(BackupPlan plan, IReadOnlyList<BackupRunGroup> runs, IReadOnlyCollection<InstalledRef> installed, DateTime nowUtc)
    {
        var newest = runs.FirstOrDefault();
        if (!plan.Running && newest?.Running != true)
        {
            return null;
        }

        var total = Expected(plan, installed);
        var current = newest is null ? null
            : newest.Running ? newest
            : plan.LastRun is { } last ? (newest.StartedUtc > last.AtUtc ? newest : null)
            : nowUtc - newest.EndedUtc < GapFor(plan.When) ? newest : null;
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

    /// <summary>
    /// The strip on top: the installed apps that a plan of their engine backs up by itself (on, not by hand only), the newest backup that worked, the tasks whose
    /// last run failed and the apps and volumes whose newest backup of all failed outside a plan (a newer one by a task clears it; an app that is gone does not
    /// count), the space the backups that worked take, how many there are, and on how many targets.
    /// </summary>
    public static BackupOverview Overview(IReadOnlyList<BackupPlan> plans, IReadOnlyList<BackupItem> all, IReadOnlyCollection<InstalledRef> installed,
        Func<BackupPlan, TaskState> stateOf)
    {
        var protectedApps = plans.Where(p => p.Enabled && p.When.Repeat != PlanRepeat.Manual)
            .SelectMany(p => AppsOf(p, installed))
            .Distinct(StringComparer.Ordinal)
            .Count();
        var succeeded = all.Where(i => i.Status == BackupStatus.Succeeded).ToList();
        var attention = plans.Where(p => stateOf(p) == TaskState.Failed).Select(p => p.Name).ToList();
        attention.AddRange(all
            .GroupBy(SubjectKey)
            .Select(g => g.OrderByDescending(i => i.CreatedUtc).First())
            .Where(newest => newest.Status == BackupStatus.Failed && !plans.Any(p => Belongs(p, newest))
                             && (newest.IsVolume || installed.Any(a => a.Slug == newest.AppSlug)))
            .Select(newest => newest.Subject));
        var targets = succeeded.Select(i => i.TargetName ?? string.Empty).Distinct(StringComparer.Ordinal).Count();
        return new BackupOverview(protectedApps, installed.Count, succeeded.Select(i => (DateTime?)i.CreatedUtc).Max(), attention, succeeded.Sum(i => i.SizeBytes),
            succeeded.Count, targets);
    }

    /// <summary>
    /// The bars of the chart of a task: its newest <paramref name="count"/> runs, oldest first, each as high as the share of the largest it wrote (a run that wrote
    /// nothing a stub of 4, any other at least 6), and its tone (<see cref="BackupRunGroup.Tone"/>).
    /// </summary>
    public static List<(BackupRunGroup Run, int Percent, string Tone)> Chart(IReadOnlyList<BackupRunGroup> runs, int count)
    {
        var shown = runs.Take(count).Reverse().ToList();
        var max = Math.Max(1, shown.Select(r => r.Bytes).DefaultIfEmpty(0).Max());
        return shown.Select(r => (r, r.Bytes <= 0 ? 4 : Math.Max(6, (int)Math.Round(100.0 * r.Bytes / max)), r.Tone)).ToList();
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
