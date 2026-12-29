using MatOS.Core.Backups;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Volumes;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>
/// Restoring a backup, the same for the page (<c>/Backups/Restore</c>) and the app on a phone (<c>/api/apps/v1/backups</c>): what of it can be restored as a copy,
/// and the jobs that put it back or make the copies.
/// </summary>
public sealed class BackupRestores(MatOSDbContext db, JobService jobs, VolumeService volumes)
{
    /// <summary>The volumes of a backup that can be restored as copies: (the id of its archive, the volume).</summary>
    public static List<BackupVolume> PartsOf(BackupItem backup)
        => backup.IsVolume
            ? [new BackupVolume(MatDockBackupProvider.VolumeId(BackupHub.SplitId(backup.Id).Raw) ?? "", backup.Volume!, backup.SizeBytes)]
            : backup.Volumes?.ToList() ?? [];

    /// <summary>The app as it exists now; <c>null</c> when it was uninstalled (the restore re-creates it) or the backup is of a volume.</summary>
    public async Task<InstalledApp?> AppOfAsync(BackupItem backup, CancellationToken ct)
        => backup.IsVolume ? null : await db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.Slug == backup.AppSlug, ct);

    /// <summary>Puts the backup back where it came from; <paramref name="backupFirst"/> keeps what is there now (only an app that still exists has something to keep).</summary>
    public async Task<long> ToItsPlaceAsync(BackupItem backup, bool backupFirst, CancellationToken ct)
    {
        var app = await AppOfAsync(backup, ct);
        return await jobs.EnqueueAsync(JobKind.Restore, $"Restore {backup.Subject} from {Stamp(backup)}", app, AppJobs.Restore(backup.Id, app is not null && backupFirst), ct);
    }

    /// <summary>Restores volumes of the backup into new ones; <paramref name="names"/> is the new name per archive. Answers with the job, or with what is wrong.</summary>
    public async Task<(long Job, string? Problem)> AsCopiesAsync(BackupItem backup, IReadOnlyDictionary<string, string?> names, CancellationToken ct)
    {
        if (!backup.CanCopy)
        {
            return (0, "This backup can only be put back where it was.");
        }

        var copies = PartsOf(backup).Where(p => names.ContainsKey(p.Id)).Select(p => new VolumeCopy(p.Id, p.Name, (names[p.Id] ?? string.Empty).Trim())).ToList();
        var existing = (await volumes.ListAsync(sizes: false, ct, all: true)).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        if (BackupCopies.CopyProblem(copies, existing) is { } problem)
        {
            return (0, problem);
        }

        return (await jobs.EnqueueAsync(JobKind.Restore, $"Restore {backup.Subject} from {Stamp(backup)} as a copy", null, AppJobs.RestoreCopies(backup.Id, copies), ct), null);
    }

    private static string Stamp(BackupItem backup) => backup.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
