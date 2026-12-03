using MatOS.Core.Catalog;
using MatOS.Core.Entities;
using MatOS.Core.Notifications;
using MatOS.Web.Controls;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Notifications;

/// <summary>
/// The notification center as a page (docs/ARCHITECTURE.md "Notifications"): the notifications of the signed-in person, newest first, grouped by the app
/// that raised them, for a window of the home screen and the classic view (the bell of the home screen opens its own panel, js/os-notify.js). A row slides
/// (MatUi's sliding rows): to the right it is read or unread, to the left it is cleared. Open (marks it read and goes to its link), mark all or a group read,
/// clear one, a group or all, and a clear can be undone for a while.
/// </summary>
public class IndexModel : PageModel
{
    private const int PageSize = 25;

    private readonly NotificationHub _hub;
    private readonly CatalogService _catalog;

    public IndexModel(NotificationHub hub, CatalogService catalog)
    {
        _hub = hub;
        _catalog = catalog;
    }

    public ListView<Notification> List { get; private set; } = default!;

    /// <summary>The notifications of this page by their source, in the order of the newest of each.</summary>
    public IReadOnlyList<IGrouping<string, Notification>> Groups { get; private set; } = [];

    /// <summary>The icon of a source (MatOS's planet, an app's icon), by its slug.</summary>
    public IReadOnlyDictionary<string, string> Icons { get; private set; } = new Dictionary<string, string>();

    public int Unread { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    /// <summary>The token of the last clear (<see cref="NotificationRules.UndoToken"/>): the page offers to undo it.</summary>
    [TempData] public string? UndoToken { get; set; }

    /// <summary>What the undo says: "3 notifications cleared."</summary>
    [TempData] public string? UndoText { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var ct = HttpContext.RequestAborted;
        var all = await _hub.ListAsync(userId, ct: ct);
        Unread = all.Count(n => n.ReadAt is null);
        var q = ListQuery.Text(Request, "q");
        var show = ListQuery.Text(Request, "show") is ("unread" or "problems") and var s ? s : null;

        IEnumerable<Notification> query = all;
        if (q is not null)
        {
            query = query.Where(n => n.Title.Contains(q, StringComparison.OrdinalIgnoreCase) || (n.Text?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                                     || n.SourceName.Contains(q, StringComparison.OrdinalIgnoreCase));
        }

        query = show switch
        {
            "unread" => query.Where(n => n.ReadAt is null),
            "problems" => query.Where(n => n.Severity >= NotificationSeverity.Warning && n.ResolvedAt is null),
            _ => query,
        };
        var list = query.ToList();

        var toolbar = new ToolbarModel
        {
            Id = "notifications",
            Action = "/Notifications",
            Label = "Notifications",
            Search = q,
            SearchPlaceholder = "Search notifications",
            SearchField = true,
            Filters = [new FilterField("show", "Show", [new FilterOption("unread", "Unread"), new FilterOption("problems", "Open problems")], show)],
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "notification" : "notifications",
        };
        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<Notification> { Items = items, Toolbar = toolbar, Pager = pager };
        Groups = NotificationRules.ByGroup(items);
        Icons = await _hub.IconsAsync(_catalog, items, ct);
        return Page();
    }

    /// <summary>Opens a notification: it is read, and the page goes where it leads (back here without a link).</summary>
    public async Task<IActionResult> OnGetOpenAsync(long id)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var ct = HttpContext.RequestAborted;
        var row = (await _hub.ListAsync(userId, ct: ct)).FirstOrDefault(n => n.Id == id);
        await _hub.MarkReadAsync(userId, id, ct);
        return NotificationRules.SafeLink(row?.Link) is { } link ? Redirect(link) : RedirectToPage();
    }

    /// <summary>Marks one, the rows of a group as the page shows them (<paramref name="ids"/>: the search, the filter and the page leave the others alone) or all as read.</summary>
    public async Task<IActionResult> OnPostReadAsync(long? id, long[]? ids)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var shown = id is null && ids is { Length: > 0 } ? ids : null;
        var count = await _hub.MarkReadAsync(userId, id, HttpContext.RequestAborted, ids: shown);
        if (id is null)
        {
            StatusMessage = count == 0 ? "Everything was read already." : $"{count} marked as read.";
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostUnreadAsync(long id)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        await _hub.MarkUnreadAsync(userId, id, HttpContext.RequestAborted);
        return RedirectToPage();
    }

    /// <summary>
    /// Clears one, the rows of a group as the page shows them (<paramref name="ids"/>; <paramref name="source"/> names the group for the audit log) or all; the
    /// page then offers Undo instead of asking first. The undo is the small token of the clear, never a list of ids (TempData is a cookie).
    /// </summary>
    public async Task<IActionResult> OnPostClearAsync(long? id, long[]? ids, string? source)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var shown = id is null && ids is { Length: > 0 } ? ids : null;
        var cleared = await _hub.ClearAsync(userId, id, HttpContext.RequestAborted, ids: shown);
        if (cleared.Count == 0)
        {
            StatusMessage = "There was nothing to clear.";
            return RedirectToPage();
        }

        if (id is null)
        {
            this.Audit("notifications.clear", shown is null ? "all" : NotificationRules.GroupOf(source) ?? "a group", $"{cleared.Count} cleared");
        }

        UndoToken = cleared.Undo;
        UndoText = cleared.Count == 1 ? "1 notification cleared." : $"{cleared.Count} notifications cleared.";
        return RedirectToPage();
    }

    /// <summary>The undo of the last clear (<see cref="NotificationHub.RestoreAsync"/>).</summary>
    public async Task<IActionResult> OnPostRestoreAsync(string? undo)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var count = await _hub.RestoreAsync(userId, undo, HttpContext.RequestAborted);
        StatusMessage = count == 0 ? "Too late to undo: those stay cleared." : count == 1 ? "1 notification is back." : $"{count} notifications are back.";
        IsError = count == 0;
        return RedirectToPage();
    }

    /// <summary>The icon and the tile of a severity.</summary>
    public static (string Icon, string Tone, string Word) Look(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Error => ("x-circle", "error", "Error"),
        NotificationSeverity.Warning => ("alert", "warn", "Warning"),
        NotificationSeverity.Success => ("check-circle", "ok", "Done"),
        _ => ("info", "info", "Info"),
    };
}
