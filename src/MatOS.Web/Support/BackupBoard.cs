using System.Globalization;
using MatOS.Core.Backups;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>
/// A backup task as the pages show it (docs/ARCHITECTURE.md "Backup tasks"): a plan, or the backups no plan made (<see cref="BackupTasks.OtherId"/>), with its
/// backups, runs, state and the words of its settings.
/// </summary>
public sealed class BackupTaskView
{
    public required string Id { get; init; }

    public required string Name { get; init; }

    /// <summary>The plan; null for the task of the backups by hand.</summary>
    public BackupPlan? Plan { get; init; }

    public bool IsOther => Plan is null;

    public required TaskState State { get; init; }

    public required IReadOnlyList<BackupItem> Items { get; init; }

    public required IReadOnlyList<BackupRunGroup> Runs { get; init; }

    public TaskProgress? Progress { get; init; }

    public DateTime? LastRunUtc { get; init; }

    public long? LastRunBytes { get; init; }

    /// <summary>What the backups of the task take that worked.</summary>
    public long Bytes => Items.Where(i => i.Status == BackupStatus.Succeeded).Sum(i => i.SizeBytes);

    public int Versions => Items.Count(i => i.Status == BackupStatus.Succeeded);

    public required string What { get; init; }

    public required string Where { get; init; }

    public required string When { get; init; }

    public string? Keep { get; init; }

    /// <summary>The next run in words: a date, "By hand", "Paused".</summary>
    public required string Next { get; init; }

    /// <summary>What the engine said of a run that failed.</summary>
    public string? Message { get; init; }

    public bool Paused => Plan is { Enabled: false } && Plan.When.Repeat != PlanRepeat.Manual;

    public string Word => BackupTasks.Word(State);

    /// <summary>The class of its pill.</summary>
    public string Pill => State switch
    {
        TaskState.Succeeded => "mat-pill--ok",
        TaskState.Failed => "mat-pill--error",
        TaskState.Running => "mat-pill--busy",
        _ => "mat-pill--plain",
    };

    /// <summary>The icon of its state (a shape for each, not only a colour: COLOR-04).</summary>
    public string Icon => State switch
    {
        TaskState.Succeeded => "check-circle",
        TaskState.Failed => "x-circle",
        TaskState.Running => "refresh",
        _ => "clock",
    };

    public string Tone => State == TaskState.Running ? "busy" : BackupTasks.Tone(State);

    public string Href => "/Backups/Task?id=" + Uri.EscapeDataString(Id);
}

/// <summary>Everything the pages of the backups show, read once per request (the engines one at a time: their clients share the request's context).</summary>
public sealed class BackupBoard
{
    public List<BackupPlan> Plans { get; private init; } = [];

    public List<BackupItem> Items { get; private init; } = [];

    public List<InstalledApp> Apps { get; private init; } = [];

    public List<BackupTarget> Targets { get; private init; } = [];

    /// <summary>The tasks: the plans by name, then the backups by hand when there are any.</summary>
    public List<BackupTaskView> Tasks { get; private init; } = [];

    public BackupOverview Overview { get; private init; } = null!;

    /// <summary>MatDock runs apps but does not answer: its plans and backups cannot be listed right now.</summary>
    public bool MatDockSilent { get; private init; }

    /// <summary>MatDock answers but is older than the backup plans.</summary>
    public bool EngineOld { get; private init; }

    public string AppNameOf(string slug) => Apps.FirstOrDefault(a => a.Slug == slug)?.Name ?? slug;

    /// <summary>The tasks that back up one app (a plan of its engine that holds it: BackupTasks.AppsOf), with the same states as /Backups.</summary>
    public List<BackupTaskView> TasksOf(InstalledApp app)
        => Tasks.Where(t => t.Plan is { } plan && BackupTasks.AppsOf(plan, [new InstalledRef(app.Slug, app.Engine)]).Any()).ToList();

    /// <summary>Whether a task backs the app up by itself (on, not by hand only): the rule of the strip on top.</summary>
    public static bool Protects(BackupTaskView task) => task.Plan is { Enabled: true } plan && plan.When.Repeat != PlanRepeat.Manual;

    public BackupTaskView? Find(string id) => Tasks.FirstOrDefault(t => t.Id == id);

    public static async Task<BackupBoard> LoadAsync(IServiceProvider services, CancellationToken ct)
    {
        var db = services.GetRequiredService<MatOSDbContext>();
        var hub = services.GetRequiredService<BackupHub>();
        var apps = await db.InstalledApps.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct);
        var matdockApps = apps.Any(a => a.Engine == "matdock");
        var matdockUp = await hub.ForEngine("matdock").IsAvailableAsync(ct);
        var engineOld = matdockUp && !await services.GetRequiredService<MatDockClient>().HasPlansAsync(ct);
        var plans = await hub.ListPlansAsync(ct);
        var items = await hub.ListAsync(ct);
        var targets = await services.GetRequiredService<BackupTargetService>().ListAsync(ct);
        var installed = apps.Where(a => a.Lifecycle == AppLifecycle.Installed).Select(a => new InstalledRef(a.Slug, a.Engine)).ToList();

        string Name(string slug) => apps.FirstOrDefault(a => a.Slug == slug)?.Name ?? slug;
        string WhereOf(long? id) => id is { } t ? targets.FirstOrDefault(x => x.Id == t)?.Name ?? "a target that was removed" : "This machine";

