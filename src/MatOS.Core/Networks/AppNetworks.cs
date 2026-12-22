using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace MatOS.Core.Networks;

/// <summary>
/// Which networks an app chose (docs/ARCHITECTURE.md "Networks"): <see cref="All"/> is the shared network of all apps (the default, today's network), <see cref="Own"/>
/// a network of its own that only the system joins, and <see cref="Groups"/> the ids of the groups it is in (<see cref="NetworkGroup"/>). Several at once are fine.
/// </summary>
public sealed record NetworkChoice(bool All, bool Own, IReadOnlyList<string> Groups)
{
    /// <summary>All apps, as every app was before the choice existed.</summary>
    public static NetworkChoice Default { get; } = new(true, false, []);

    /// <summary>Only <see cref="All"/>: the app is rendered as it always was.</summary>
    public bool IsDefault => All && !Own && Groups.Count == 0;

    /// <summary>Nothing ticked: refused by <see cref="AppNetworks.Validate"/>, read as <see cref="Default"/>.</summary>
    public bool IsEmpty => !All && !Own && Groups.Count == 0;

    public bool Equals(NetworkChoice? other)
        => other is not null && All == other.All && Own == other.Own && Groups.SequenceEqual(other.Groups, StringComparer.Ordinal);

    public override int GetHashCode() => HashCode.Combine(All, Own, string.Join(',', Groups));
}

/// <summary>A group of apps that see each other (Settings, Networks): its id (a slug), the name people read, its Docker network and the subnet it was made with.</summary>
public sealed class NetworkGroup
{
    /// <summary>The slug of the name (<c>media</c>): <c>g:media</c> in the choice of an app.</summary>
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>The Docker network: <c>&lt;ProjectPrefix&gt;-net-&lt;id&gt;</c>.</summary>
    public string Network { get; set; } = string.Empty;

    /// <summary>The subnet it was made with (from <c>MatOS__NetworkSubnets</c>, else what Docker chose); null when not known.</summary>
    public string? Subnet { get; set; }

    public DateTime CreatedAt { get; set; }
}

/// <summary>The networks section of <c>config/system.json</c>: the groups.</summary>
public sealed class NetworkSettings
{
    public List<NetworkGroup> Groups { get; set; } = new();
}

/// <summary>The names of the networks of an install: the shared one (<c>matos</c>, <c>mattiverse</c> on a renamed install), an app's own, a group's.</summary>
public sealed record NetworkNaming(string Prefix, string Shared)
{
    public string Own(string slug) => $"{Prefix}-own-{slug}";

    public string Group(string id) => $"{Prefix}-net-{id}";

    /// <summary>The own network of an app (<c>matos-own-…</c>).</summary>
    public bool IsOwn(string network) => network.StartsWith(Prefix + "-own-", StringComparison.Ordinal);

    /// <summary>The slug of the app whose own network this is, or null.</summary>
    public string? OwnerOf(string network) => IsOwn(network) ? network[(Prefix.Length + 5)..] : null;
}

/// <summary>
/// An app as the plan sees it: its choice, whether it runs on this machine (else on <see cref="Node"/>, MatDock's environment), whether it is a reverse proxy (it routes
/// every app with a page), whether it has a page.
/// </summary>
public sealed record NetworkMember(long Id, string Slug, string Name, NetworkChoice Choice, bool Local, bool Proxy, bool HasUi, bool System = false, long? Node = null);

