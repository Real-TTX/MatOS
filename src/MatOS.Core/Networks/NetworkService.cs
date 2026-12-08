using System.Text.Json.Nodes;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatOS.Core.Networks;

/// <summary>
/// The networks of the apps (docs/ARCHITECTURE.md "Networks"): which app sees which. By default every app is on the shared network (All apps), as always; an app may
/// choose a network of its own (Only the system) and groups instead or as well, and the system parts follow the apps that use them (<see cref="AppNetworks.Plan"/>).
/// The networks are MatDock's (the rule "read and change through the engines", apiVersion 14): MatOS makes and removes its own there with its mark and attaches
/// itself to each, so it reaches every app. The deploy of an app is AppService's (AppService.Networks.cs).
/// </summary>
public sealed class NetworkService
{
    private const string CacheKey = "networks:available";

    private readonly MatDockClient _client;
    private readonly MatOSDbContext _db;
    private readonly SystemConfigService _config;
    private readonly DockerService _docker;
    private readonly IMemoryCache _cache;
    private readonly MatOSOptions _options;
    private readonly ILogger<NetworkService> _logger;

    public NetworkService(MatDockClient client, MatOSDbContext db, SystemConfigService config, DockerService docker, IMemoryCache cache, IOptions<MatOSOptions> options,
        ILogger<NetworkService> logger)
    {
        _client = client;
        _db = db;
        _config = config;
        _docker = docker;
        _cache = cache;
        _options = options.Value;
        _logger = logger;
    }

    /// <summary>The names of the networks of this install (the prefix and the shared network of its naming).</summary>
    public NetworkNaming Naming => new(_options.ProjectPrefix, _options.NetworkName);

    /// <summary>Whether networks can be chosen now: MatDock answers with the networks of its API (apiVersion 14).</summary>
    public async Task<bool> CanManageAsync(CancellationToken ct = default) => await UnavailableAsync(ct) is null;

    /// <summary>Forgets what MatDock answered, so the next question asks it again (a job that tries once more after a moment).</summary>
    public void ForgetAvailability() => _cache.Remove(CacheKey);

