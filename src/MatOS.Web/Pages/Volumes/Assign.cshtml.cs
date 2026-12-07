using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Volumes;

/// <summary>
/// Gives a volume to an app (docs/ARCHITECTURE.md "Volumes and the file explorer"): as one of its data folders, or as a further folder at a path of the person's
/// choosing; the app is deployed again (a job). A volume of another app is copied into a new volume of MatOS first (removing that app would take the original
/// along), and a volume can also only be copied.
/// </summary>
public class AssignModel : PageModel
{
    private readonly VolumeService _volumes;
    private readonly CatalogService _catalog;
    private readonly MatOS.Core.Data.MatOSDbContext _db;
    private readonly JobService _jobs;

    public AssignModel(VolumeService volumes, CatalogService catalog, MatOS.Core.Data.MatOSDbContext db, JobService jobs)
    {
        _volumes = volumes;
        _catalog = catalog;
        _db = db;
        _jobs = jobs;
    }

    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    /// <summary>The computer of the volume (<c>?node=</c>, docs/ARCHITECTURE.md "Nodes"); null is this machine. Only an app there gets it, and a copy is made there.</summary>
    [BindProperty(SupportsGet = true)]
    public long? Node { get; set; }

    /// <summary>That computer in a sentence: <c>this machine</c> or the name of the node.</summary>
    public string Here { get; private set; } = "this machine";

    /// <summary>A link with the computer of the volume.</summary>
    public string WithNode(string path) => MatOS.Web.Support.NodeQuery.With(path, Node);

    public VolumeView Volume { get; private set; } = null!;

    /// <summary>The volume can be given as it is; otherwise it is copied first.</summary>
    public bool Assignable { get; private set; }

    /// <summary>The apps it can be given to (on the computer of the volume, not an engine) with their catalog entries.</summary>
    public List<(InstalledApp App, CatalogApp Catalog)> Apps { get; private set; } = [];

    /// <summary>The app, or 0 to only copy the volume.</summary>
    [BindProperty]
    public long AppId { get; set; }

    /// <summary><c>folder</c> or <c>mount</c>.</summary>
    [BindProperty]
    public string? As { get; set; } = "mount";

    /// <summary>The data folder (its compose volume), by app: <c>Folder[appId]</c>.</summary>
    [BindProperty]
    public Dictionary<long, string?> Folder { get; set; } = new();

    /// <summary>The service of a further folder, by app.</summary>
    [BindProperty]
    public Dictionary<long, string?> Service { get; set; } = new();

    [BindProperty]
    public string? Path { get; set; }

    [BindProperty]
    public bool ReadOnly { get; set; }

    /// <summary>The name of the copy (when the volume is copied).</summary>
    [BindProperty]
    public string? CopyName { get; set; }

    [BindProperty]
    public bool CopyFirst { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        CopyName = FreeCopyName();
        CopyFirst = !Assignable;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var copy = CopyFirst || !Assignable || AppId == 0;
        var copyName = string.IsNullOrWhiteSpace(CopyName) ? FreeCopyName() : CopyName.Trim();
        if (copy && !VolumePaths.IsOwnName(copyName))
        {
            ModelState.AddModelError(nameof(CopyName), "The name of the copy is lowercase letters, digits and . _ - (it starts with a letter or a digit, at most 63).");
        }
        else if (copy && await _volumes.GetAsync(copyName, size: false, ct, Node) is not null)
        {
            ModelState.AddModelError(nameof(CopyName), $"A volume called {copyName} exists already.");
        }

        VolumeTarget? target = null;
        if (AppId != 0)
        {
            if (Apps.FirstOrDefault(a => a.App.Id == AppId) is not { App: not null } chosen)
            {
                ModelState.AddModelError(nameof(AppId), "Choose an app.");
            }
            else if (As == "folder")
            {
                var folder = Folder.GetValueOrDefault(AppId);
                if (chosen.Catalog.Folders.All(f => f.Volume != folder))
                {
                    ModelState.AddModelError(string.Empty, $"Choose which data folder of {chosen.App.Name} it becomes.");
                }
                else
                {
                    target = new VolumeTarget(AppId, folder, null);
                }
            }
            else
            {
                var service = Service.GetValueOrDefault(AppId) ?? chosen.Catalog.Ui?.Service ?? chosen.Catalog.ServiceNames.FirstOrDefault() ?? string.Empty;
                var mount = new AppMount(service, copy ? copyName : Volume.Name, AppMounts.NormalizePath(Path) ?? Path?.Trim() ?? string.Empty, ReadOnly);
                foreach (var problem in AppMounts.Validate(chosen.Catalog, [mount]))
                {
                    ModelState.AddModelError(nameof(Path), problem);
                }

                target = new VolumeTarget(AppId, null, mount);
            }
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var app = AppId == 0 ? null : Apps.First(a => a.App.Id == AppId).App;
        long jobId;
        if (copy)
        {
            jobId = await _jobs.EnqueueAsync(JobKind.Volume, app is null ? $"Copy {Volume.Name} into {copyName}" : $"Copy {Volume.Name} for {app.Name}", app,
                VolumeJobs.Copy(Volume.Name, copyName, $"Copy of {Volume.Name}", target, Node), ct);
        }
        else
        {
            jobId = await _jobs.EnqueueAsync(JobKind.Redeploy, $"Give {Volume.Name} to {app!.Name}", app, VolumeJobs.Assign(Volume.Name, target!, Node), ct);
        }

        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    private async Task<bool> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (!VolumePaths.IsVolumeName(Name) || !await _volumes.IsAvailableAsync(ct) || await _volumes.NodeProblemAsync(Node, ct) is not null
            || await _volumes.GetAsync(Name!, size: false, ct, Node) is not { } volume)
        {
            return false;
        }

        Volume = volume;
        Assignable = _volumes.CanChoose(volume);
        Here = VolumeView.Computer(volume.NodeName);
        Apps = (await _db.InstalledApps.AsNoTracking().Where(a => a.NodeId == Node).OrderBy(a => a.Name).ToListAsync(ct))
            .Select(a => (App: a, Catalog: _catalog.Get(a.CatalogId)!))
            .Where(a => a.Catalog is { Core: false } && a.App.Lifecycle == AppLifecycle.Installed)
            .ToList();
        return true;
    }

    private string FreeCopyName()
    {
        var stem = Volume.Name.ToLowerInvariant();
        var name = (stem.Length > 55 ? stem[..55] : stem) + "-copy";
        return VolumePaths.IsOwnName(name) ? name : "volume-copy";
    }
}
