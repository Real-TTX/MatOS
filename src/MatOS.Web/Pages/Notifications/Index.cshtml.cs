using MatOS.Core.Entities;
using MatOS.Core.Notifications;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Notifications;

/// <summary>
/// The notification center (docs/ARCHITECTURE.md "Notifications"): the notifications of the signed-in person, the newest first, opened from the bell of the
/// home screen in a window. Read and unread, open (marks it read and goes to its link), mark all read, clear one or all.
/// </summary>
public class IndexModel : PageModel
{
    private const int PageSize = 25;

    private readonly NotificationHub _hub;

    public IndexModel(NotificationHub hub)
    {
        _hub = hub;
    }

    public ListView<Notification> List { get; private set; } = default!;

    public int Unread { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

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

    public async Task<IActionResult> OnPostReadAsync(long? id)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var count = await _hub.MarkReadAsync(userId, id, HttpContext.RequestAborted);
        if (id is null)
        {
            StatusMessage = count == 0 ? "Everything was read already." : $"{count} marked as read.";
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostClearAsync(long? id)
    {
        if (User.GetUserId() is not { } userId)
        {
            return Forbid();
        }

        var count = await _hub.ClearAsync(userId, id, HttpContext.RequestAborted);
        StatusMessage = id is null ? (count == 0 ? "There was nothing to clear." : $"{count} cleared.") : "Cleared.";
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

    /// <summary>When it was raised, in words for the list: the time today, else the date.</summary>
    public static string When(DateTime utc, DateTime nowUtc)
    {
        var local = utc.ToLocalTime();
        return local.Date == nowUtc.ToLocalTime().Date ? local.ToString("HH:mm") : local.ToString("yyyy-MM-dd");
    }
}
