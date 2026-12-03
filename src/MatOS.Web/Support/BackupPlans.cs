using MatOS.Core.Backups;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Setup;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>The parts of the backup plans the pages share: the zone a browser names, the names in use, the plan of one click.</summary>
public static class BackupPlans
{
    /// <summary>The time zone a form posted (the browser's, filled in by <c>js/matos.js</c> into <c>data-time-zone</c>), when this computer knows it; else null (UTC).</summary>
    public static string? Zone(string? posted)
        => string.IsNullOrWhiteSpace(posted) || posted is "UTC" or "Etc/UTC" || !TimeZoneInfo.TryFindSystemTimeZoneById(posted.Trim(), out _) ? null : posted.Trim();

    /// <summary>
    /// The names a new task cannot have: those of the tasks there are (also those set up outside MatOS: MatDock would replace a schedule of the same name) and
    /// those the backups name (a task of a deleted one's name would take its backups as its own: BackupTasks.Belongs). Case does not matter.
    /// </summary>
    public static async Task<HashSet<string>> TakenNamesAsync(BackupHub hub, CancellationToken ct)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        taken.UnionWith((await hub.ListPlansAsync(ct)).Select(p => p.Name));
        taken.UnionWith((await hub.ListAsync(ct)).Select(b => b.PlanName).Where(n => n is not null).Select(n => n!));
        return taken;
    }

    /// <summary>A name that is not taken: the name itself, else with " 2", " 3" and so on.</summary>
    public static string Free(string name, IReadOnlySet<string> taken)
    {
        if (!taken.Contains(name))
        {
            return name;
        }

        for (var n = 2; ; n++)
        {
            var next = $"{name} {n}";
            if (!taken.Contains(next))
            {
                return next;
            }
        }
    }

    /// <summary>
    /// Makes the plan of one click (<see cref="GettingStarted.NightlyPlan"/>) to the default target (else the first). An older engine without the tiers keeps the last 7
    /// instead. The apps MatOS runs itself (MatDock among them) are not in a plan of MatDock: each that no task holds gets a task of MatOS's own runner, every
    /// night on this machine, the last 7. Returns null when it was made, else the reason.
    /// </summary>
    public static async Task<string?> MakeNightlyAsync(IServiceProvider services, string? zone, CancellationToken ct)
    {
        var target = (await services.GetRequiredService<BackupTargetService>().ListAsync(ct)).FirstOrDefault();
        if (target is null)
        {
            return "Add a target first: the plan keeps the backups there.";
        }

        var hub = services.GetRequiredService<BackupHub>();
        var apps = await services.GetRequiredService<MatOSDbContext>().InstalledApps.AsNoTracking().ToListAsync(ct);
        var taken = await TakenNamesAsync(hub, ct);
        var input = GettingStarted.NightlyPlan(target.Id, Zone(zone));
        input.Name = Free(input.Name, taken);
        if (await hub.CannotSaveAsync(input, apps, ct) is not null)
        {
            input.Keep = PlanKeep.LastOf(7);
        }

        if (await hub.CannotSaveAsync(input, apps, ct) is { } problem)
        {
            return problem;
        }

        try
        {
            await hub.SavePlanAsync(input, apps, ct);
            taken.Add(input.Name);
            await CoverOwnAppsAsync(services, hub, apps, taken, Zone(zone), ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            return BackupTargetService.Reason(ex as InvalidOperationException ?? new InvalidOperationException(ex.Message));
        }

        services.GetRequiredService<GettingStartedService>().Forget();
        return null;
    }

    /// <summary>A task every night on this machine for each app MatOS runs itself that no task holds yet (MatOS's own runner backs up only those).</summary>
    private static async Task CoverOwnAppsAsync(IServiceProvider services, BackupHub hub, List<InstalledApp> apps, HashSet<string> taken, string? zone, CancellationToken ct)
    {
        var plans = await hub.ListPlansAsync(ct);
        foreach (var app in apps.Where(a => a.Lifecycle == AppLifecycle.Installed && a.Engine == "local"))
        {
            if (plans.Any(p => BackupTasks.AppsOf(p, [new InstalledRef(app.Slug, app.Engine)]).Any()))
            {
                continue;
            }

            var own = new PlanInput
            {
                Name = Free($"{app.Name} every night", taken),
                What = new PlanWhat(false, [app.Slug], []),
                When = PlanWhen.Nightly(zone),
                Keep = PlanKeep.LastOf(7),
                TargetId = null,
                StopApps = true,
            };
            if (await hub.CannotSaveAsync(own, apps, ct) is { } reason)
            {
                services.GetRequiredService<ILogger<BackupHub>>().LogInformation("{App} gets no task of its own every night: {Reason}", app.Slug, reason);
                continue;
            }

            await hub.SavePlanAsync(own, apps, ct);
            taken.Add(own.Name);
        }
    }
}
