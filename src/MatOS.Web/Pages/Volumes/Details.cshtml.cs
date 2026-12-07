using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Volumes;

/// <summary>
/// One volume (docs/ARCHITECTURE.md "Volumes and the file explorer"): what it is, where its files are, how big it is, and who uses it (the app it belongs to, the apps
/// that keep a data folder or a further folder there, the containers that mount it now), with what can be done: its files, give it to an app, copy it, test, change and
/// remove a volume of MatOS.
/// </summary>
public class DetailsModel : PageModel
{
    private readonly VolumeService _volumes;

    public DetailsModel(VolumeService volumes)
    {
        _volumes = volumes;
    }

    [BindProperty(SupportsGet = true)]
    public string? Name { get; set; }

    /// <summary>The computer of the volume (<c>?node=</c>, docs/ARCHITECTURE.md "Nodes"); null is this machine.</summary>
    [BindProperty(SupportsGet = true)]
    public long? Node { get; set; }

    /// <summary>A link with the computer of the volume.</summary>
    public string WithNode(string path) => MatOS.Web.Support.NodeQuery.With(path, Node);

    public VolumeView Volume { get; private set; } = null!;

    /// <summary>The apps that chose the volume (a data folder or a further folder).</summary>
    public List<VolumeUse> Uses { get; private set; } = [];

    /// <summary>A volume of MatOS that nothing uses and no app has chosen.</summary>
    public bool Removable => Volume.Ours && !Volume.InUse && Uses.Count == 0;

    /// <summary>The volume can be given to an app as it is (MatOS's own, or one no app owns); another app's volume is copied first.</summary>
    public bool Assignable { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (!await _volumes.IsAvailableAsync(ct))
        {
            StatusMessage = "Volumes cannot be used right now: MatDock does not answer or is not up to date.";
            IsError = true;
            return RedirectToPage("/Volumes/Index", new { node = Node });
        }

        if (await _volumes.NodeProblemAsync(Node, ct) is { } offline)
        {
            StatusMessage = offline;
            IsError = true;
            return RedirectToPage("/Volumes/Index", new { node = Node });
        }

        if (!VolumePaths.IsVolumeName(Name) || await _volumes.GetAsync(Name!, size: true, ct, Node) is not { } volume)
        {
            return NotFound();
        }

        Volume = volume;
        Uses = (await _volumes.ChoicesByVolumeAsync(ct, Node)).GetValueOrDefault(volume.Name) ?? [];
        Assignable = _volumes.CanChoose(volume);
        return Page();
    }

    public async Task<IActionResult> OnPostTestAsync()
    {
        if (!VolumePaths.IsVolumeName(Name))
        {
            return NotFound();
        }

        var (ok, message) = await _volumes.NodeProblemAsync(Node, HttpContext.RequestAborted) is { } offline ? (false, offline) : await _volumes.TestAsync(Name!, HttpContext.RequestAborted, Node);
        StatusMessage = ok ? message : $"It does not work: {message}";
        IsError = !ok;
        return RedirectToPage(new { name = Name, node = Node });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!VolumePaths.IsVolumeName(Name))
        {
            return NotFound();
        }

        if ((await _volumes.NodeProblemAsync(Node, HttpContext.RequestAborted) ?? await _volumes.DeleteAsync(Name!, HttpContext.RequestAborted, Node)) is { } problem)
        {
            StatusMessage = $"{Name} was not removed: {problem}";
            IsError = true;
            return RedirectToPage(new { name = Name, node = Node });
        }

        this.Audit("volume.delete", Name);
        StatusMessage = $"{Name} was removed.";
        return RedirectToPage("/Volumes/Index", new { node = Node });
    }
}