/// <summary>
/// The networks of every app (<see cref="AppNetworks.Plan"/>): what its web service and its <c>shared</c> services join (<see cref="Apps"/>), what it chose itself
/// (<see cref="Chosen"/>), and the networks MatOS itself must be on (<see cref="Self"/>). An app on another node is on the networks of its choice on that node
/// (<see cref="NodeApps"/>: the app and its node): the same names, but networks of that node, which only its apps there share (no system part, not MatOS).
/// </summary>
public sealed record NetworkPlan(
    IReadOnlyDictionary<long, IReadOnlyList<string>> Apps,
    IReadOnlyDictionary<long, IReadOnlyList<string>> Chosen,
    IReadOnlyList<string> Self,
    string Shared,
    IReadOnlyDictionary<long, long>? NodeApps = null)
{
    private IReadOnlyDictionary<long, long> OnNodes => NodeApps ?? new Dictionary<long, long>();

    /// <summary>The node of an app, null for this machine (and for an app the plan does not know).</summary>
    public long? NodeOf(long id) => OnNodes.TryGetValue(id, out var node) ? node : null;

    /// <summary>The networks of an app (on its computer); the shared one for an app the plan does not know (it is being installed).</summary>
    public IReadOnlyList<string> Of(long id) => Apps.TryGetValue(id, out var list) ? list : [Shared];

    /// <summary>The app is on the shared network only: rendered exactly as before the choice existed.</summary>
    public bool IsDefault(long id) => Of(id) is [var only] && only == Shared;

    /// <summary>The networks the app joins for the apps that use it (the hub rule), not by its own choice.</summary>
    public IReadOnlyList<string> Joined(long id) => Of(id).Except(Chosen.GetValueOrDefault(id) ?? [], StringComparer.Ordinal).ToList();

    /// <summary>The apps on a network of a computer (null: this machine).</summary>
    public IReadOnlyList<long> Members(string network, long? node = null)
        => Apps.Where(a => NodeOf(a.Key) == node && a.Value.Contains(network, StringComparer.Ordinal)).Select(a => a.Key).ToList();

    /// <summary>The apps that share a network with this one (it reaches them directly and they it), each with the networks they share: only apps of its computer.</summary>
    public IReadOnlyList<(long App, IReadOnlyList<string> Through)> Reaches(long id)
    {
        var mine = Of(id);
        var node = NodeOf(id);
        return Apps.Where(a => a.Key != id && NodeOf(a.Key) == node)
            .Select(a => (a.Key, (IReadOnlyList<string>)a.Value.Intersect(mine, StringComparer.Ordinal).ToList()))
            .Where(a => a.Item2.Count > 0)
            .ToList();
    }

    /// <summary>Every network of the plan on this machine (the shared one first).</summary>
    public IReadOnlyList<string> Networks => Apps.Where(a => NodeOf(a.Key) is null).SelectMany(a => a.Value).Prepend(Shared).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The networks the apps of a node are on there (none when it has no apps).</summary>
    public IReadOnlyList<string> On(long node) => Apps.Where(a => NodeOf(a.Key) == node).SelectMany(a => a.Value).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>The nodes that have apps.</summary>
    public IReadOnlyList<long> Nodes => OnNodes.Values.Distinct().Order().ToList();

    /// <summary>Some app is on more than All apps: the system parts may have to follow when a binding comes or goes.</summary>
    public bool HasChoices => Networks.Count > 1;

    /// <summary>
    /// The apps among <paramref name="others"/> the plan puts on a network of this app other than the shared one: the app reaches them only there, so it needs them
    /// on it (a provider that could not follow the app's own network).
    /// </summary>
    public IReadOnlyList<long> NeededBy(long id, IEnumerable<long> others)
    {
        var mine = Of(id).Where(n => n != Shared).ToHashSet(StringComparer.Ordinal);
        var node = NodeOf(id);
        return others.Where(o => o != id && NodeOf(o) == node && Of(o).Any(mine.Contains)).Distinct().ToList();
    }
}

/// <summary>
/// The choice of networks of an app (docs/ARCHITECTURE.md "Networks"), pure: it is the hidden variable <see cref="Key"/> (<c>all</c>, <c>own</c>, <c>g:&lt;group&gt;</c>, separated by
/// commas; missing or empty is <c>all</c>, so every app installed before keeps exactly its networks), and the plan of the networks of every app with the hub rule: a provider
/// joins every network of every app on this machine that is bound to it, and a reverse proxy every network of every app with a page.
/// </summary>
public static partial class AppNetworks
{
    /// <summary>The variable that keeps the choice, with the app's other variables (only when it is not the default).</summary>
    public const string Key = "MATOS_NETWORKS";

    public const string AllToken = "all";
    public const string OwnToken = "own";
    public const string GroupPrefix = "g:";