        var tasks = new List<BackupTaskView>();
        var states = new Dictionary<string, TaskState>();
        foreach (var plan in plans)
        {
            var mine = BackupTasks.Of(plan, items);
            // the mark of the last run is a border between runs, but not while it runs: a copy on a node may have moved it
            var runs = BackupTasks.Runs(mine, BackupTasks.GapFor(plan.When), plan.Running ? null : plan.LastRun?.AtUtc);
            var state = BackupTasks.StateOf(plan, runs);
            states[plan.Id] = state;
            tasks.Add(new BackupTaskView
            {
                Id = plan.Id,
                Name = plan.Name,
                Plan = plan,
                State = state,
                Items = mine,
                Runs = runs,
                Progress = BackupTasks.ProgressOf(plan, runs, installed, DateTime.UtcNow),
                LastRunUtc = BackupTasks.LastRunAt(plan, runs),
                LastRunBytes = BackupTasks.LastRunBytes(plan, runs),
                What = plan.What.Describe(Name),
                Where = WhereOf(plan.TargetId),
                When = plan.When.Describe(),
                Keep = plan.Keep.Describe(),
                Next = NextOf(plan),
                Message = BackupTasks.FailureOf(plan, runs),
            });
        }

        var other = BackupTasks.Unplanned(items, plans);
        if (other.Count > 0)
        {
            var state = BackupTasks.StateOfOther(other);
            tasks.Add(new BackupTaskView
            {
                Id = BackupTasks.OtherId,
                Name = "Backups by hand",
                State = state,
                Items = other,
                Runs = BackupTasks.Singles(other),
                LastRunUtc = other[0].CreatedUtc,
                LastRunBytes = other[0].Status == BackupStatus.Succeeded ? other[0].SizeBytes : null,
                What = Describe(BackupTasks.Subjects(other)),
                Where = string.Join(", ", other.Select(i => i.TargetName ?? "This machine").Distinct().Take(3)),
                When = "By hand and before updates",
                Next = "By hand",
                Message = state == TaskState.Failed ? other[0].Error : null,
            });
        }

        return new BackupBoard
        {
            Plans = plans,
            Items = items,
            Apps = apps,
            Targets = targets,
            Tasks = tasks,
            Overview = BackupTasks.Overview(plans, items, installed, p => states.GetValueOrDefault(p.Id), await VolumesAsync(services, items, ct)),
            MatDockSilent = matdockApps && !matdockUp,
            EngineOld = engineOld,
        };
    }

    /// <summary>
    /// The volumes there are, for the strip (a failed backup of a volume that is gone needs no attention); asked only when such a backup is there to judge, and
    /// null when the engine cannot say (the strip then counts it).
    /// </summary>
    private static async Task<IReadOnlyCollection<string>?> VolumesAsync(IServiceProvider services, IReadOnlyList<BackupItem> items, CancellationToken ct)
    {
        if (!items.Any(i => i.IsVolume && i.Status == BackupStatus.Failed))
        {
            return null;
        }

        var volumes = services.GetRequiredService<MatOS.Core.Volumes.VolumeService>();
        try
        {
            return await volumes.IsAvailableAsync(ct) ? (await volumes.ListAsync(sizes: false, ct, all: true)).Select(v => v.Name).ToHashSet(StringComparer.Ordinal) : null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            services.GetRequiredService<ILogger<BackupBoard>>().LogDebug(ex, "The volumes could not be listed for the backups");
            return null;
        }
    }

    /// <summary>The next run in the zone of the plan (the one its times are of), else in the time of this computer; or why there is none.</summary>
    public static string NextOf(BackupPlan plan)
    {
        if (plan.NextRunUtc is not { } next)
        {
            return plan.When.Repeat == PlanRepeat.Manual ? "By hand" : plan.Enabled ? "Not planned" : "Paused";
        }

        return !plan.When.IsUtc && TimeZoneInfo.TryFindSystemTimeZoneById(plan.When.TimeZone!, out var zone)
            ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(next, DateTimeKind.Utc), zone).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
            : Format.DateTimeLocal(next);
    }

    /// <summary>The apps and volumes of a set of backups in a few words.</summary>
    public static string Describe(IReadOnlyList<TaskSubject> subjects)
    {
        var apps = subjects.Where(s => !s.IsVolume).Select(s => s.Name).ToList();
        var volumes = subjects.Count(s => s.IsVolume);
        var parts = new List<string>();
        if (apps.Count > 0)
        {
            parts.Add(apps.Count <= 3 ? string.Join(", ", apps) : $"{apps.Count} apps");
        }

        if (volumes > 0)
        {
            parts.Add(volumes == 1 ? "1 volume" : $"{volumes} volumes");
        }

        return parts.Count == 0 ? "Nothing yet" : string.Join(" and ", parts);
    }

    /// <summary>The class of a run in the toolkit's timeline, from its tone (the same on every tab and in the chart).</summary>
    public static string TimelineClass(BackupRunGroup run) => run.Tone switch
    {
        "ok" => "mat-timeline__ok",
        "warn" => "mat-timeline__warn",
        "error" => "mat-timeline__error",
        _ => string.Empty,
    };

    /// <summary>A run in words: "2 apps and 1 volume, 1.2 GB" and how many failed.</summary>
    public static string RunText(BackupRunGroup run)
    {
        var apps = run.Items.Count(i => !i.IsVolume);
        var volumes = run.Items.Count(i => i.IsVolume);
        var parts = new List<string>();
        if (apps > 0) { parts.Add(apps == 1 ? run.Items.First(i => !i.IsVolume).Subject : $"{apps} apps"); }
        if (volumes > 0) { parts.Add(volumes == 1 ? "the volume " + run.Items.First(i => i.IsVolume).Subject : $"{volumes} volumes"); }
        var text = string.Join(" and ", parts);
        if (run.Bytes > 0) { text += ", " + Format.Size(run.Bytes); }
        if (run.FailedCount > 0) { text += $" · {run.FailedCount} failed"; }
        return text;
    }
}
