using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Volumes;

/// <summary>The old address of the file explorer (<c>/Volumes/Files?volume=&amp;path=</c>): it leads to the file manager (<c>/Files</c>) at the same place.</summary>
public class FilesModel : PageModel
{
    public IActionResult OnGet(string? volume, string? path)
        => VolumePaths.IsVolumeName(volume)
            ? Redirect("/Files?volume=" + Uri.EscapeDataString(volume!) + (VolumePaths.Normalize(path) is { Length: > 0 } p ? "&path=" + Uri.EscapeDataString(p) : string.Empty))
            : Redirect("/Files");
}
