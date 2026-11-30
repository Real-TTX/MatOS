using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Files;

/// <summary>
/// The file manager (docs/ARCHITECTURE.md "The file manager"), an app of the home screen: the volumes and shares at the left as a tree, a folder as a list or as
/// tiles, search, several chosen at once, upload by dragging (in parts, with progress), download (a folder as a zip), a new folder, rename, copy and move (also by
/// dragging, between volumes too), delete into a bin or for good, a preview of pictures, texts, PDFs, videos and sounds, a menu on a right click and the keys of a
/// file manager. The page draws the frame and the volumes; js/files.js does the rest over <c>/api/files</c> (Infrastructure/FileEndpoints). Administrators only.
/// </summary>
public class IndexModel : PageModel
{
    private readonly FileManagerService _files;

    public IndexModel(FileManagerService files)
    {
        _files = files;
    }

    /// <summary>The volume shown first (?volume=), else the first one.</summary>
    public string? Volume { get; set; }

    /// <summary>The folder shown first (?path=).</summary>
    public string Path { get; set; } = string.Empty;

    public List<FileRoot> Roots { get; private set; } = [];

    /// <summary>MatDock does not answer, or not with the API of the file manager.</summary>
    public bool Unavailable { get; private set; }

    public string? Problem { get; private set; }

    public async Task OnGetAsync(string? volume, string? path)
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

        Volume = VolumePaths.IsVolumeName(volume) && Roots.Any(r => r.Name == volume) ? volume : Roots.FirstOrDefault()?.Name;
        Path = Volume == volume && VolumePaths.Normalize(path) is { } p && !FileBin.IsInBin(p) ? p : string.Empty;
    }
}
