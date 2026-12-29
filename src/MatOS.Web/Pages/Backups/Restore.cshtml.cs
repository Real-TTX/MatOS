using MatOS.Core.Backups;
using MatOS.Core.Entities;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// Restores in four steps, one page each (docs/ARCHITECTURE.md "Backup tasks"; MatDesign FORM-26 server-driven): 1 the task, 2 the version (a run of it), 3 what
/// (an app or a volume of that run), 4 how: back to its place (an app with its stack, a volume into itself) or as a copy (its volumes into new ones beside the old
/// ones, which Files opens; the app is not touched), then a job with its live log. A link with <c>id</c> (a backup) starts at the last step.
/// </summary>
public class RestoreModel : PageModel
{
    private readonly BackupRestores _restores;

    public RestoreModel(BackupRestores restores)
    {
        _restores = restores;
    }

    public const int Steps = 4;

    public static readonly string[] StepNames = ["Task", "Version", "What", "How"];

    /// <summary>The step shown, 1 to 4.</summary>
    public int Step { get; private set; } = 1;

    public BackupBoard Board { get; private set; } = null!;

    /// <summary>The task chosen (steps 2 to 4; at step 4 the one the backup belongs to).</summary>
    public BackupTaskView? Current { get; private set; }

    /// <summary>The version chosen (steps 3 and 4).</summary>
    public BackupRunGroup? Run { get; private set; }

    /// <summary>The backup to restore (step 4).</summary>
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

    /// <summary>The tasks that have something to restore (step 1).</summary>
    public IEnumerable<BackupTaskView> Restorable => Board.Tasks.Where(t => t.Versions > 0);

    /// <summary>The address of a step: the task, the run and the backup chosen so far.</summary>
    public string Link(string? task = null, string? run = null, string? id = null)
    {
        var query = new List<string>();
        if (task is not null) { query.Add("task=" + Uri.EscapeDataString(task)); }
        if (run is not null) { query.Add("run=" + Uri.EscapeDataString(run)); }
        if (id is not null) { query.Add("id=" + Uri.EscapeDataString(id)); }
        return "/Backups/Restore" + (query.Count == 0 ? "" : "?" + string.Join("&", query));
    }

    /// <summary>Where Back leads from the step shown.</summary>
    public string BackLink => Step switch
    {
        4 when Current is not null && Run is not null => Link(Current.Id, Run.Key),
        3 => Link(Current?.Id),
        2 => Link(),
        _ => "/Backups",
    };

    public async Task<IActionResult> OnGetAsync(string? id, string? task, string? run)
    {
        if (!await LoadAsync(id, task, run))
        {
            return NotFound();
        }

        if (Step == 4)
        {
            Copy = Parts.Select(p => p.Id).ToList();
            Names = Parts.ToDictionary(p => p.Id, p => BackupCopies.CopyName(p.Name, Backup.CreatedUtc));
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync(string id, string? task, string? run)
    {
        if (!await LoadAsync(id, task, run) || Step != 4)
        {
            return NotFound();
        }

        if (Mode == "copy")
        {
            var names = Copy.Distinct(StringComparer.Ordinal).ToDictionary(archive => archive, archive => (string?)Names.GetValueOrDefault(archive), StringComparer.Ordinal);
            var (copyJob, problem) = await _restores.AsCopiesAsync(Backup, names, HttpContext.RequestAborted);
            if (problem is not null)
            {
                ModelState.AddModelError(string.Empty, problem);
                return Page();
            }

            return RedirectToPage("/Jobs/Details", new { id = copyJob });
        }

        return RedirectToPage("/Jobs/Details", new { id = await _restores.ToItsPlaceAsync(Backup, BackupFirst, HttpContext.RequestAborted) });
    }

    /// <summary>Reads the backups and works out the step: a backup (4), a task and a run (3), a task (2), nothing (1). False when something named is not there.</summary>
    private async Task<bool> LoadAsync(string? id, string? task, string? run)
    {
        Board = await BackupBoard.LoadAsync(HttpContext.RequestServices, HttpContext.RequestAborted);
        Current = task is null ? null : Board.Find(task);
        if (task is not null && Current is null)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(id))
        {
            var backup = Board.Items.FirstOrDefault(i => i.Id == id);
            if (backup is null || backup.Status != BackupStatus.Succeeded)
            {
                return false;
            }

            Backup = backup;
            Current ??= Board.Tasks.FirstOrDefault(t => t.Items.Any(i => i.Id == id));
            Run = Current?.Runs.FirstOrDefault(r => r.Key == run && r.Items.Any(i => i.Id == id)) ?? Current?.Runs.FirstOrDefault(r => r.Items.Any(i => i.Id == id));
            App = await _restores.AppOfAsync(backup, HttpContext.RequestAborted);
            Parts = BackupRestores.PartsOf(backup);
            Step = 4;
            return true;
        }

        if (Current is not null && run is not null)
        {
            Run = Current.Runs.FirstOrDefault(r => r.Key == run);
            if (Run is null)
            {
                return false;
            }

            Step = 3;
            return true;
        }

        Step = Current is null ? 1 : 2;
        return true;
    }
}
