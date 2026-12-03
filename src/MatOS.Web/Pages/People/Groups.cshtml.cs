using MatOS.Core.Integrations;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.People;

/// <summary>The groups of MatIdentity: a group gives its apps (with a role, rights and quotas) to all its members. A list with its toolbar (search, sort) and pager.</summary>
public class GroupsModel : PageModel
{
    private const int PageSize = 20;
    private static readonly string[] SortKeys = ["name", "members", "apps"];

    private readonly MatIdentityPeople _people;

    public GroupsModel(MatIdentityPeople people)
    {
        _people = people;
    }

    public bool Available { get; private set; }

    public string? Problem { get; private set; }

    public ListView<IdentityGroup> List { get; private set; } = default!;

    public IReadOnlyDictionary<string, string> AppNames { get; private set; } = new Dictionary<string, string>();

    public TabBarModel Tabs => PeopleTabs.For("groups");

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Available = await _people.IsAvailableAsync(ct);
        IReadOnlyList<IdentityGroup> all = [];
        if (Available)
        {
            try
            {
                all = await _people.GroupsAsync(ct);
                AppNames = (await _people.AppsAsync(ct)).ToDictionary(a => a.ClientId, a => a.Name, StringComparer.Ordinal);
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
            {
                Problem = ex.Message;
            }
        }

        var q = ListQuery.Text(Request, "q");
        var sort = ListQuery.Text(Request, "sort") is { } s && SortKeys.Contains(s) ? s : "name";
        var descending = ListQuery.Descending(Request, defaultDescending: sort != "name");
        IEnumerable<IdentityGroup> query = all;
        if (q is not null)
        {
            query = query.Where(g => g.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || g.MemberNames.Values.Any(n => n.Contains(q, StringComparison.OrdinalIgnoreCase)));
        }

        var byName = StringComparer.OrdinalIgnoreCase;
        query = sort switch
        {
            "members" => descending ? query.OrderByDescending(g => g.Members.Count).ThenBy(g => g.Name, byName) : query.OrderBy(g => g.Members.Count).ThenBy(g => g.Name, byName),
            "apps" => descending ? query.OrderByDescending(g => g.Grants.Count).ThenBy(g => g.Name, byName) : query.OrderBy(g => g.Grants.Count).ThenBy(g => g.Name, byName),
            _ => descending ? query.OrderByDescending(g => g.Name, byName) : query.OrderBy(g => g.Name, byName),
        };

        var list = query.ToList();
        var toolbar = new ToolbarModel
        {
            Id = "groups",
            Action = "/People/Groups",
            Label = "Groups",
            Search = q,
            SearchPlaceholder = "Search groups and members",
            SearchField = true,
            SortOptions = [new("name", "Name"), new("members", "Members"), new("apps", "Apps")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "name",
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "group" : "groups",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<IdentityGroup> { Items = items, Toolbar = toolbar, Pager = pager };
    }
}
