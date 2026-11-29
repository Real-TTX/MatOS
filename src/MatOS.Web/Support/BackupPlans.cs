using MatOS.Core.Backups;
using MatOS.Core.Data;
using MatOS.Core.Setup;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>The parts of the backup plans the pages share: the zone a browser names, the plan of one click.</summary>
public static class BackupPlans
{
    /// <summary>The time zone a form posted (the browser's, filled in by <c>js/matos.js</c> into <c>data-time-zone</c>), when this computer knows it; else null (UTC).</summary>
    public static string? Zone(string? posted)
        => string.IsNullOrWhiteSpace(posted) || posted is "UTC" or "Etc/UTC" || !TimeZoneInfo.TryFindSystemTimeZoneById(posted.Trim(), out _) ? null : posted.Trim();

    /// <summary>
    /// Makes the plan of one click (<see cref="GettingStarted.NightlyPlan"/>) to the default target (else the first). An older engine without the tiers keeps the last 7
    /// instead. Returns null when it was made, else the reason.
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
        var input = GettingStarted.NightlyPlan(target.Id, Zone(zone));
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
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            return BackupTargetService.Reason(ex as InvalidOperationException ?? new InvalidOperationException(ex.Message));
        }

        services.GetRequiredService<GettingStartedService>().Forget();
        return null;
    }
}
