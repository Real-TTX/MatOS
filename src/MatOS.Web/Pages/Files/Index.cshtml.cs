using MatOS.Core.Catalog;
using MatOS.Core.Nodes;
using MatOS.Core.Volumes;
using MatOS.Web.Support;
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
    private readonly VolumeService _volumes;
    private readonly NodeService _nodes;

    public IndexModel(FileManagerService files, CatalogService catalog, VolumeService volumes, NodeService nodes)
    {
        _files = files;
        _catalog = catalog;
        _volumes = volumes;
        _nodes = nodes;
    }

    /// <summary>The computer whose volumes the page shows (<c>?node=</c>, MatDock's environment); null is this machine (docs/ARCHITECTURE.md "Nodes").</summary>
    public long? Node { get; private set; }

    /// <summary>The name of that computer (<c>This machine</c> or the node's).</summary>
    public string NodeName { get; private set; } = NodeService.ThisMachine;

    /// <summary>The computers to switch between: this machine first, then the nodes; empty when there is no node (no switcher then).</summary>
    public List<FileComputer> Computers { get; private set; } = [];

    /// <summary>The computers as tabs, for the page when the explorer is not drawn (a node offline, no volumes); null without nodes.</summary>
    public MatOS.Web.Controls.TabBarModel? ComputerTabs => NodeQuery.Tabs(Computers, "/Files");

    /// <summary>The node shown is not online (or MatDock does not know it): its volumes are not asked, the page says so.</summary>
    public string? NodeProblem { get; private set; }

    /// <summary>A link to a page of the volumes with the node of this page: <c>/Volumes/Edit</c> or <c>/Volumes/Edit?node=3</c>.</summary>
    public string WithNode(string path) => NodeQuery.With(path, Node);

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
    public bool Ready => !Unavailable && NodeProblem is null && Roots.Count > 0;

    public string? IconOf(FileGroup group) => group.App is { } app ? _catalog.IconOf(app.CatalogId) : null;

    /// <summary>The group a volume is in, for the path of the view "Apps".</summary>
    public FileGroup? GroupOf(FileRoot root) => Groups.FirstOrDefault(g => g.Places.Any(p => p.Name == root.Name));

    /// <summary>The icon of a volume: a share is a server, the rest a drive.</summary>
    public static string IconOf(FileRoot root) => root.Volume.IsShare ? "server" : "hard-drive";

    /// <summary>The line under a volume's name: what it is and whose.</summary>
    public static string MetaOf(FileRoot root, bool withApp)
    {
        var kind = root.Volume.IsShare ? root.Volume.KindLabel : root.Volume.NodeName ?? NodeService.ThisMachine;
        var whose = withApp && root.Volume.Owner is { } app ? app.Name : null;
        var read = root.Writable ? null : "read-only";
        return string.Join(" · ", new[] { whose, kind, read }.Where(s => !string.IsNullOrEmpty(s)));
    }

    public async Task OnGetAsync(string? volume, string? path, string? app, long? node)
    {
        var ct = HttpContext.RequestAborted;
        Unavailable = !await _files.IsAvailableAsync(ct);
        if (Unavailable)
        {
            return;
        }

        // The computer: this machine unless a node MatDock knows is named (another number is this machine, as on the Task Manager).
        Computers = FileGroups.Computers(await _nodes.ChoicesAsync(ct), node);
        var shown = Computers.FirstOrDefault(c => c.Current);
        Node = shown?.Node;
        NodeName = shown?.Name ?? NodeService.ThisMachine;
        NodeProblem = await _volumes.NodeProblemAsync(Node, ct);
        if (NodeProblem is not null)
        {
            return;
        }

        try
        {
            Roots = await _files.RootsAsync(ct, Node);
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
