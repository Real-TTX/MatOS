using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// Every backup in one list (docs/ARCHITECTURE.md "Backup tasks"): the toolbar (search, the filters app or volume, task and status, sort), the table with
/// Restore, Download and Delete, the pager. The tasks are on /Backups.
/// </summary>
public class HistoryModel : PageModel
{
    private const int PageSize = 15;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] BackupSorts = ["created", "size", "subject"];

    private readonly MatOSDbContext _db;
    private readonly BackupHub _backups;
    private readonly CatalogService _catalog;

    public HistoryModel(MatOSDbContext db, BackupHub backups, CatalogService catalog)
    {
        _db = db;
        _backups = backups;
        _catalog = catalog;
    }

    public ListView<BackupItem> History { get; private set; } = null!;

    public Dictionary<string, string> AppNames { get; private set; } = new();

    public long TotalSize { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    public TabBarModel Tabs => IndexModel.TabsFor("history");

    public string? IconOf(string catalogId) => _catalog.IconOf(catalogId);

    public string AppNameOf(string slug) => AppNames.GetValueOrDefault(slug, slug);

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        AppNames = await _db.InstalledApps.AsNoTracking().ToDictionaryAsync(a => a.Slug, a => a.Name, ct);
        var all = await _backups.ListAsync(ct);
        var q = ListQuery.Text(Request, "q");
        var subject = ListQuery.Text(Request, "of");
        var plan = ListQuery.Text(Request, "plan");
        var statusText = ListQuery.Text(Request, "status");
        var sort = ListQuery.Text(Request, "sort") is { } s && BackupSorts.Contains(s) ? s : "created";
        var descending = ListQuery.Descending(Request, defaultDescending: sort != "subject");

        IEnumerable<BackupItem> query = all;
        if (subject is not null)
        {
            query = query.Where(b => BackupTasks.SubjectKey(b) == subject);
        }

        if (plan is not null)
        {
            query = query.Where(b => (b.PlanName ?? "") == (plan == "-" ? "" : plan));
        }

        if (Enum.TryParse<BackupStatus>(statusText, out var status))
        {
            query = query.Where(b => b.Status == status);
        }
        else
        {
            statusText = null;
        }

        if (q is not null)
        {
            query = query.Where(b => b.Subject.Contains(q, Ic) || (b.Note?.Contains(q, Ic) ?? false) || (b.PlanName?.Contains(q, Ic) ?? false));
        }

        var filtered = query.ToList();
        TotalSize = filtered.Where(b => b.Status == BackupStatus.Succeeded).Sum(b => b.SizeBytes);

        Func<BackupItem, object> key = sort switch
        {
            "size" => b => b.SizeBytes,
            "subject" => b => b.Subject.ToLowerInvariant(),
            _ => b => b.CreatedUtc,
        };
        var list = (descending ? filtered.OrderByDescending(key) : filtered.OrderBy(key)).ThenByDescending(b => b.CreatedUtc).ToList();

        var planNames = all.Select(b => b.PlanName).Distinct().OrderBy(n => n ?? "").ToList();
        var toolbar = new ToolbarModel
        {
            Id = "backups",
            Action = "/Backups/History",
            Label = "Backups",
            Search = q,
            SearchPlaceholder = "Search backups",
            SearchField = true,
            Filters =
            [
                new FilterField("of", "App or volume", all.Select(b => (Key: BackupTasks.SubjectKey(b), Label: b.IsVolume ? $"Volume {b.Volume}" : AppNameOf(b.AppSlug)))
                    .DistinctBy(x => x.Key).OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).Select(x => new FilterOption(x.Key, x.Label)).ToList(), subject),
                new FilterField("plan", "Task", planNames.Select(n => new FilterOption(n ?? "-", n ?? "By hand")).ToList(), plan),
                new FilterField("status", "Status", Enum.GetValues<BackupStatus>().Select(k => new FilterOption(k.ToString(), k.ToString())).ToList(), statusText),
            ],
            SortOptions = [new("created", "Created"), new("size", "Size"), new("subject", "App or volume")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "created",
            DefaultDescending = true,
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "backup" : "backups",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        History = new ListView<BackupItem> { Items = items, Toolbar = toolbar, Pager = pager };
    }

    /// <summary>The key of the filter "App or volume": <c>app:&lt;slug&gt;</c> or <c>volume:&lt;name&gt;</c>.</summary>
    public static string SubjectKey(BackupItem b) => BackupTasks.SubjectKey(b);

    public async Task<IActionResult> OnPostDeleteAsync(string id, string? returnUrl)
    {
        await _backups.DeleteAsync(id, HttpContext.RequestAborted);
        StatusMessage = "The backup was deleted.";
        return Url.IsLocalUrl(returnUrl) ? LocalRedirect(returnUrl) : RedirectToPage();
    }

    /// <summary>Streams a backup as a tar file, so it can be copied off the host.</summary>
    public async Task<IActionResult> OnGetDownloadAsync(string id)
    {
        var download = await _backups.OpenDownloadAsync(id, HttpContext.RequestAborted);
        if (download is null)
        {
            return NotFound();
        }

        Response.ContentType = "application/x-tar";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{download.FileName}\"";
        await download.WriteToAsync(Response.Body, HttpContext.RequestAborted);
        return new EmptyResult();
    }
}