    /// <summary>Why networks cannot be chosen now (MatDock missing, not answering or too old), or null. Kept a minute (ten seconds when not).</summary>
    public async Task<string?> UnavailableAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue(CacheKey, out string? known))
        {
            return known == string.Empty ? null : known;
        }

        string? reason;
        if (!await _client.IsInstalledAsync(ct))
        {
            reason = "Networks are made through MatDock: install MatDock first (Settings, Engines). Until then every app is on All apps.";
        }
        else if (await _client.GetStatusAsync(ct) is not { } status)
        {
            reason = "MatDock does not answer right now, so networks cannot be changed. Try again in a moment.";
        }
        else if (status.ApiVersion < MatDockClient.NetworksApiVersion)
        {
            reason = $"This MatDock is too old for networks (it needs apiVersion {MatDockClient.NetworksApiVersion}): update MatDock on its page in Settings, Engines. Until then every app is on All apps.";
        }
        else
        {
            reason = null;
        }

        _cache.Set(CacheKey, reason ?? string.Empty, TimeSpan.FromSeconds(reason is null ? 60 : 10));
        return reason;
    }

    public async Task<IReadOnlyList<NetworkGroup>> GroupsAsync(CancellationToken ct = default)
        => (await _config.GetAsync(ct)).Networks.Groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The networks of every app of MatOS, from their choices and their stored bindings (the hub rule).</summary>
    public async Task<NetworkPlan> PlanAsync(CancellationToken ct = default)
    {
        var apps = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
        var bindings = await _db.AppBindings.AsNoTracking().Select(b => new { b.ConsumerAppId, b.ProviderAppId }).ToListAsync(ct);
        var groups = (await _config.GetAsync(ct)).Networks.Groups;
        return AppNetworks.Plan(apps.Select(MemberOf), bindings.Select(b => (b.ConsumerAppId, b.ProviderAppId)), Naming, groups);
    }

    /// <summary>An app as the plan sees it.</summary>
    public static NetworkMember MemberOf(InstalledApp app)
        => new(app.Id, app.Slug, app.Name, AppNetworks.ChoiceOf(app.VariablesJson), app.NodeId is null, app.Role == AppRoles.Proxy, app.UiService is not null, app.IsCore, app.NodeId);

    /// <summary>Every network of this machine (or of a node) as MatDock says it.</summary>
    public async Task<List<NetworkInfo>> ListAsync(CancellationToken ct = default, long? node = null) => NetworkInfo.ParseAll(await _client.ListNetworksAsync(ct, node));

    /// <summary>
    /// The networks an app is deployed with (the compose file names them), or null for the shared network only, as before the choice existed. The networks that are
    /// missing are made through MatDock first and MatOS is attached to them. Without MatDock's networks the app stays on All apps (the log says so). An app on another
    /// node is deployed on the networks of its choice there (All apps is the network of the apps of that node), made through MatDock on that node; without MatDock's
    /// networks it keeps the network of its own project there, as before.
    /// </summary>
    public async Task<IReadOnlyList<string>?> ForDeployAsync(InstalledApp app, Action<string> log, CancellationToken ct = default)
    {
        var plan = await PlanAsync(ct);
        if (app.NodeId is { } node)
        {
            if (await UnavailableAsync(ct) is { } unavailable)
            {
                log($"{app.Name} stays on a network of its own on its node for now. {unavailable}");
                _logger.LogInformation("The networks of {App} on its node cannot be made: {Reason}", app.Slug, unavailable);
                return null;
            }

            var onNode = plan.Of(app.Id);
            await EnsureOnNodeAsync(node, onNode, log, ct);
            return onNode;
        }

        if (plan.IsDefault(app.Id))
        {
            return null;
        }

        var networks = plan.Of(app.Id);
        if (await UnavailableAsync(ct) is { } reason)
        {
            // MatDock does not answer (or is too old): the networks that exist already are used as they are (Docker directly, inside a job), so a provider that is
            // deployed meanwhile does not leave the apps that use it. One that is missing cannot be made: the app stays on All apps.
            var present = true;
            foreach (var network in networks.Where(n => n != Naming.Shared))
            {
                present &= await _docker.NetworkExistsAsync(network, ct) && await _docker.ConnectSelfAsync(network, ct);
            }

            if (present)
            {
                log($"MatDock cannot make networks right now; {app.Name} keeps the networks it has ({string.Join(", ", networks)}).");
                return networks;
            }

            log($"Warning: {app.Name} stays on All apps for now. {reason}");
            _logger.LogWarning("The networks of {App} cannot be made: {Reason}", app.Slug, reason);
            return null;
        }

        await EnsureAsync(networks, log, ct);
        return networks;
    }

    /// <summary>Makes the networks of the list that are missing (an app's own, a group's: with MatOS's mark and a subnet of the pool) and attaches MatOS to each.</summary>
    public async Task EnsureAsync(IEnumerable<string> networks, Action<string> log, CancellationToken ct = default)
    {
        var wanted = networks.Where(n => n != Naming.Shared).Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var known = await ListAsync(ct);
        var groups = (await _config.GetAsync(ct)).Networks.Groups;
        foreach (var name in wanted)
        {
            var info = known.FirstOrDefault(n => n.Name == name);
            if (info is null)
            {
                var (subnet, error) = SubnetPool.Next(_options.NetworkSubnets, known.Select(n => n.Subnet).Concat(groups.Select(g => g.Subnet)));
                if (error is not null)
                {
                    throw new InvalidOperationException(error);
                }

                info = NetworkInfo.Parse(await _client.CreateNetworkAsync(name, DescriptionOf(name, groups), subnet, ct))
                       ?? new NetworkInfo(name, null, "bridge", false, subnet, null, false, false, Owner.Name, null, null, []);
                known.Add(info);
                log($"Made the network {name}{(info.Subnet ?? subnet) switch { { Length: > 0 } s => $" ({s})", _ => string.Empty }}.");
                _logger.LogInformation("Made the network {Network} ({Subnet})", name, info.Subnet ?? subnet ?? "chosen by Docker");
            }

            await ConnectSelfAsync(info, ct);
        }
    }

    /// <summary>
    /// Makes the networks of the list that are missing on a node (docs/ARCHITECTURE.md "Networks", "Nodes"): the shared one of its apps, an app's own, a group's, each
    /// with MatOS's mark. Docker of the node chooses the subnet (the pool of <c>MatOS__NetworkSubnets</c> is for this machine), the pool only when it has none left.
    /// MatOS does not join them: it reaches the apps there at the address of the node.
    /// </summary>
    public async Task EnsureOnNodeAsync(long node, IEnumerable<string> networks, Action<string> log, CancellationToken ct = default)
    {
        var wanted = networks.Distinct(StringComparer.Ordinal).ToList();
        if (wanted.Count == 0)
        {
            return;
        }

        var known = await ListAsync(ct, node);
        var groups = (await _config.GetAsync(ct)).Networks.Groups;
        foreach (var name in wanted.Where(n => known.All(k => k.Name != n)))
        {
            var description = name == Naming.Shared ? "MatOS: the apps of this node" : DescriptionOf(name, groups);
            JsonObject? made;
            try
            {
                made = await _client.CreateNetworkAsync(name, description, subnet: null, ct, node);
            }
            catch (InvalidOperationException ex) when (ex.Message.Contains("pool", StringComparison.OrdinalIgnoreCase)
                                                        && SubnetPool.Next(_options.NetworkSubnets, known.Select(n => n.Subnet)) is { Subnet: { } subnet, Error: null })
            {
                _logger.LogDebug(ex, "Docker of node {Node} has no subnet left for {Network}; one of the pool", node, name);
                made = await _client.CreateNetworkAsync(name, description, subnet, ct, node);
            }

            var info = NetworkInfo.Parse(made) ?? new NetworkInfo(name, null, "bridge", false, null, null, false, false, Owner.Name, null, null, []);
            known.Add(info);
            log($"Made the network {name} on the node{(info.Subnet is { Length: > 0 } s ? $" ({s})" : string.Empty)}.");
            _logger.LogInformation("Made the network {Network} on node {Node} ({Subnet})", name, node, info.Subnet ?? "chosen by Docker");
        }
    }

    /// <summary>
    /// On a node: removes the networks of MatOS there that none of its apps is planned on any more (an app's own, a group's; the shared one of the node stays) and that
    /// no container is on. Nothing when MatDock cannot make networks or the node does not answer (a warning in the log).
    /// </summary>
    public async Task CleanUpNodeAsync(long node, Action<string> log, CancellationToken ct = default)
    {
        if (!await CanManageAsync(ct))
        {
            return;
        }

        var planned = (await PlanAsync(ct)).On(node).ToHashSet(StringComparer.Ordinal);
        List<NetworkInfo> known;
        try
        {
            known = await ListAsync(ct, node);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "The networks of node {Node} could not be read", node);
            return;
        }

        foreach (var info in known.Where(n => n.Ours && n.Name != Naming.Shared && (Naming.IsOwn(n.Name) || n.Name.StartsWith(Naming.Prefix + "-net-", StringComparison.Ordinal))
                                              && !planned.Contains(n.Name) && n.Containers.Count == 0))
        {
            try
            {
                await _client.DeleteNetworkAsync(info.Name, info.ManagedBy, ct, node);
                log($"Removed the network {info.Name} on the node: no app there uses it any more.");
                _logger.LogInformation("Removed the network {Network} on node {Node}", info.Name, node);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "The network {Network} on node {Node} could not be removed", info.Name, node);
                log($"Warning: the network {info.Name} on the node could not be removed: {Reason(ex)}");
            }
        }
    }

    /// <summary>
    /// Removes the own networks of apps that no app chose any more (the app chose another, or it was removed): only those with MatOS's mark and nothing on them but
    /// MatOS (which leaves first).
    /// </summary>
    public async Task CleanUpAsync(Action<string> log, CancellationToken ct = default)
    {
        if (!await CanManageAsync(ct))
        {
            return;
        }

        var planned = (await PlanAsync(ct)).Networks.ToHashSet(StringComparer.Ordinal);
        var self = await _docker.GetSelfContainerNameAsync(ct);
        foreach (var info in (await ListAsync(ct)).Where(n => Naming.IsOwn(n.Name) && n.Ours && !planned.Contains(n.Name)))
        {
            var others = info.Containers.Where(c => c.Name != self).Select(c => c.Name).ToList();
            if (others.Count > 0)
            {
                log($"The network {info.Name} stays: {string.Join(", ", others)} {(others.Count == 1 ? "is" : "are")} still on it.");
                continue;
            }

            try
            {
                await DisconnectSelfAsync(info, ct);
                await _client.DeleteNetworkAsync(info.Name, info.ManagedBy, ct);
                log($"Removed the network {info.Name}: no app uses it any more.");
                _logger.LogInformation("Removed the network {Network}", info.Name);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "The network {Network} could not be removed", info.Name);
                log($"Warning: the network {info.Name} could not be removed: {Reason(ex)}");
            }
        }
    }

    /// <summary>At the start: MatOS joins every network it manages that exists (Docker directly, MatDock may not answer yet).</summary>
    public async Task ConnectSelfToAllAsync(CancellationToken ct = default)
    {
        foreach (var network in (await PlanAsync(ct)).Self.Where(n => n != Naming.Shared))
        {
            await _docker.ConnectSelfAsync(network, ct);
        }
    }

    // ---------------------------------------------------------------- the groups

    /// <summary>The apps whose choice names the group.</summary>
    public async Task<List<InstalledApp>> AppsInGroupAsync(string id, CancellationToken ct = default)
        => (await _db.InstalledApps.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct)).Where(a => AppNetworks.ChoiceOf(a.VariablesJson).Groups.Contains(id)).ToList();

    /// <summary>Makes a group: its network through MatDock (MatOS's mark, a subnet of the pool), then it is kept in the settings and MatOS joins it. Returns it, or why not.</summary>
    public async Task<(NetworkGroup? Group, string? Error)> CreateGroupAsync(string? name, CancellationToken ct = default)
    {
        var text = name?.Trim() ?? string.Empty;
        if (NameProblem(text) is { } problem)
        {
            return (null, problem);
        }

        var id = AppNetworks.GroupIdFor(text);
        if (id is null)
        {
            return (null, "The name needs letters or digits.");
        }

        var groups = (await _config.GetAsync(ct)).Networks.Groups;
        if (groups.Any(g => g.Id == id || string.Equals(g.Name, text, StringComparison.OrdinalIgnoreCase)))
        {
            return (null, "There is a group of that name already.");
        }

        if (groups.Count >= AppNetworks.MaxGroups)
        {
            return (null, $"MatOS keeps at most {AppNetworks.MaxGroups} groups.");
        }

        if (await UnavailableAsync(ct) is { } reason)
        {
            return (null, reason);
        }

        var network = Naming.Group(id);
        try
        {
            var known = await ListAsync(ct);
            var info = known.FirstOrDefault(n => n.Name == network);
            if (info is { Ours: false })
            {
                return (null, $"This machine has a network called {network} that MatOS did not make: choose another name.");
            }

            if (info is null)
            {
                var (subnet, error) = SubnetPool.Next(_options.NetworkSubnets, known.Select(n => n.Subnet).Concat(groups.Select(g => g.Subnet)));
                if (error is not null)
                {
                    return (null, error);
                }

                info = NetworkInfo.Parse(await _client.CreateNetworkAsync(network, $"MatOS: the group {text}", subnet, ct))
                       ?? new NetworkInfo(network, null, "bridge", false, subnet, null, false, false, Owner.Name, null, null, []);
            }

            var group = new NetworkGroup { Id = id, Name = text, Network = network, Subnet = info.Subnet, CreatedAt = DateTime.UtcNow };
            await _config.UpdateAsync(c => c.Networks.Groups.Add(group), ct);
            await ConnectSelfAsync(info, ct);
            _logger.LogInformation("Made the group {Group} (network {Network}, {Subnet})", id, network, info.Subnet ?? "subnet chosen by Docker");
            return (group, null);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The group {Group} could not be made", id);
            return (null, Reason(ex));
        }
    }

    /// <summary>Gives a group another name (its id and its network stay: the apps name them). Returns why not, or null.</summary>
    public async Task<string?> RenameGroupAsync(string id, string? name, CancellationToken ct = default)
    {
        var text = name?.Trim() ?? string.Empty;
        if (NameProblem(text) is { } problem)
        {
            return problem;
        }

        var groups = (await _config.GetAsync(ct)).Networks.Groups;
        if (groups.All(g => g.Id != id))
        {
            return "The group does not exist any more.";
        }

        if (groups.Any(g => g.Id != id && string.Equals(g.Name, text, StringComparison.OrdinalIgnoreCase)))
        {
            return "There is a group of that name already.";
        }

        await _config.UpdateAsync(c =>
        {
            if (c.Networks.Groups.FirstOrDefault(g => g.Id == id) is { } group)
            {
                group.Name = text;
            }
        }, ct);
        return null;
    }

    /// <summary>
    /// Removes a group: only when no app chose it and nothing but MatOS is on its network; the network goes only when it has MatOS's mark. Returns why not, or null.
    /// </summary>
    public async Task<string?> DeleteGroupAsync(string id, CancellationToken ct = default)
    {
        var group = (await _config.GetAsync(ct)).Networks.Groups.FirstOrDefault(g => g.Id == id);
        if (group is null)
        {
            return "The group does not exist any more.";
        }

        if (await AppsInGroupAsync(id, ct) is { Count: > 0 } members)
        {
            return $"{string.Join(", ", members.Select(a => a.Name))} {(members.Count == 1 ? "is" : "are")} in this group: choose other networks for {(members.Count == 1 ? "it" : "them")} first (the app's tab Network).";
        }

        if (await UnavailableAsync(ct) is { } reason)
        {
            return reason;
        }

        try
        {
            var network = string.IsNullOrEmpty(group.Network) ? Naming.Group(group.Id) : group.Network;
            if (NetworkInfo.Parse(await _client.GetNetworkAsync(network, ct)) is { } info)
            {
                var self = await _docker.GetSelfContainerNameAsync(ct);
                var others = info.Containers.Where(c => c.Name != self).Select(c => c.Name).ToList();
                if (others.Count > 0)
                {
                    return $"{string.Join(", ", others)} {(others.Count == 1 ? "is" : "are")} still on its network: deploy {(others.Count == 1 ? "it" : "them")} again first.";
                }

                if (info.Ours)
                {
                    await DisconnectSelfAsync(info, ct);
                    await _client.DeleteNetworkAsync(network, info.ManagedBy, ct);
                }
            }

            await _config.UpdateAsync(c => c.Networks.Groups.RemoveAll(g => g.Id == id), ct);
            _logger.LogInformation("Removed the group {Group}", id);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The group {Group} could not be removed", id);
            return Reason(ex);
        }
    }

    /// <summary>What a network is, in words: <c>All apps</c>, <c>Only the system: Paperless</c>, <c>Group Media</c>.</summary>
    public static string LabelOf(string network, NetworkNaming naming, IReadOnlyCollection<NetworkGroup> groups, IReadOnlyCollection<InstalledApp> apps)
    {
        if (network == naming.Shared)
        {
            return "All apps";
        }

        if (groups.FirstOrDefault(g => g.Network == network || naming.Group(g.Id) == network) is { } group)
        {
            return "Group " + group.Name;
        }

        return naming.OwnerOf(network) is { } slug
            ? "Only the system: " + (apps.FirstOrDefault(a => a.Slug == slug)?.Name ?? slug)
            : network;
    }

    /// <summary>The reason of an engine's refusal without "MatDock answered HTTP 409:".</summary>
    public static string Reason(InvalidOperationException ex) => Volumes.VolumeService.Reason(ex);

    private string DescriptionOf(string network, IReadOnlyCollection<NetworkGroup> groups)
        => Naming.OwnerOf(network) is { } slug
            ? $"MatOS: {slug} with the system only"
            : groups.FirstOrDefault(g => g.Network == network) is { } group ? $"MatOS: the group {group.Name}" : "MatOS";

    private static string? NameProblem(string text)
        => text.Length == 0 ? "A group needs a name."
            : text.Length > 40 ? "The name is longer than 40 characters."
            : text.Any(c => char.IsControl(c) || c is '\'' or '"' or '<' or '>') ? "The name must not hold quotes, angle brackets or line breaks."
            : null;

    /// <summary>MatOS onto a network (MatDock, else Docker directly), unless it is on it already.</summary>
    private async Task ConnectSelfAsync(NetworkInfo info, CancellationToken ct)
    {
        var self = await _docker.GetSelfContainerNameAsync(ct);
        if (self is null || info.Containers.Any(c => c.Name == self))
        {
            return;
        }

        try
        {
            await _client.ConnectNetworkAsync(info.Name, self, ct: ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "MatDock did not put MatOS on the network {Network}; Docker directly", info.Name);
            if (!await _docker.ConnectSelfAsync(info.Name, ct))
            {
                throw new InvalidOperationException($"MatOS could not join the network {info.Name}: {Reason(ex)}", ex);
            }
        }
    }

    /// <summary>MatOS off a network (MatDock, else Docker directly). Throws with the reason when it stays on it: the network could not be removed anyway.</summary>
    private async Task DisconnectSelfAsync(NetworkInfo info, CancellationToken ct)
    {
        var self = await _docker.GetSelfContainerNameAsync(ct);
        if (self is null || info.Containers.All(c => c.Name != self))
        {
            return;
        }

        try
        {
            await _client.DisconnectNetworkAsync(info.Name, self, ct: ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "MatDock did not take MatOS off the network {Network}; Docker directly", info.Name);
            if (!await _docker.DisconnectSelfAsync(info.Name, ct))
            {
                throw new InvalidOperationException($"MatOS could not leave the network {info.Name}: {Reason(ex)}", ex);
            }
        }
    }
}
