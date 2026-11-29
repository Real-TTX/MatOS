using MatOS.Core.Backups;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// Restores a backup (docs/ARCHITECTURE.md "Backup plans"): back to its place (an app with its stack, a volume into itself), or as a copy: its volumes into new
/// volumes beside the old ones, which the file explorer opens; the app is not touched.
/// </summary>
public class RestoreModel : PageModel
{
    private readonly MatOSDbContext _db;
    private readonly BackupHub _backups;
    private readonly JobService _jobs;
    private readonly VolumeService _volumes;

    public RestoreModel(MatOSDbContext db, BackupHub backups, JobService jobs, VolumeService volumes)
    {
        _db = db;
        _backups = backups;
        _jobs = jobs;
        _volumes = volumes;
    }

    public BackupItem Backup { get; private set; } = null!;

    /// <summary>The app as it exists now; <c>null</c> when it was uninstalled (the restore re-creates it) or the backup is of a volume.</summary>
    public InstalledApp? App { get; private set; }

    /// <summary>The volumes of the backup that can be restored as copies: (the id of its archive, the volume).</summary>
    public List<BackupVolume> Parts { get; private set; } = new();

    /// <summary><c>place</c>: back where it came from; <c>copy</c>: into new volumes.</summary>
    [BindProperty]
    public string Mode { get; set; } = "place";

    [BindProperty]
    public bool BackupFirst { get; set; } = true;

    /// <summary>The archives ticked for a copy.</summary>
    [BindProperty]
    public List<string> Copy { get; set; } = new();

    /// <summary>The name of the new volume per archive.</summary>
    [BindProperty]
    public Dictionary<string, string> Names { get; set; } = new();

    public async Task<IActionResult> OnGetAsync(string id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        Copy = Parts.Select(p => p.Id).ToList();
        Names = Parts.ToDictionary(p => p.Id, p => BackupCopies.CopyName(p.Name, Backup.CreatedUtc));
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        if (Mode == "copy")
        {
            if (!Backup.CanCopy)
            {
                ModelState.AddModelError(string.Empty, "This backup can only be put back where it was.");
                return Page();
            }

            var copies = Parts.Where(p => Copy.Contains(p.Id)).Select(p => new VolumeCopy(p.Id, p.Name, (Names.GetValueOrDefault(p.Id) ?? string.Empty).Trim())).ToList();
            var existing = (await _volumes.ListAsync(sizes: false, HttpContext.RequestAborted, all: true)).Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
            if (BackupCopies.CopyProblem(copies, existing) is { } problem)
            {
                ModelState.AddModelError(string.Empty, problem);
                return Page();
            }

            var copyJob = await _jobs.EnqueueAsync(JobKind.Restore, $"Restore {Backup.Subject} from {Stamp(Backup)} as a copy", null,
                AppJobs.RestoreCopies(Backup.Id, copies), HttpContext.RequestAborted);
            return RedirectToPage("/Jobs/Details", new { id = copyJob });
        }

        var jobId = await _jobs.EnqueueAsync(
            JobKind.Restore,
            $"Restore {Backup.Subject} from {Stamp(Backup)}",
            App,
            AppJobs.Restore(Backup.Id, App is not null && BackupFirst),
            HttpContext.RequestAborted);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    private async Task<bool> LoadAsync(string id)
    {
        var backup = await _backups.GetAsync(id, HttpContext.RequestAborted);
        if (backup is null || backup.Status != BackupStatus.Succeeded)
        {
            return false;
        }

        Backup = backup;
        App = backup.IsVolume ? null : await _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.Slug == backup.AppSlug, HttpContext.RequestAborted);
        Parts = backup.IsVolume
            ? [new BackupVolume(MatDockBackupProvider.VolumeId(BackupHub.SplitId(backup.Id).Raw) ?? "", backup.Volume!, backup.SizeBytes)]
            : backup.Volumes?.ToList() ?? [];
        return true;
    }

    private static string Stamp(BackupItem backup) => backup.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}
