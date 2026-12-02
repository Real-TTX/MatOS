using MatOS.Core.Catalog;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Files;

/// <summary>
/// Files (docs/ARCHITECTURE.md "The file manager"), an app of the home screen and the one place of the volumes: a file explorer like the one of Windows or of a Mac.
/// It opens on its start (recent folders, then the volumes as places), never straight into a volume. The sidebar shows the volumes in one of two views: "Apps"
/// (grouped by compose project, the project cut off the names: <see cref="FileGroups"/>) or "Volumes" (every one by its name), and the person's favourites. A folder
/// is a list with sortable columns or icons; the toolbar has back, forward, up, the path, a search, the view and a menu (a new folder, upload, the bin, a new volume,
/// the volumes). A right click, the keys, dragging and dropping, the preview, copy and move between volumes. The page draws the frame, the sidebar and the start;
/// js/files.js does the rest over <c>/api/files</c> (Infrastructure/FileEndpoints). Administrators only.
/// </summary>
public class IndexModel : PageModel
{
    private readonly FileManagerService _files;
    private readonly CatalogService _catalog;

    public IndexModel(FileManagerService files, CatalogService catalog)
    {
        _files = files;
        _catalog = catalog;
    }

    /// <summary>The volume shown first (?volume=), else none: the start.</summary>
    public string? Volume { get; set; }

    /// <summary>The folder shown first (?path=).</summary>
    public string Path { get; set; } = string.Empty;

    /// <summary>The group of the view "Apps" shown first (?app=, a key of <see cref="FileGroups"/>).</summary>
    public string? Group { get; set; }

    public List<FileRoot> Roots { get; private set; } = [];

    /// <summary>The view "Apps".</summary>
    public List<FileGroup> Groups { get; private set; } = [];

    /// <summary>The view "Volumes".</summary>
    public List<FileRoot> Volumes { get; private set; } = [];

    /// <summary>MatDock does not answer, or not with the API of the file manager.</summary>
    public bool Unavailable { get; private set; }

    public string? Problem { get; private set; }

    /// <summary>The explorer is drawn (else the page says why not).</summary>
    public bool Ready => !Unavailable && Roots.Count > 0;

    public string? IconOf(FileGroup group) => group.App is { } app ? _catalog.IconOf(app.CatalogId) : null;

    /// <summary>The group a volume is in, for the path of the view "Apps".</summary>
    public FileGroup? GroupOf(FileRoot root) => Groups.FirstOrDefault(g => g.Places.Any(p => p.Name == root.Name));

    /// <summary>The icon of a volume: a share is a server, the rest a drive.</summary>
    public static string IconOf(FileRoot root) => root.Volume.IsShare ? "server" : "hard-drive";

    /// <summary>The line under a volume's name: what it is and whose.</summary>
    public static string MetaOf(FileRoot root, bool withApp)
    {
        var kind = root.Volume.IsShare ? root.Volume.KindLabel : "This machine";
        var whose = withApp && root.Volume.Owner is { } app ? app.Name : null;
        var read = root.Writable ? null : "read-only";
        return string.Join(" · ", new[] { whose, kind, read }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public async Task OnGetAsync(string? volume, string? path, string? app)
    {
        var ct = HttpContext.RequestAborted;
        Unavailable = !await _files.IsAvailableAsync(ct);
        if (Unavailable)
        {
            return;
        }

        try
        {
            Roots = await _files.RootsAsync(ct);
        }
        catch (InvalidOperationException ex)
        {
            Problem = VolumeService.Reason(ex);
        }

        Groups = FileGroups.ByApp(Roots);
        Volumes = FileGroups.ByVolume(Roots);
        Volume = VolumePaths.IsVolumeName(volume) && Roots.Any(r => r.Name == volume) ? volume : null;
        Path = Volume is not null && VolumePaths.Normalize(path) is { } p && !FileBin.IsInBin(p) ? p : string.Empty;
        Group = Volume is null && Groups.Any(g => g.Key == app) ? app : null;
    }
}
