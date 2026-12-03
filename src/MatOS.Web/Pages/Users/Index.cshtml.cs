using MatOS.Core.Entities;
using MatOS.Core.Users;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Users;

/// <summary>
/// MatOS's own accounts (a tab of People): the local administrator, the way in when MatIdentity is down, and the accounts of the people who signed in to MatOS through
/// MatIdentity (linked to their person, <see cref="User.ExternalSubject"/>). A list with its toolbar and pager; an account opens its form (with Delete, LIST-08).
/// </summary>
public class IndexModel : PageModel
{
    private const int PageSize = 15;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] SortKeys = ["username", "name", "role", "login"];

    private readonly UserService _userService;

    public IndexModel(UserService userService)
    {
        _userService = userService;
    }

    public ListView<User> List { get; private set; } = default!;

    public async Task OnGetAsync()
    {
        var all = await _userService.GetAllAsync(HttpContext.RequestAborted);
        var q = ListQuery.Text(Request, "q");
        var role = ListQuery.Text(Request, "role");
        var signsIn = ListQuery.Text(Request, "signin") is "local" or "identity" ? ListQuery.Text(Request, "signin") : null;
        var sort = ListQuery.Text(Request, "sort") is { } s && SortKeys.Contains(s) ? s : "username";
        var descending = ListQuery.Descending(Request, defaultDescending: sort == "login");

        IEnumerable<User> query = all;
        if (Enum.TryParse<UserRole>(role, out var roleValue) && roleValue is UserRole.Admin or UserRole.User)
        {
            query = query.Where(u => u.Role == roleValue);
        }
        else
        {
            role = null;
        }

        if (signsIn is not null)
        {
            query = query.Where(u => string.IsNullOrEmpty(u.ExternalSubject) == (signsIn == "local"));
        }

        if (q is not null)
        {
            query = query.Where(u => u.Username.Contains(q, Ic) || u.DisplayName.Contains(q, Ic));
        }

        query = sort switch
        {
            "name" => Order(query, u => u.DisplayName.ToLowerInvariant(), descending),
            "role" => Order(query, u => (int)u.Role, descending),
            "login" => Order(query, u => u.LastLoginAt ?? DateTime.MinValue, descending),
            _ => Order(query, u => u.Username.ToLowerInvariant(), descending),
        };

        var list = query.ToList();
        var toolbar = new ToolbarModel
        {
            Id = "users",
            Action = "/Users",
            Label = "MatOS accounts",
            Search = q,
            SearchPlaceholder = "Search accounts",
            SearchField = true,
            Filters =
            [
                new FilterField("role", "Role", [new(nameof(UserRole.Admin), "Administrator"), new(nameof(UserRole.User), "User")], role),
                new FilterField("signin", "Signs in", [new("local", "Local"), new("identity", "Through MatIdentity")], signsIn),
            ],
            SortOptions = [new("username", "Username"), new("name", "Display name"), new("role", "Role"), new("login", "Last sign-in")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "username",
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "account" : "accounts",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<User> { Items = items, Toolbar = toolbar, Pager = pager };
    }

    private static IEnumerable<User> Order<TKey>(IEnumerable<User> source, Func<User, TKey> key, bool descending)
        => descending ? source.OrderByDescending(key) : source.OrderBy(key);
}
