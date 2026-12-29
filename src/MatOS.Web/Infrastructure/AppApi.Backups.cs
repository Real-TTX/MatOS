using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Mcp;
using MatOS.Web.Support;

namespace MatOS.Web.Infrastructure;

/// <summary>The backups for the app on a phone: the tasks with their runs, every backup, running and pausing a task, restoring and deleting. Making and changing a task stays in the browser.</summary>
public static partial class AppApi
{
    /// <summary>The runs of a task in one answer, newest first.</summary>
    private const int MaxRuns = 60;

    /// <summary>How a backup is restored: <c>place</c> or <c>copy</c>; the ids of the archives with the names of the new volumes for a copy.</summary>
    public sealed record RestoreBody(string? Mode, bool? BackupFirst, Dictionary<string, string?>? Copies);

    private static void MapBackups(RouteGroupBuilder admin)
    {
        admin.MapGet("/backups", async (HttpContext http, CancellationToken ct) =>
        {
            var board = await BackupBoard.LoadAsync(http.RequestServices, ct);
            return Answer(new
            {
                overview = new
                {
                    protectedApps = board.Overview.ProtectedApps,
                    apps = board.Overview.TotalApps,
                    lastAt = Utc(board.Overview.LastSuccessUtc),
                    attention = board.Overview.Attention,
                    bytes = board.Overview.SpaceUsed,
                    versions = board.Overview.Versions,
                },
                tasks = board.Tasks.Select(t => TaskOf(t, board)),
                targets = board.Targets.Select(t => new { id = t.Id, name = t.Name, isDefault = t.IsDefault }),
                problem = board.MatDockSilent ? "MatDock does not answer, so its backups cannot be listed right now." : null,
                nightly = board.Plans.Count == 0 && board.Targets.Count > 0 && !board.MatDockSilent,
            });
        });

        // The plan of one click: all apps every night to the default target.
        admin.MapPost("/backups/nightly", async (HttpContext http, string? zone, CancellationToken ct) =>
            await BackupPlans.MakeNightlyAsync(http.RequestServices, zone, ct) is { } problem ? Problem(StatusCodes.Status409Conflict, problem) : Answer(new { done = true }));

        admin.MapGet("/backups/task", async (string? id, HttpContext http, CatalogService catalog, CancellationToken ct) =>
        {
            var board = await BackupBoard.LoadAsync(http.RequestServices, ct);
            return board.Find(id ?? string.Empty) is { } task
                ? Answer(new
                {
                    task = TaskOf(task, board),
                    runs = task.Runs.Take(MaxRuns).Select(r => new
                    {
                        id = r.Key,
                        startedAt = Utc(r.StartedUtc),
                        state = r.Tone,
                        bytes = r.Bytes,
                        failed = r.FailedCount,
                        items = r.Items.Select(i => BackupOf(i, board)),
                    }),
                })
                : NoTask();
        });

        admin.MapPost("/backups/task/run", async (string? id, BackupHub hub, JobService jobs, CancellationToken ct) =>
            await hub.GetPlanAsync(id ?? string.Empty, ct) is { } plan
                ? Answer(new { job = await jobs.EnqueueAsync(JobKind.Backup, $"Run the backup plan {plan.Name}", null, AppJobs.RunPlan(plan.Id), ct) })
                : NoTask());

        admin.MapPost("/backups/task/{verb:regex(^(pause|resume)$)}", async (string verb, string? id, BackupHub hub, CancellationToken ct) =>
        {
            if (await hub.GetPlanAsync(id ?? string.Empty, ct) is not { } plan)
            {
                return NoTask();
            }

            if (!plan.Ours)
            {
                return Problem(StatusCodes.Status409Conflict, "This task was not made by MatOS. Change it where it was made.");
            }

            try
            {
                await hub.SetPlanEnabledAsync(plan.Id, verb == "resume", ct);
                return Answer(new { done = true });
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                return Problem(StatusCodes.Status502BadGateway, Said(ex));
            }
        });

        admin.MapGet("/backups/all", async (string? of, int? offset, int? limit, HttpContext http, CancellationToken ct) =>
        {
            var board = await BackupBoard.LoadAsync(http.RequestServices, ct);
            var all = board.Items.Where(i => string.IsNullOrEmpty(of) || BackupTasks.SubjectKey(i) == of).OrderByDescending(i => i.CreatedUtc).ToList();
            var from = Math.Max(0, offset ?? 0);
            return Answer(new
            {
                total = all.Count,
                items = all.Skip(from).Take(McpRules.Limit(limit, 100, 500)).Select(i => BackupOf(i, board)),
                subjects = BackupTasks.Subjects(board.Items).Select(s => new { key = s.Key, name = s.IsVolume ? s.Name : board.AppNameOf(s.Key[4..]), volume = s.IsVolume, versions = s.Versions }),
            });
        });

        admin.MapGet("/backups/one", async (string? id, HttpContext http, BackupRestores restores, CancellationToken ct) =>
        {
            var board = await BackupBoard.LoadAsync(http.RequestServices, ct);
            if (board.Items.FirstOrDefault(i => i.Id == id) is not { } backup)
            {
                return NoBackup();
            }

            var app = await restores.AppOfAsync(backup, ct);
            return Answer(new
            {
                backup = BackupOf(backup, board),
                task = board.Tasks.FirstOrDefault(t => t.Items.Any(i => i.Id == backup.Id))?.Name,
                installed = backup.IsVolume ? (bool?)null : app is not null,
                volumes = BackupRestores.PartsOf(backup).Select(p => new { id = p.Id, name = p.Name, bytes = p.SizeBytes, copy = BackupCopies.CopyName(p.Name, backup.CreatedUtc) }),
            });
        });

        admin.MapPost("/backups/restore", async (string? id, RestoreBody? body, BackupHub hub, BackupRestores restores, JobService jobs, CancellationToken ct) =>
        {
            if (await FindBackupAsync(hub, id, ct) is not { } backup)
            {
                return NoBackup();
            }

            if (backup.Status != BackupStatus.Succeeded)
            {
                return Problem(StatusCodes.Status409Conflict, "Only a backup that is complete can be restored.");
            }

            if (body?.Mode == "copy")
            {
                var (job, problem) = await restores.AsCopiesAsync(backup, body.Copies ?? [], ct);
                return problem is null ? Answer(new { job }) : Problem(StatusCodes.Status409Conflict, problem);
            }

            if (body?.Mode != "place")
            {
                return Problem(StatusCodes.Status400BadRequest, "Choose how to restore the backup.");
            }

            if (await restores.AppOfAsync(backup, ct) is { } app && await jobs.GetActiveAsync(app.Id, ct) is { } active)
            {
                return Problem(StatusCodes.Status409Conflict, $"MatOS is still busy with {app.Name}: {active.Title}.");
            }

            return Answer(new { job = await restores.ToItsPlaceAsync(backup, body.BackupFirst ?? true, ct) });
        });

        admin.MapDelete("/backups/one", async (string? id, BackupHub hub, CancellationToken ct) =>
        {
            if (await FindBackupAsync(hub, id, ct) is not { } backup)
            {
                return NoBackup();
            }

            try
            {
                await hub.DeleteAsync(backup.Id, ct);
                return Answer(new { done = true });
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                return Problem(StatusCodes.Status502BadGateway, Said(ex));
            }
        });
    }

