using MatOS.Core.Apps;
using MatOS.Core.Entities;
using MatOS.Core.Networks;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Settings;

/// <summary>A network of the list: its Docker name, what it is (<c>all</c>, <c>group</c>, <c>own</c>), its words, the group, its apps and its subnet.</summary>
public sealed record NetworkRow(string Network, string Kind, string Label, NetworkGroup? Group, IReadOnlyList<InstalledApp> Members, string? Subnet, bool Exists)
{
    public string KindLabel => Kind switch
    {
        "all" => "Default",
        "group" => "Group",
        _ => "Only the system",
    };
}

/// <summary>An app on this machine and the apps it reaches directly (the table "Who sees whom").</summary>
public sealed record SeesRow(InstalledApp App, IReadOnlyList<InstalledApp> Sees);

/// <summary>
/// Settings, Networks (docs/ARCHITECTURE.md "Networks"): the network of all apps, the groups and the own networks of apps, each with its apps and its subnet; groups
/// are made and changed on <c>/Settings/NetworkEdit</c>. Below the list, who sees whom: every app on this machine with the apps it reaches directly.
/// </summary>
public class NetworksModel : PageModel
{
    private const int PageSize = 20;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] Sorts = ["name", "kind", "members"];

    private readonly NetworkService _networks;
    private readonly AppService _apps;

    public NetworksModel(NetworkService networks, AppService apps)
    {
        _networks = networks;
        _apps = apps;
    }

    public ListView<NetworkRow>? List { get; private set; }

    /// <summary>Who sees whom: the apps on this machine, each with the apps it reaches directly.</summary>
    public List<SeesRow> Sees { get; private set; } = [];

    /// <summary>The apps with networks of their own choice that are not deployed on them (read from their stacks): the list shows what is planned, not what runs.</summary>
    public List<InstalledApp> NotApplied { get; private set; } = [];

    /// <summary>Why networks cannot be made now (MatDock missing, not answering or too old), or null.</summary>
    public string? Unavailable { get; private set; }

    /// <summary>MatDock answered, but not with the list (the reason).</summary>
    public string? Problem { get; private set; }

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Unavailable = await _networks.UnavailableAsync(ct);
        var naming = _networks.Naming;
        var groups = await _networks.GroupsAsync(ct);
        var plan = await _networks.PlanAsync(ct);
        var apps = await _apps.ListAsync(ct);
        var local = apps.Where(a => a.NodeId is null).ToList();

        var known = new Dictionary<string, NetworkInfo>(StringComparer.Ordinal);
        if (Unavailable is null)
        {
            try
            {
                foreach (var info in await _networks.ListAsync(ct))
                {
                    known[info.Name] = info;
                }
            }
            catch (InvalidOperationException ex)
            {
                Problem = NetworkService.Reason(ex);
            }
        }

        IReadOnlyList<InstalledApp> MembersOf(string network) => plan.Members(network).Select(id => local.FirstOrDefault(a => a.Id == id)).OfType<InstalledApp>()
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var all = new List<NetworkRow>
        {
            new(naming.Shared, "all", "All apps", null, MembersOf(naming.Shared), known.GetValueOrDefault(naming.Shared)?.Subnet, true),
        };
        foreach (var group in groups)
        {
            var network = string.IsNullOrEmpty(group.Network) ? naming.Group(group.Id) : group.Network;
            all.Add(new NetworkRow(network, "group", group.Name, group, MembersOf(network), known.GetValueOrDefault(network)?.Subnet ?? group.Subnet,
                Unavailable is not null || Problem is not null || known.ContainsKey(network)));
        }

        foreach (var network in plan.Networks.Where(naming.IsOwn).Union(known.Keys.Where(n => naming.IsOwn(n) && known[n].Ours), StringComparer.Ordinal))
        {
            all.Add(new NetworkRow(network, "own", NetworkService.LabelOf(network, naming, groups, apps), null, MembersOf(network), known.GetValueOrDefault(network)?.Subnet,
                Unavailable is not null || Problem is not null || known.ContainsKey(network)));
        }

        var q = ListQuery.Text(Request, "q");
        var kind = ListQuery.Text(Request, "kind") is { } k && k is "all" or "group" or "own" ? k : null;
        var sort = ListQuery.Text(Request, "sort") is { } s && Sorts.Contains(s) ? s : "name";
        var descending = ListQuery.Descending(Request, defaultDescending: false);

        IEnumerable<NetworkRow> query = all;
        if (kind is not null)
        {
            query = query.Where(r => r.Kind == kind);
        }

        if (q is not null)
        {
            query = query.Where(r => r.Label.Contains(q, Ic) || r.Network.Contains(q, Ic) || r.Members.Any(m => m.Name.Contains(q, Ic)) || (r.Subnet?.Contains(q, Ic) ?? false));
        }

        // The network of all apps first, then by the order asked for.
        Func<NetworkRow, object> key = sort switch
        {
            "kind" => r => r.KindLabel,
            "members" => r => r.Members.Count,
            _ => r => r.Label.ToLowerInvariant(),
        };
        var ordered = descending ? query.OrderBy(r => r.Kind == "all" ? 0 : 1).ThenByDescending(key) : query.OrderBy(r => r.Kind == "all" ? 0 : 1).ThenBy(key);
        var list = ordered.ThenBy(r => r.Network, StringComparer.Ordinal).ToList();

        var toolbar = new ToolbarModel
        {
            Id = "networks",
            Action = "/Settings/Networks",
            Label = "Networks",
            Search = q,
            SearchPlaceholder = "Search networks and apps",
            SearchField = true,
            Filters =
            [
                new FilterField("kind", "Kind", [new FilterOption("all", "All apps"), new FilterOption("group", "Groups"), new FilterOption("own", "Only the system")], kind),
            ],
            SortOptions = [new("name", "Name"), new("kind", "Kind"), new("members", "Apps")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "name",
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "network" : "networks",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<NetworkRow> { Items = items, Toolbar = toolbar, Pager = pager };

        Sees = local.Where(a => a.Lifecycle != AppLifecycle.Removing)
            .OrderBy(a => a.IsCore ? 0 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(a => new SeesRow(a, plan.Reaches(a.Id).Select(r => local.FirstOrDefault(o => o.Id == r.App)).OfType<InstalledApp>()
                .OrderBy(o => o.Name, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();

        // Only the apps the plan puts on more than All apps are read (one call to the engine each, never in parallel): those are the ones that could look isolated
        // here while they still are on All apps (a choice that was never applied).
        foreach (var app in local.Where(a => a.Lifecycle == AppLifecycle.Installed && !plan.IsDefault(a.Id)).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            if (await _apps.DeployedNetworksAsync(app, plan.Of(app.Id), ct) is { } deployed && !deployed.SetEquals(plan.Of(app.Id)))
            {
                NotApplied.Add(app);
            }
        }
    }
}
