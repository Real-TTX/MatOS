using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using MatOS.Core.Volumes;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Volumes;

/// <summary>
/// The volumes (docs/ARCHITECTURE.md "Volumes and the file explorer"): those of the apps and MatOS's own (on this machine or a network share), with what they are,
/// who uses them and how big they are. Each opens in the file explorer; MatOS's own can be changed, tested and removed.
/// </summary>
public class IndexModel : PageModel
{
    private const int PageSize = 20;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] Sorts = ["name", "kind", "size", "app"];

    private readonly VolumeService _volumes;
    private readonly MatOS.Core.Nodes.NodeService _nodes;

    public IndexModel(VolumeService volumes, MatOS.Core.Nodes.NodeService nodes)
    {
        _volumes = volumes;
        _nodes = nodes;
    }

    /// <summary>The computer whose volumes the list shows (<c>?node=</c>, docs/ARCHITECTURE.md "Nodes"); null is this machine.</summary>
    [BindProperty(SupportsGet = true)]
    public long? Node { get; set; }

    /// <summary>The name of that computer in a sentence (<c>this machine</c> or the node's name).</summary>
    public string Here { get; private set; } = "this machine";

    /// <summary>A tab per computer when there are nodes; null otherwise.</summary>
    public TabBarModel? ComputerTabs { get; private set; }

    /// <summary>A link with the computer of this page.</summary>
    public string WithNode(string path) => MatOS.Web.Support.NodeQuery.With(path, Node);

    /// <summary>
    /// The computer of the page: a node MatDock knows (another number is this machine), the tabs of the computers, and why a node cannot be asked now.
    /// </summary>
    private async Task<string?> ComputerAsync(CancellationToken ct)
    {
        var computers = FileGroups.Computers(await _nodes.ChoicesAsync(ct), Node);
        Node = computers.FirstOrDefault(c => c.Current)?.Node;
        Here = VolumeView.Computer(Node is null ? null : computers.First(c => c.Current).Name);
        ComputerTabs = MatOS.Web.Support.NodeQuery.Tabs(computers, "/Volumes");
        return await _volumes.NodeProblemAsync(Node, ct);
    }

    public ListView<VolumeView>? List { get; private set; }

    /// <summary>Which app put what on which volume (a chosen data folder, an extra mount): by the name of the volume.</summary>
    public Dictionary<string, List<VolumeUse>> Uses { get; private set; } = new(StringComparer.Ordinal);

    /// <summary>A volume of MatOS that nothing uses and no app has chosen: it may be removed (also several at once).</summary>
    public bool Removable(VolumeView v) => v.Ours && !v.InUse && !Uses.ContainsKey(v.Name);

    /// <summary>Whether anything uses the volume: a container, an app that owns it or chose it.</summary>
    public bool Used(VolumeView v) => v.InUse || v.Owner is not null || Uses.ContainsKey(v.Name);

    /// <summary>Volumes cannot be used now: MatDock does not answer, or it is older than the volumes of its API.</summary>
    public bool Unavailable { get; private set; }

    /// <summary>MatDock answered, but not with the list (the reason).</summary>
    public string? Problem { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Unavailable = !await _volumes.IsAvailableAsync(ct);
        var belongs = ListQuery.Text(Request, "belongs");
        List<VolumeView> all = [];
        if (!Unavailable && await ComputerAsync(ct) is { } offline)
        {
            Problem = offline;
        }
        else if (!Unavailable)
        {
            try
            {
                // Those of MatOS and its apps; "Everything on this machine" lists the others of the host too.
                all = await _volumes.ListAsync(sizes: true, ct, all: belongs == "host", Node);
                Uses = await _volumes.ChoicesByVolumeAsync(ct, Node);
            }
            catch (InvalidOperationException ex)
            {
                Problem = VolumeService.Reason(ex);
            }
        }

        var q = ListQuery.Text(Request, "q");
        var kindText = ListQuery.Text(Request, "kind");
        var sort = ListQuery.Text(Request, "sort") is { } s && Sorts.Contains(s) ? s : "name";
        var descending = ListQuery.Descending(Request, defaultDescending: sort == "size");

        IEnumerable<VolumeView> query = all;
        if (Enum.TryParse<VolumeKind>(kindText, out var kind))
        {
            query = query.Where(v => v.Kind == kind);
        }
        else
        {
            kindText = null;
        }

        query = belongs switch
        {
            "own" => query.Where(v => v.Ours),
            "apps" => query.Where(v => v.Owner is not null),
            _ => query,
        };
        if (belongs is not ("own" or "apps" or "host"))
        {
            belongs = null;
        }

        var use = ListQuery.Text(Request, "use");
        query = use switch
        {
            "used" => query.Where(Used),
            "unused" => query.Where(v => !Used(v)),
            _ => query,
        };
        if (use is not ("used" or "unused"))
        {
            use = null;
        }

        if (q is not null)
        {
            query = query.Where(v => v.Name.Contains(q, Ic) || (v.Description?.Contains(q, Ic) ?? false) || (v.Owner?.Name.Contains(q, Ic) ?? false)
                || v.Users.Any(u => u.Contains(q, Ic)) || v.Address.Contains(q, Ic) || (Uses.TryGetValue(v.Name, out var uses) && uses.Any(u => u.App.Name.Contains(q, Ic))));
        }

        Func<VolumeView, object> key = sort switch
        {
            "kind" => v => v.KindLabel,
            "size" => v => v.SizeBytes ?? -1,
            "app" => v => (v.Owner?.Name ?? v.Users.FirstOrDefault() ?? "~").ToLowerInvariant(),
            _ => v => v.Name.ToLowerInvariant(),
        };
        var list = (descending ? query.OrderByDescending(key) : query.OrderBy(key)).ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToList();

        var toolbar = new ToolbarModel
        {
            Id = "volumes",
            Action = "/Volumes",
            Keep = new Dictionary<string, string?> { ["node"] = Node?.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            Label = "Volumes",
            Search = q,
            SearchPlaceholder = "Search volumes",
            SearchField = true,
            Filters =
            [
                new FilterField("kind", "Kind", all.Select(v => v.Kind).Distinct().Order()
                    .Select(k => new FilterOption(k.ToString(), VolumeView.LabelOf(k))).ToList(), kindText),
                new FilterField("belongs", "Belongs to", [new FilterOption("own", "MatOS (your own)"), new FilterOption("apps", "An app"), new FilterOption("host", $"Everything on {Here}")], belongs),
                new FilterField("use", "In use", [new FilterOption("used", "In use"), new FilterOption("unused", "Not used by anything")], use),
            ],
            SortOptions = [new("name", "Name"), new("kind", "Kind"), new("app", "App"), new("size", "Size")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "name",
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "volume" : "volumes",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<VolumeView> { Items = items, Toolbar = toolbar, Pager = pager };
    }

    /// <summary>
    /// Removes several volumes of MatOS at once (the selection of the list): only those nothing uses and no app has chosen; a share loses only the connection. The
    /// others are named in the answer. Confirmed on the page first (data-confirm).
    /// </summary>
    public async Task<IActionResult> OnPostRemoveAsync(List<string> names)
    {
        var ct = HttpContext.RequestAborted;
        var removed = new List<string>();
        var problems = new List<string>();
        foreach (var name in names.Where(VolumePaths.IsVolumeName).Distinct(StringComparer.Ordinal))
        {
            if ((await ComputerAsync(ct) ?? await _volumes.DeleteAsync(name, ct, Node)) is { } problem)
            {
                problems.Add($"{name}: {problem}");
                this.AuditFailed("volume.delete", name, problem);
            }
            else
            {
                removed.Add(name);
                this.Audit("volume.delete", name);
            }
        }

        StatusMessage = (removed.Count == 0 ? "Nothing was removed." : removed.Count == 1 ? $"{removed[0]} was removed." : $"{removed.Count} volumes were removed.")
                        + (problems.Count == 0 ? string.Empty : " " + string.Join(" ", problems));
        IsError = problems.Count > 0;
        return RedirectToPage(new { node = Node });
    }

    /// <summary>Tests a volume from the list: mounted in a helper, listed and written to.</summary>
    public async Task<IActionResult> OnPostTestAsync(string name)
    {
        var (ok, message) = await ComputerAsync(HttpContext.RequestAborted) is { } offline ? (false, offline) : await _volumes.TestAsync(name, HttpContext.RequestAborted, Node);
        StatusMessage = ok ? $"{name}: {message}" : $"{name} does not work: {message}";
        IsError = !ok;
        return RedirectToPage(new { node = Node });
    }
}