    private static IResult NoTask() => Problem(StatusCodes.Status404NotFound, "This backup task is not there any more.");

    private static IResult NoBackup() => Problem(StatusCodes.Status404NotFound, "This backup is not there any more.");

    /// <summary>What an engine said, in plain words.</summary>
    private static string Said(Exception ex) => ex is InvalidOperationException refused ? BackupTargetService.Reason(refused) : ex.Message;

    private static async Task<BackupItem?> FindBackupAsync(BackupHub hub, string? id, CancellationToken ct)
        => string.IsNullOrEmpty(id) ? null : (await hub.ListAsync(ct)).FirstOrDefault(b => b.Id == id);

    /// <summary>A task in the words of MatOS, and the same in parts for an app that says it in the language of the person.</summary>
    private static object TaskOf(BackupTaskView task, BackupBoard board) => new
    {
        id = task.Id,
        name = task.Name,
        state = task.State switch
        {
            TaskState.Succeeded => "succeeded",
            TaskState.Failed => "failed",
            TaskState.Running => "running",
            _ => "never",
        },
        what = task.What,
        where = task.Where,
        when = task.When,
        keep = task.Keep,
        next = task.Next,
        nextAt = Utc(task.Plan?.NextRunUtc),
        lastAt = Utc(task.LastRunUtc),
        lastBytes = task.LastRunBytes,
        bytes = task.Bytes,
        versions = task.Versions,
        message = task.Message,
        paused = task.Paused,
        // a task somebody made outside MatOS is run from here, never changed
        canRun = task.Plan is not null,
        canPause = task.Plan is { Ours: true } plan && plan.When.Repeat != PlanRepeat.Manual,
        progress = task.Progress is { } p ? new { done = p.Done, total = p.Total, percent = p.Percent, now = p.Now } : null,
        plan = task.Plan is not { } made ? null : new
        {
            allApps = made.What.AllApps,
            apps = made.What.Apps.Select(board.AppNameOf),
            volumes = made.What.Volumes,
            repeat = made.When.Repeat.ToString().ToLowerInvariant(),
            minute = made.When.MinuteOfDay,
            weekday = (int)made.When.Weekday,
            day = made.When.DayOfMonth,
            zone = made.When.IsUtc ? "UTC" : made.When.TimeZone,
            target = made.TargetId is null ? null : task.Where,
            keepLast = made.Keep.Last,
            keepDaily = made.Keep.Daily,
            keepWeekly = made.Keep.Weekly,
            keepMonthly = made.Keep.Monthly,
        },
    };

    private static object BackupOf(BackupItem item, BackupBoard board) => new
    {
        id = item.Id,
        name = item.IsVolume ? item.Volume : board.AppNameOf(item.AppSlug),
        slug = item.IsVolume ? null : item.AppSlug,
        app = item.IsVolume ? null : board.Apps.FirstOrDefault(a => a.Slug == item.AppSlug)?.Id,
        volume = item.IsVolume,
        state = item.Status.ToString().ToLowerInvariant(),
        kind = item.Kind switch
        {
            BackupKind.Manual => "manual",
            BackupKind.PreUpdate => "beforeUpdate",
            _ => "planned",
        },
        plan = item.PlanName,
        target = item.TargetName,
        createdAt = Utc(item.CreatedUtc),
        bytes = item.SizeBytes,
        volumes = item.VolumeCount,
        note = item.PlanName is null ? item.Note : null,
        error = item.Error,
        canCopy = item.CanCopy,
    };
}