    /// <summary>The most groups.</summary>
    public const int MaxGroups = 50;

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,22}[a-z0-9])?$")]
    private static partial Regex GroupIdRegex();

    /// <summary>A group id: lower-case letters, digits and dashes, at most 24 characters, no dash at either end.</summary>
    public static bool IsGroupId(string? id) => id is not null && GroupIdRegex().IsMatch(id);

    /// <summary>The id of a group from the name people give it (<c>Media &amp; TV</c> is <c>media-tv</c>); null when nothing of it is left.</summary>
    public static string? GroupIdFor(string? name)
    {
        var text = (name ?? string.Empty).Trim().ToLowerInvariant();
        var chars = new System.Text.StringBuilder();
        foreach (var c in text.Normalize(System.Text.NormalizationForm.FormD))
        {
            if (c is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                chars.Append(c);
            }
            else if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark && chars.Length > 0 && chars[^1] != '-')
            {
                chars.Append('-');
            }
        }

        var id = chars.ToString().Trim('-');
        if (id.Length > 24)
        {
            id = id[..24].TrimEnd('-');
        }

        return IsGroupId(id) ? id : null;
    }

    /// <summary>The choice in the variable's value: unknown parts are left out; nothing left is <see cref="NetworkChoice.Default"/>.</summary>
    public static NetworkChoice Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return NetworkChoice.Default;
        }

        bool all = false, own = false;
        var groups = new List<string>();
        foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(t => t.ToLowerInvariant()))
        {
            if (token == AllToken)
            {
                all = true;
            }
            else if (token == OwnToken)
            {
                own = true;
            }
            else if (token.StartsWith(GroupPrefix, StringComparison.Ordinal) && token[GroupPrefix.Length..] is var id && IsGroupId(id) && !groups.Contains(id))
            {
                groups.Add(id);
            }
        }

        var choice = new NetworkChoice(all, own, groups);
        return choice.IsEmpty ? NetworkChoice.Default : choice;
    }

    /// <summary>The value of the variable (<c>all,own,g:media</c>).</summary>
    public static string Format(NetworkChoice choice)
    {
        var parts = new List<string>();
        if (choice.All || choice.IsEmpty)
        {
            parts.Add(AllToken);
        }

        if (choice.Own)
        {
            parts.Add(OwnToken);
        }

        parts.AddRange(choice.Groups.Distinct(StringComparer.Ordinal).Select(g => GroupPrefix + g));
        return string.Join(',', parts);
    }

    /// <summary>The choice of the form: the boxes ticked.</summary>
    public static NetworkChoice FromForm(bool all, bool own, IEnumerable<string>? groups)
        => new(all, own, (groups ?? []).Select(g => g?.Trim().ToLowerInvariant() ?? string.Empty).Where(IsGroupId).Distinct(StringComparer.Ordinal).ToList());

    /// <summary>What is wrong with a choice: nothing ticked, a group that does not exist. Empty when it is fine.</summary>
    public static List<string> Validate(NetworkChoice choice, IReadOnlyCollection<NetworkGroup> groups)
    {
        var errors = new List<string>();
        if (choice.IsEmpty)
        {
            errors.Add("Choose at least one network: All apps, Only the system or a group.");
        }

        foreach (var id in choice.Groups.Where(id => groups.All(g => g.Id != id)))
        {
            errors.Add($"The group '{id}' does not exist (any more): choose another one.");
        }

        return errors;
    }

    /// <summary>The choice kept in the stored variables of an app (the JSON of <c>InstalledApp.VariablesJson</c>; the value is never secret).</summary>
    public static NetworkChoice ChoiceOf(string? variablesJson)
    {
        if (string.IsNullOrWhiteSpace(variablesJson))
        {
            return NetworkChoice.Default;
        }

        try
        {
            var values = JsonSerializer.Deserialize<Dictionary<string, string>>(variablesJson);
            return Parse(values?.GetValueOrDefault(Key));
        }
        catch (JsonException)
        {
            return NetworkChoice.Default;
        }
    }

    /// <summary>The choice in words, for a log line or a page: <c>All apps, Only the system, Media</c>.</summary>
    public static string Describe(NetworkChoice choice, IReadOnlyCollection<NetworkGroup> groups)
    {
        var parts = new List<string>();
        if (choice.All || choice.IsEmpty)
        {
            parts.Add("All apps");
        }

        if (choice.Own)
        {
            parts.Add("Only the system");
        }

        parts.AddRange(choice.Groups.Select(id => groups.FirstOrDefault(g => g.Id == id)?.Name ?? id));
        return string.Join(", ", parts);
    }

    /// <summary>
    /// The Docker networks of an app's choice, in the order of the choice: the shared one for <see cref="NetworkChoice.All"/>, its own, then its groups (a group that is
    /// gone is left out). Never empty: an app with nothing left is on the shared network.
    /// </summary>
    public static IReadOnlyList<string> NetworksOf(NetworkChoice choice, string slug, NetworkNaming naming, IReadOnlyCollection<NetworkGroup> groups)
    {
        var list = new List<string>();
        if (choice.All)
        {
            list.Add(naming.Shared);
        }

        if (choice.Own)
        {
            list.Add(naming.Own(slug));
        }

        foreach (var id in choice.Groups)
        {
            if (groups.FirstOrDefault(g => g.Id == id) is { } group)
            {
                list.Add(string.IsNullOrEmpty(group.Network) ? naming.Group(group.Id) : group.Network);
            }
        }

        return list.Count == 0 ? [naming.Shared] : list.Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>
    /// The networks of every app (the hub rule, docs/ARCHITECTURE.md "Networks"): each app joins the networks of its choice; a provider also joins the
    /// networks every app on this machine that is bound to it chose (<paramref name="bindings"/>: consumer, provider; the stored bindings, web.route to the proxy among them),
    /// and a reverse proxy those of every app with a page. So the system parts follow the apps that use them without naming any. MatOS itself is on every network
    /// (<see cref="NetworkPlan.Self"/>), the groups among them. An app on another node is on the networks of its choice there and nothing more: the system parts and
    /// MatOS are on this machine (they reach it at the address of its node and its port), so no hub rule reaches it.
    /// </summary>
    public static NetworkPlan Plan(IEnumerable<NetworkMember> members, IEnumerable<(long Consumer, long Provider)> bindings, NetworkNaming naming, IReadOnlyCollection<NetworkGroup> groups)
    {
        var local = members.Where(m => m.Local).ToList();

        // An engine is always on All apps, whatever its variable says (a choice that reached it another way than the pages, the MCP tools for example).
        var chosen = local.ToDictionary(m => m.Id, m => m.System ? [naming.Shared] : NetworksOf(m.Choice, m.Slug, naming, groups));
        var extra = local.ToDictionary(m => m.Id, _ => new HashSet<string>(StringComparer.Ordinal));
        foreach (var (consumer, provider) in bindings)
        {
            if (consumer != provider && chosen.TryGetValue(consumer, out var networks) && extra.TryGetValue(provider, out var joined))
            {
                joined.UnionWith(networks);
            }
        }

        foreach (var proxy in local.Where(m => m.Proxy))
        {
            foreach (var app in local.Where(m => m.Id != proxy.Id && m.HasUi))
            {
                extra[proxy.Id].UnionWith(chosen[app.Id]);
            }
        }

        var apps = new Dictionary<long, IReadOnlyList<string>>();
        foreach (var member in local)
        {
            var own = chosen[member.Id];
            var added = extra[member.Id].Except(own, StringComparer.Ordinal)
                .OrderBy(n => n == naming.Shared ? 0 : 1).ThenBy(n => n, StringComparer.Ordinal);
            apps[member.Id] = own.Concat(added).ToList();
        }

        var self = apps.Values.SelectMany(n => n)
            .Concat(groups.Select(g => string.IsNullOrEmpty(g.Network) ? naming.Group(g.Id) : g.Network))
            .Prepend(naming.Shared)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // The apps of the nodes: their own choice, on their node.
        var nodes = new Dictionary<long, long>();
        foreach (var member in members.Where(m => !m.Local && m.Node is not null))
        {
            var networks = NetworksOf(member.Choice, member.Slug, naming, groups);
            apps[member.Id] = networks;
            chosen[member.Id] = networks;
            nodes[member.Id] = member.Node!.Value;
        }

        return new NetworkPlan(apps, chosen, self, naming.Shared, nodes);
    }

    /// <summary>
    /// The networks a deployed compose file puts <paramref name="services"/> on, by their Docker names: the external ones only (a project's own <c>default</c> or one it
    /// declares itself is not managed here). Read from the stack the engine has, to see whether an app must be deployed again for a change of the plan.
    /// </summary>
    public static IReadOnlySet<string> Deployed(string? compose, IEnumerable<string?> services)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(compose))
        {
            return result;
        }

        YamlMappingNode root;
        try
        {
            var stream = new YamlStream();
            using var reader = new StringReader(compose);
            stream.Load(reader);
            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode map)
            {
                return result;
            }

            root = map;
        }
        catch (YamlDotNet.Core.YamlException)
        {
            return result;
        }

        // The top-level networks: key -> the Docker name, for the external ones.
        var external = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.Children.TryGetValue(new YamlScalarNode("networks"), out var networksNode) && networksNode is YamlMappingNode networks)
        {
            foreach (var (key, value) in networks.Children)
            {
                if (key is YamlScalarNode { Value: { } name } && value is YamlMappingNode definition
                    && definition.Children.TryGetValue(new YamlScalarNode("external"), out var ext) && ext is YamlScalarNode { Value: "true" or "True" })
                {
                    external[name] = definition.Children.TryGetValue(new YamlScalarNode("name"), out var n) && n is YamlScalarNode { Value: { Length: > 0 } real } ? real : name;
                }
            }
        }

        if (!root.Children.TryGetValue(new YamlScalarNode("services"), out var servicesNode) || servicesNode is not YamlMappingNode all)
        {
            return result;
        }

        foreach (var service in services.Where(s => !string.IsNullOrEmpty(s)).Distinct(StringComparer.Ordinal))
        {
            if (!all.Children.TryGetValue(new YamlScalarNode(service!), out var node) || node is not YamlMappingNode definition
                || !definition.Children.TryGetValue(new YamlScalarNode("networks"), out var joined))
            {
                continue;
            }

            var keys = joined switch
            {
                YamlSequenceNode list => list.Children.OfType<YamlScalarNode>().Select(s => s.Value ?? string.Empty),
                YamlMappingNode map => map.Children.Keys.OfType<YamlScalarNode>().Select(s => s.Value ?? string.Empty),
                _ => [],
            };
            foreach (var key in keys)
            {
                if (external.TryGetValue(key, out var name))
                {
                    result.Add(name);
                }
            }
        }

        return result;
    }
}
