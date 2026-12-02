using MatOS.Core.Builder;
using MatOS.Core.Entities;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Builder;

/// <summary>
/// What will be installed, before it is: the app, its image and its companions, where its data and source go, what it uses, what was checked of it, the values of its
/// options, and the catalog entry MatOS wrote.
/// </summary>
public class ReviewModel : PageModel
{
    private readonly BuilderService _builder;

    public ReviewModel(BuilderService builder)
    {
        _builder = builder;
    }

    public BuiltApp App { get; private set; } = default!;

    public BuilderManifest Manifest { get; private set; } = default!;

    public string Entry { get; private set; } = string.Empty;

    public IReadOnlyList<BuildCheck> Checks { get; private set; } = [];

    /// <summary>The values of the options, by key (empty: the default, or generated for a secret).</summary>
    [BindProperty]
    public Dictionary<string, string?> Options { get; set; } = new();

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public async Task<IActionResult> OnGetAsync(long id)
    {
        var ct = HttpContext.RequestAborted;
        if (await _builder.GetAsync(id, ct) is not { } app || BuilderManifest.FromJson(app.ManifestJson) is not { } manifest || _builder.RenderEntry(app) is not { } entry)
        {
            return NotFound();
        }

        if (await _builder.InstalledOfAsync(app, ct) is { } installed)
        {
            return Redirect($"/Apps/Details?id={installed.Id}");
        }

        BuilderLocks.FromJson(app.LocksJson).Apply(manifest);
        App = app;
        Manifest = manifest;
        Entry = entry;
        Checks = BuildCheck.FromJson(app.Versions.FirstOrDefault(v => v.Number == app.CurrentVersion)?.ChecksJson);
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(long id)
    {
        var outcome = await _builder.InstallAsync(id, HttpContext.RequestAborted, Options);
        if (outcome.Error is not null)
        {
            StatusMessage = outcome.Error;
            IsError = true;
            return RedirectToPage(new { id });
        }

        return RedirectToPage("/Jobs/Details", new { id = outcome.JobId });
    }
}
