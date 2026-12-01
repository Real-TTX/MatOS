using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Sources;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Settings;

/// <summary>
/// Settings, Store (docs/ARCHITECTURE.md "App sources"): where the apps of the store come from. The built-in catalog and the own files in <c>/data/catalog</c>
/// are fixed rows (with Read the catalog again); then the app sources, the Git repositories the person added, each with its last fetch, its apps and its
/// problems; a row opens the source (<c>/Settings/Source</c>). Fetch all now queues a fetch of each.
/// </summary>
public class StoreModel : PageModel
{
    private readonly CatalogService _catalog;
    private readonly AppSourceService _sources;
    private readonly AppPaths _paths;

    public StoreModel(CatalogService catalog, AppSourceService sources, AppPaths paths)
    {
        _catalog = catalog;
        _sources = sources;
        _paths = paths;
    }

    public IReadOnlyList<AppSourceView> Sources { get; private set; } = [];

    /// <summary>The apps of the built-in catalog in the store (not the engines, not the App Builder's).</summary>
    public int BuiltInCount { get; private set; }

    /// <summary>The apps of the own files in <c>/data/catalog</c>.</summary>
    public int OwnCount { get; private set; }

    public string OwnFolder => _paths.CatalogPath;

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    public async Task OnGetAsync()
    {
        var all = _catalog.GetAll();
        BuiltInCount = all.Count(a => a.BuiltIn && !a.Core);
        OwnCount = all.Count(a => a.IsOwn);
        Sources = await _sources.ViewsAsync(HttpContext.RequestAborted);
    }

    /// <summary>Reads the catalog again: the own files added to <c>/data/catalog</c> and the files of the sources, without a restart.</summary>
    public IActionResult OnPostReload()
    {
        _catalog.Reload();
        StatusMessage = $"Catalog read again: {_catalog.GetAll().Count(a => !a.Core && !a.MadeHere)} apps.";
        return RedirectToPage();
    }

    /// <summary>Fetches every source that is on, each as a job.</summary>
    public async Task<IActionResult> OnPostFetchAllAsync()
    {
        var ct = HttpContext.RequestAborted;
        var queued = 0;
        foreach (var source in await _sources.ListAsync(ct))
        {
            if (await _sources.QueueFetchAsync(source.Id, ct) is not null)
            {
                queued++;
            }
        }

        StatusMessage = queued == 0 ? "No source is on: nothing to fetch." : $"Fetching {queued} {(queued == 1 ? "source" : "sources")}: the list shows when it is done.";
        return RedirectToPage();
    }

    /// <summary>The words and the pill of a source's state in the list.</summary>
    public static (string Text, string Pill) StateOf(AppSourceView view)
    {
        var source = view.Source;
        if (!source.Enabled)
        {
            return ("Off", "mat-pill");
        }

        if (view.Fetching)
        {
            return ("Fetching", "mat-pill mat-pill--busy");
        }

        if (source.FetchError is not null)
        {
            return ("Error", "mat-pill mat-pill--error");
        }

        if (source.LastSuccessDate is null)
        {
            return ("Not fetched", "mat-pill mat-pill--warn");
        }

        return view.Report is { Problems.Count: > 0 } ? ("Problems", "mat-pill mat-pill--warn") : ("Up to date", "mat-pill mat-pill--ok");
    }

    /// <summary>The line under a source's name: how many apps, when it was fetched.</summary>
    public static string LineOf(AppSourceView view)
    {
        var apps = view.Apps.Count == 1 ? "1 app" : $"{view.Apps.Count} apps";
        var fetched = view.Source.LastFetchDate is { } when ? "fetched " + Support.Format.Ago(when) : "not fetched yet";
        return view.Source.Enabled ? $"{apps} · {fetched}" : $"off · {fetched}";
    }
}
