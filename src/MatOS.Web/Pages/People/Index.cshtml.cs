using MatOS.Core.Integrations;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.People;

/// <summary>
/// The people of MatIdentity (MatDesign docs/ACCESS.md): who they are, their groups, the apps they may use, their role and state. MatOS keeps no people of its own here;
/// it reads and writes MatIdentity through SCIM. A list with its toolbar (search, the filters Group, App, Status and Role, sort) and pager; the name opens the person.
/// Without MatIdentity the page says what is missing.
/// </summary>
public class IndexModel : PageModel
{
    /// <summary>The value of the filter Group for the people in no group.</summary>
    public const string NoGroup = "-";

    private const int PageSize = 20;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] SortKeys = ["name", "username", "status", "groups", "added"];

    private readonly MatIdentityPeople _people;

    public IndexModel(MatIdentityPeople people)
    {
        _people = people;
    }

    public bool Available { get; private set; }

    /// <summary>What MatIdentity answered when it could not be read.</summary>
    public string? Problem { get; private set; }

    public ListView<IdentityPerson> List { get; private set; } = default!;

    /// <summary>The names of the apps by client id (for the counts and the filter).</summary>
    public IReadOnlyDictionary<string, string> AppNames { get; private set; } = new Dictionary<string, string>();

    /// <summary>The client ids of the apps people sign in to: the apps of a person are counted as on their page (<see cref="PeopleView.OwnApps"/>).</summary>
    public IReadOnlySet<string> SignInApps { get; private set; } = new HashSet<string>();

    public TabBarModel Tabs => PeopleTabs.For("people");

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Available = await _people.IsAvailableAsync(ct);
        IReadOnlyList<IdentityPerson> all = [];
        IReadOnlyList<IdentityGroup> groups = [];
        if (Available)
        {
            try
            {
                all = await _people.PeopleAsync(ct);
                groups = [.. (await _people.GroupsAsync(ct)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
                var apps = await _people.AppsAsync(ct);
                AppNames = apps.ToDictionary(a => a.ClientId, a => a.Name, StringComparer.Ordinal);
                SignInApps = apps.Where(a => a.AllowSignIn).Select(a => a.ClientId).ToHashSet(StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                Problem = ex.Message;
            }
        }

        var q = ListQuery.Text(Request, "q");
        var group = ListQuery.Text(Request, "group") is { } g && (g == NoGroup || groups.Any(x => x.Id == g)) ? g : null;
        var app = ListQuery.Text(Request, "app") is { } a && AppNames.ContainsKey(a) ? a : null;
        var status = ListQuery.Text(Request, "status") is "active" or "disabled" or "unconfirmed" ? ListQuery.Text(Request, "status") : null;
        var role = ListQuery.Text(Request, "role") is "admin" or "person" ? ListQuery.Text(Request, "role") : null;
        var sort = ListQuery.Text(Request, "sort") is { } s && SortKeys.Contains(s) ? s : "name";
        var descending = ListQuery.Descending(Request, defaultDescending: sort is "groups" or "added");

        IEnumerable<IdentityPerson> query = all;
        if (q is not null)
        {
            query = query.Where(p => p.UserName.Contains(q, Ic) || p.DisplayName.Contains(q, Ic) || (p.Email?.Contains(q, Ic) ?? false) || p.Groups.Any(x => x.Name.Contains(q, Ic)));
        }

        if (group is not null)
        {
            query = group == NoGroup ? query.Where(p => p.Groups.Count == 0) : query.Where(p => p.Groups.Any(x => x.Id == group));
        }

        if (app is not null)
        {
            query = query.Where(p => p.Access.Any(x => x.App == app));
        }

        query = status switch
        {
            "active" => query.Where(p => p.Active),
            "disabled" => query.Where(p => !p.Active),
            "unconfirmed" => query.Where(p => p.EmailVerified == false && !string.IsNullOrEmpty(p.Email)),
            _ => query,
        };

        query = role switch
        {
            "admin" => query.Where(p => p.Administrator),
            "person" => query.Where(p => !p.Administrator),
            _ => query,
        };

        var byName = StringComparer.OrdinalIgnoreCase;
        query = sort switch
        {
            "username" => descending ? query.OrderByDescending(p => p.UserName, byName) : query.OrderBy(p => p.UserName, byName),
            "status" => (descending ? query.OrderByDescending(Rank) : query.OrderBy(Rank)).ThenBy(p => p.DisplayName, byName),
            "groups" => (descending ? query.OrderByDescending(p => p.Groups.Count) : query.OrderBy(p => p.Groups.Count)).ThenBy(p => p.DisplayName, byName),
            "added" => (descending ? query.OrderByDescending(p => p.Created ?? DateTime.MinValue) : query.OrderBy(p => p.Created ?? DateTime.MinValue)).ThenBy(p => p.DisplayName, byName),
            _ => descending ? query.OrderByDescending(p => p.DisplayName, byName) : query.OrderBy(p => p.DisplayName, byName),
        };

        var list = query.ToList();
        var toolbar = new ToolbarModel
        {
            Id = "people",
            Action = "/People",
            Label = "People",
            Search = q,
            SearchPlaceholder = "Search people and groups",
            SearchField = true,
            Filters =
            [
                new FilterField("group", "Group", [.. groups.Select(x => new FilterOption(x.Id, x.Name)), new FilterOption(NoGroup, "No group")], group),
                new FilterField("app", "App", [.. AppNames.OrderBy(x => x.Value, StringComparer.OrdinalIgnoreCase).Select(x => new FilterOption(x.Key, x.Value))], app),
                new FilterField("status", "Status", [new("active", "Active"), new("disabled", "Disabled"), new("unconfirmed", "E-mail not confirmed")], status),
                new FilterField("role", "Role", [new("admin", "Administrator"), new("person", "Person")], role),
            ],
            SortOptions = [new("name", "Name"), new("username", "User name"), new("status", "Status"), new("groups", "Groups"), new("added", "Added")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "name",
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "person" : "people",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<IdentityPerson> { Items = items, Toolbar = toolbar, Pager = pager };
    }

    /// <summary>The order of the states: active first, then an address to confirm, then disabled.</summary>
    private static int Rank(IdentityPerson person) => !person.Active ? 2 : person.EmailVerified == false ? 1 : 0;
}

/// <summary>The tabs of the People area: the people and the groups of MatIdentity, and MatOS's own accounts.</summary>
public static class PeopleTabs
{
    public static TabBarModel For(string active) => new()
    {
        Tabs =
        [
            new TabItem { Title = "People", Href = "/People", Icon = "users", Active = active == "people" },
            new TabItem { Title = "Groups", Href = "/People/Groups", Icon = "layers", Active = active == "groups" },
            new TabItem { Title = "MatOS accounts", Href = "/Users", Icon = "key", Active = active == "accounts" },
        ],
    };
}
