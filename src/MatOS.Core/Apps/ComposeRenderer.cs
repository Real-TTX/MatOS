using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using Microsoft.Extensions.Options;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace MatOS.Core.Apps;

/// <summary>
/// Turns a catalog entry into the compose file that is actually deployed: the entry's own services plus what only MatOS
/// knows (container names, labels, the shared network, the published port of the UI) and an <c>x-matdock</c> block so that
/// MatDock's launchpad shows the stack as an app. It is one self-contained file, because the engines (MatDock) keep exactly one
/// compose text per stack, and it is also the file that <c>docker compose</c> runs when MatOS deploys it itself.
/// </summary>
public sealed partial class ComposeRenderer
{
    /// <summary>The label that says where a data folder of a service is: <c>matos.folder.&lt;volume&gt;</c> = the chosen volume or <c>own</c>.</summary>
    public const string FolderLabelPrefix = "matos.folder.";

    /// <summary>The label of an extra mount (<see cref="AppMount"/>): <c>matos.mount.&lt;n&gt;</c> = <c>volume:/path:ro|rw</c>.</summary>
    public const string MountLabelPrefix = "matos.mount.";

    private readonly MatOSOptions _options;

    public ComposeRenderer(IOptions<MatOSOptions> options)
    {
        _options = options.Value;
    }

    public string ProjectName(string slug) => $"{_options.ProjectPrefix}-{slug}";

    public string ContainerName(string slug, string service) => $"{_options.ProjectPrefix}-{slug}-{service}";

    /// <summary>Name by which other containers on the shared network reach the UI of an app.</summary>
    public string UiHost(InstalledApp app) => ContainerName(app.Slug, app.UiService ?? string.Empty);

    /// <param name="catalog">The catalog entry.</param>
    /// <param name="app">The installed app.</param>
    /// <param name="injected">
    /// Variables the broker gives the app (its bindings, its addresses): passed to its web service as <c>NAME: ${NAME:-}</c>; the values are in the <c>.env</c>.
    /// </param>
    /// <param name="ports">
    /// Who publishes what (the broker decides): an app the reverse proxy routes publishes no port of its own; the proxy publishes the ports of its port routes
    /// on its route service. Null: the app publishes its own port, as without a proxy.
    /// </param>
    /// <param name="folders">
    /// The data folders the person put on a volume of their own (docs/CATALOG.md "Data folders"): compose volume of the entry → the name of that volume. Each becomes
    /// an external volume of that name; a folder the app only reads is mounted read-only.
    /// </param>
    /// <param name="mounts">
    /// The extra mounts the person added (<see cref="AppMounts"/>): each an external volume at its path in its service. On another node they are volumes of that node, as
    /// the chosen data folders (the page offers only the volumes of the app's node).
    /// </param>
    /// <param name="shares">
    /// The chosen volumes that are network shares: mounted with <c>nocopy</c>, so Docker never copies the files of the image onto the share (it cannot keep their
    /// times and owners there, and the install would fail).
    /// </param>
    /// <param name="thisHost">
    /// The name of this machine in the settings (<see cref="SystemConfig.PublicHost"/>). The apps reach each other's public addresses by it (an app of another maker
    /// asks MatIdentity at its public address), but a container does not know the name: every service gets it as <c>extra_hosts</c> on the host (<see cref="HostAlias"/>).
    /// </param>
    /// <param name="networks">
    /// The Docker networks its web service and its <c>shared</c> services join besides the project's own (docs/ARCHITECTURE.md "Networks": its choice and, for a provider,
    /// those of the apps that use it); each an external network of that name. Null or empty: the shared network only, exactly as before the choice existed.
    /// </param>
    public string Render(CatalogApp catalog, InstalledApp app, IEnumerable<string>? injected = null, ComposePorts? ports = null,
        IReadOnlyDictionary<string, string>? folders = null, IReadOnlyList<AppMount>? mounts = null, IReadOnlySet<string>? shares = null, string? thisHost = null,
        IReadOnlyList<string>? networks = null)
    {
        IReadOnlyList<string> joined = networks is { Count: > 0 } ? networks.Distinct(StringComparer.Ordinal).ToList() : [_options.NetworkName];
        var names = injected?.ToList() ?? [];
        var alias = app.NodeId is null ? HostAlias(thisHost) : null;
        IReadOnlyList<AppMount> extra = mounts ?? [];
        var stream = YamlText.Load(catalog.ComposeYaml);

        // Services may share a block (*name, <<): each gets its own, or what is written into one of them (the password of its mail account) would be in all.
        var root = YamlBlocks.WriteOut((YamlMappingNode)stream.Documents[0].RootNode);
        stream.Documents[0] = new YamlDocument(root);
        var services = (YamlMappingNode)root.Children[new YamlScalarNode("services")];

        // On another node the shared network of this machine does not exist (docs/ARCHITECTURE.md "Nodes"): the app is reached at the node's address and its own
        // port, so it always publishes the port of its web page, and joins the networks of its choice there (made on that node) only when they are given.
        var remote = app.NodeId is not null;
        var onNetworks = !remote || networks is { Count: > 0 };
        if (remote)
        {
            ports = ports is null ? null : ports with { OwnPort = true };
        }

        // The service another one extends. A variable in the name stands for its default, unless the .env may have a value for it.
        string? ExtendedBy(YamlMappingNode service)
        {
            var name = ExtendsOf(service);
            var known = name is null || catalog.Variables.Select(v => v.Key).Concat(names).Any(v => name.Contains(v, StringComparison.Ordinal));
            return !known && EnvSubstitution.Apply(name!, null) is { Length: > 0 } byDefault ? byDefault : name;
        }

        // The folders of each service, looked up once: a file of many services and many volumes costs their sum, not their product.
        var foldersOf = catalog.Folders
            .SelectMany(folder => folder.Mounts.Select(mount => mount.Split(':', 2)[0]).Distinct(StringComparer.Ordinal), (folder, service) => (Service: service, Folder: folder))
            .ToLookup(f => f.Service, f => f.Folder, StringComparer.Ordinal);
        var sharedServices = catalog.Shared.ToHashSet(StringComparer.Ordinal);
        var left = joined.Contains(_options.NetworkName, StringComparer.Ordinal) ? [] : KeysOfNetwork(root, _options.NetworkName);
        IReadOnlyList<string> given = [];
        foreach (var (keyNode, valueNode) in services.Children)
        {
            var service = (YamlMappingNode)valueNode;
            var name = ((YamlScalarNode)keyNode).Value!;
            var isUi = catalog.Ui?.Service == name;
            var shared = onNetworks && (isUi || sharedServices.Contains(name));

            SetScalar(service, "container_name", ContainerName(app.Slug, name), ScalarStyle.Plain);
            var labels = new Dictionary<string, string>
            {
                [DockerService.ManagedLabel] = "true",
                [DockerService.AppLabel] = catalog.Id,
                [DockerService.InstanceLabel] = app.Slug,
                [DockerService.ServiceLabel] = name,
            };

            // Where each data folder of the service is (the chosen volume, or "own"): compose re-creates a container only when its own definition changes, not when
            // a top-level volume does, so the place is part of the service. It also says on the container where its folder is.
            // A folder MatOS found itself (not in the entry's folders) is labelled only when it is put elsewhere, so an app that never chose keeps its containers.
            foreach (var folder in foldersOf[name])
            {
                var chosen = folders?.GetValueOrDefault(folder.Volume);
                if (folder.Declared || chosen is not null)
                {
                    labels[FolderLabelPrefix + folder.Volume] = chosen ?? "own";
                }
            }

            // The extra mounts of this service: a label each, for the same reason.
            for (var i = 0; i < extra.Count; i++)
            {
                if (extra[i].Service == name)
                {
                    labels[MountLabelPrefix + (i + 1)] = $"{extra[i].Volume}:{extra[i].Path}:{(extra[i].ReadOnly ? "ro" : "rw")}";
                }
            }

            MergeLabels(service, labels);

            if (alias is not null && !HasExtraHost(service, alias))
            {
                AppendToSequence(service, "extra_hosts", $"{alias}:host-gateway");
            }

            // The person took the app off the shared network: an entry that names that network itself does not put it back.
            LeaveNetworks(service, left);
            if (shared)
            {
                MergeNetworks(service, ["default", .. joined]);
            }

            if (isUi && names.Count > 0)
            {
                var takenOver = EnvironmentTakenOver(services, service, ExtendedBy);
                given = MergeEnvironment(service, names.Where(n => !takenOver.Contains(n)).ToList(), n => "${" + n + ":-}");
            }

            if (isUi && app.HostPort is { } hostPort && catalog.Ui is { } ui && ports?.OwnPort != false)
            {
                AppendToSequence(service, "ports", $"{hostPort}:{ui.Port}");
            }

            if (catalog.Routes?.Service == name)
            {
                foreach (var port in ports?.RoutePorts ?? [])
                {
                    AppendToSequence(service, "ports", $"{port}:{port}");
                }
            }
        }

        // A service that extends the web service takes its whole environment, and Docker Compose reads that from this file: what MatOS gave the web service is empty there.
        // Also when the name is a variable whose value is not in the file: it may be the web service.
        foreach (var service in services.Children.Values.OfType<YamlMappingNode>().Where(s => given.Count > 0 && ExtendedBy(s) is { } name && (name == catalog.Ui?.Service || name.Contains('$', StringComparison.Ordinal))))
        {
            MergeEnvironment(service, given, _ => string.Empty);
        }

        if (onNetworks)
        {
            foreach (var network in joined)
            {
                AddExternalNetwork(root, network);
            }
        }

        foreach (var (volume, external) in folders ?? new Dictionary<string, string>())
        {
            if (catalog.Folders.FirstOrDefault(f => f.Volume == volume) is { } folder)
            {
                UseVolume(root, services, folder, external, shares?.Contains(external) == true);
            }
        }

        for (var i = 0; i < extra.Count; i++)
        {
            AddMount(root, services, extra[i], AppMount.Alias(i), shares?.Contains(extra[i].Volume) == true);
        }

        RenameCatalogBlock(root);
        SetMapping(root, "x-matdock", new Dictionary<string, string>
        {
            ["name"] = app.Name,
            ["description"] = catalog.Tagline,
            ["category"] = catalog.Category,
        });

        // Compose reads the file on Linux: always LF. The YAML writer ends a document with "..."; drop it.
        var text = YamlBlocks.Write(stream, catalog.ComposeYaml.Length).ReplaceLineEndings("\n").TrimEnd();
        if (text.EndsWith("\n...", StringComparison.Ordinal))
        {
            text = text[..^4].TrimEnd();
        }

        return text + "\n";
    }

    /// <summary>The host ports the catalog entry itself publishes on a service (<c>"80:80"</c>, <c>"443:443/udp"</c>; a port from a variable, <c>${X:-2587}:2587</c>, by its default).</summary>
    public static IReadOnlySet<int> DeclaredHostPorts(CatalogApp catalog, string service)
    {
        var result = new HashSet<int>();
        if (YamlBlocks.Load(catalog.ComposeYaml) is not { } root
            || !root.Children.TryGetValue(new YamlScalarNode("services"), out var servicesNode) || servicesNode is not YamlMappingNode services
            || !services.Children.TryGetValue(new YamlScalarNode(service), out var serviceNode) || serviceNode is not YamlMappingNode map
            || !map.Children.TryGetValue(new YamlScalarNode("ports"), out var portsNode) || portsNode is not YamlSequenceNode ports)
        {
            return result;
        }

        foreach (var entry in ports.Children.OfType<YamlScalarNode>().Select(n => n.Value ?? string.Empty))
        {
            // host:container[/proto], or ip:host:container; a variable with a default stands for its default
            var text = DefaultOfVariable().Replace(entry, m => m.Groups["default"].Value);
            var parts = text.Split('/')[0].Split(':');
            if (parts.Length >= 2 && int.TryParse(parts[^2], out var host))
            {
                result.Add(host);
            }
        }

        return result;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\$\{[A-Za-z0-9_]+:-(?<default>[^}]*)\}")]
    private static partial System.Text.RegularExpressions.Regex DefaultOfVariable();

    // ------------------------------------------------------------------ YAML helpers

    private static void SetScalar(YamlMappingNode map, string key, string value, ScalarStyle style)
        => map.Children[new YamlScalarNode(key)] = new YamlScalarNode(value) { Style = style };

    private static void MergeLabels(YamlMappingNode service, IReadOnlyDictionary<string, string> labels)
    {
        var key = new YamlScalarNode("labels");
        if (service.Children.TryGetValue(key, out var existing) && existing is YamlSequenceNode sequence)
        {
            // The list form ("key=value") stays a list.
            foreach (var (name, value) in labels)
            {
                sequence.Add(new YamlScalarNode($"{name}={value}") { Style = ScalarStyle.DoubleQuoted });
            }

            return;
        }

        var map = existing as YamlMappingNode ?? new YamlMappingNode();
        foreach (var (name, value) in labels)
        {
            map.Children[new YamlScalarNode(name)] = new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted };
        }

        service.Children[key] = map;
    }

    /// <summary>
    /// Adds every name the service does not set itself (a name the catalog entry passes stays as it is written), for the web service <c>NAME: ${NAME:-}</c>, and says which
    /// these are.
    /// </summary>
    private static IReadOnlyList<string> MergeEnvironment(YamlMappingNode service, IReadOnlyList<string> names, Func<string, string> valueOf)
    {
        var present = EnvironmentOf(service);
        var added = names.Where(n => !present.Contains(n)).ToList();
        var key = new YamlScalarNode("environment");
        service.Children.TryGetValue(key, out var existing);
        if (existing is YamlSequenceNode list)
        {
            foreach (var name in added)
            {
                list.Add(new YamlScalarNode(name + "=" + valueOf(name)) { Style = ScalarStyle.DoubleQuoted });
            }

            return added;
        }

        var map = existing as YamlMappingNode ?? new YamlMappingNode();
        foreach (var name in added)
        {
            map.Children[new YamlScalarNode(name)] = new YamlScalarNode(valueOf(name)) { Style = ScalarStyle.DoubleQuoted };
        }

        service.Children[key] = map;
        return added;
    }

    /// <summary>The names a service sets in its own <c>environment</c>.</summary>
    private static HashSet<string> EnvironmentOf(YamlMappingNode service)
        => (service.Children.TryGetValue(new YamlScalarNode("environment"), out var environment) ? environment : null) switch
        {
            YamlSequenceNode list => list.Children.OfType<YamlScalarNode>().Select(s => s.Value?.Split('=', 2)[0] ?? string.Empty).ToHashSet(StringComparer.Ordinal),
            YamlMappingNode map => map.Children.Keys.OfType<YamlScalarNode>().Select(s => s.Value ?? string.Empty).ToHashSet(StringComparer.Ordinal),
            _ => [],
        };

    /// <summary>The names the services set that this one extends, one after the other.</summary>
    private static HashSet<string> EnvironmentTakenOver(YamlMappingNode services, YamlMappingNode service, Func<YamlMappingNode, string?> extendedBy)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (extendedBy(service) is { } name && seen.Add(name) && services.Children.TryGetValue(new YamlScalarNode(name), out var next) && next is YamlMappingNode other)
        {
            result.UnionWith(EnvironmentOf(other));
            service = other;
        }

        return result;
    }

    /// <summary>The service another one extends: <c>extends: web</c> or <c>extends: { service: web }</c>. A <c>file</c> beside it can only be this one: a stack is one file.</summary>
    private static string? ExtendsOf(YamlMappingNode service)
        => (service.Children.TryGetValue(new YamlScalarNode("extends"), out var extends) ? extends : null) switch
        {
            YamlScalarNode name => name.Value,
            YamlMappingNode map when map.Children.TryGetValue(new YamlScalarNode("service"), out var name) => (name as YamlScalarNode)?.Value,
            _ => null,
        };

    /// <summary>The keys under which the file has the Docker network <paramref name="name"/> as an external one.</summary>
    private static HashSet<string> KeysOfNetwork(YamlMappingNode root, string name)
        => root.Children.TryGetValue(new YamlScalarNode("networks"), out var node) && node is YamlMappingNode networks
            ? networks.Children
                .Where(n => n.Value is YamlMappingNode map && map.Children.ContainsKey(new YamlScalarNode("external"))
                    && ((map.Children.TryGetValue(new YamlScalarNode("name"), out var named) ? named : n.Key) as YamlScalarNode)?.Value == name)
                .Select(n => (n.Key as YamlScalarNode)?.Value ?? string.Empty)
                .ToHashSet(StringComparer.Ordinal)
            : [];

    private static void LeaveNetworks(YamlMappingNode service, IReadOnlySet<string> keys)
    {
        var key = new YamlScalarNode("networks");
        if (keys.Count == 0 || !service.Children.TryGetValue(key, out var networks))
        {
            return;
        }

        foreach (var name in keys)
        {
            (networks as YamlMappingNode)?.Children.Remove(new YamlScalarNode(name));
            if (networks is YamlSequenceNode list)
            {
                foreach (var entry in list.Children.Where(c => c is YamlScalarNode { Value: { } value } && value == name).ToList())
                {
                    list.Children.Remove(entry);
                }
            }
        }

        // None left is the network of the app itself, as when none is named.
        if (networks is YamlMappingNode { Children.Count: 0 } or YamlSequenceNode { Children.Count: 0 })
        {
            service.Children.Remove(key);
        }
    }

    private static void MergeNetworks(YamlMappingNode service, IReadOnlyList<string> networks)
    {
        var key = new YamlScalarNode("networks");
        if (service.Children.TryGetValue(key, out var existing) && existing is YamlMappingNode map)
        {
            foreach (var network in networks.Where(n => !map.Children.ContainsKey(new YamlScalarNode(n))))
            {
                map.Children[new YamlScalarNode(network)] = new YamlMappingNode();
            }

            return;
        }

        var sequence = existing as YamlSequenceNode ?? new YamlSequenceNode();
        var present = sequence.Children.OfType<YamlScalarNode>().Select(s => s.Value).ToHashSet();
        foreach (var network in networks.Where(n => !present.Contains(n)))
        {
            sequence.Add(new YamlScalarNode(network));
        }

        service.Children[key] = sequence;
    }

    /// <summary>
    /// The name of this machine as a container must learn it (<c>extra_hosts</c> to <c>host-gateway</c>): a DNS name of the settings, such as <c>pc-terminal</c> or
    /// <c>server.local</c>, that only the LAN's resolver (or mDNS, which no container asks) knows. Null for none, <c>localhost</c> (inside a container that is the
    /// container itself, and a name Docker may not map) and an IP address (it needs no name).
    /// </summary>
    public static string? HostAlias(string? host)
    {
        var name = host?.Trim().TrimEnd('.');
        return string.IsNullOrEmpty(name) || Uri.CheckHostName(name) != UriHostNameType.Dns
            || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            ? null
            : name.ToLowerInvariant();
    }

    /// <summary>The service names the host itself in <c>extra_hosts</c> (a list of <c>name:address</c>, or a map), so its own answer stays.</summary>
    private static bool HasExtraHost(YamlMappingNode service, string name)
        => service.Children.TryGetValue(new YamlScalarNode("extra_hosts"), out var node) && node switch
        {
            YamlSequenceNode list => list.Children.OfType<YamlScalarNode>().Any(e => (e.Value ?? string.Empty).Split(new[] { ':', '=' }, 2)[0].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)),
            YamlMappingNode map => map.Children.Keys.OfType<YamlScalarNode>().Any(k => string.Equals(k.Value, name, StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };

    private static void AppendToSequence(YamlMappingNode service, string key, string value)
    {
        var node = new YamlScalarNode(key);
        var sequence = service.Children.TryGetValue(node, out var existing) && existing is YamlSequenceNode s ? s : new YamlSequenceNode();
        sequence.Add(new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted });
        service.Children[node] = sequence;
    }

    /// <summary>An extra mount: the external volume under its alias in the top-level <c>volumes</c>, and <c>alias:/path[:ro]</c> in the service's mounts.</summary>
    private static void AddMount(YamlMappingNode root, YamlMappingNode services, AppMount mount, string alias, bool share)
    {
        if (!services.Children.TryGetValue(new YamlScalarNode(mount.Service), out var serviceNode) || serviceNode is not YamlMappingNode service)
        {
            return;
        }

        var key = new YamlScalarNode("volumes");
        var volumes = root.Children.TryGetValue(key, out var existing) && existing is YamlMappingNode map ? map : new YamlMappingNode();
        volumes.Children[new YamlScalarNode(alias)] = new YamlMappingNode
        {
            { "name", new YamlScalarNode(mount.Volume) { Style = ScalarStyle.DoubleQuoted } },
            { "external", new YamlScalarNode("true") },
        };
        root.Children[key] = volumes;

        // Its place is the person's, also when the entry mounts something there (AppMounts.Validate).
        if (service.Children.TryGetValue(key, out var own) && own is YamlSequenceNode mounts)
        {
            foreach (var entry in mounts.Children.Where(m => TargetOf(m) == mount.Path).ToList())
            {
                mounts.Children.Remove(entry);
            }
        }

        var options = (mount.ReadOnly ? "ro" : string.Empty) + (share ? (mount.ReadOnly ? ",nocopy" : "nocopy") : string.Empty);
        AppendToSequence(service, "volumes", $"{alias}:{mount.Path}{(options.Length > 0 ? ":" + options : string.Empty)}");
    }

    /// <summary>The path a mount is at, in its short form (<c>data:/data:ro</c>) or its long one.</summary>
    private static string? TargetOf(YamlNode mount) => AppMounts.NormalizePath(mount switch
    {
        YamlScalarNode { Value: { } text } when text.Split(':') is { Length: >= 2 } parts => parts[1],
        YamlMappingNode map when map.Children.TryGetValue(new YamlScalarNode("target"), out var target) => (target as YamlScalarNode)?.Value,
        _ => null,
    });

    /// <summary>The compose volume <paramref name="folder"/> becomes the external volume <paramref name="external"/>; read-only mounts when the app only reads it.</summary>
    private static void UseVolume(YamlMappingNode root, YamlMappingNode services, CatalogFolder folder, string external, bool share)
    {
        if (root.Children.TryGetValue(new YamlScalarNode("volumes"), out var volumesNode) && volumesNode is YamlMappingNode volumes)
        {
            volumes.Children[new YamlScalarNode(folder.Volume)] = new YamlMappingNode
            {
                { "name", new YamlScalarNode(external) { Style = ScalarStyle.DoubleQuoted } },
                { "external", new YamlScalarNode("true") },
            };
        }

        if (!folder.ReadOnly && !share)
        {
            return;
        }

        foreach (var (_, serviceNode) in services.Children)
        {
            if (serviceNode is not YamlMappingNode service || !service.Children.TryGetValue(new YamlScalarNode("volumes"), out var mountsNode) || mountsNode is not YamlSequenceNode mounts)
            {
                continue;
            }

            for (var i = 0; i < mounts.Children.Count; i++)
            {
                switch (mounts.Children[i])
                {
                    case YamlScalarNode { Value: { } text } when text.Split(':') is { Length: >= 2 } parts && parts[0] == folder.Volume:
                        var options = parts.Length > 2 ? parts[2].Split(',').Where(o => o is not ("rw" or "ro" or "nocopy")).ToList() : [];
                        if (folder.ReadOnly || options.Count == 0 && !share)
                        {
                            options.Insert(0, folder.ReadOnly ? "ro" : "rw");
                        }

                        if (share)
                        {
                            options.Add("nocopy");
                        }

                        mounts.Children[i] = new YamlScalarNode($"{parts[0]}:{parts[1]}:{string.Join(',', options)}") { Style = ScalarStyle.DoubleQuoted };
                        break;
                    case YamlMappingNode map when map.Children.TryGetValue(new YamlScalarNode("source"), out var src) && src is YamlScalarNode { Value: { } name } && name == folder.Volume:
                        if (folder.ReadOnly)
                        {
                            map.Children[new YamlScalarNode("read_only")] = new YamlScalarNode("true");
                        }

                        if (share)
                        {
                            map.Children[new YamlScalarNode("volume")] = new YamlMappingNode { { "nocopy", new YamlScalarNode("true") } };
                        }

                        break;
                }
            }
        }
    }

    /// <summary>A network MatOS made (the shared one, an app's own, a group's) as an external network of the file, under its own name.</summary>
    private static void AddExternalNetwork(YamlMappingNode root, string name)
    {
        var key = new YamlScalarNode("networks");
        var networks = root.Children.TryGetValue(key, out var existing) && existing is YamlMappingNode m ? m : new YamlMappingNode();
        networks.Children[new YamlScalarNode(name)] = new YamlMappingNode
        {
            { "name", name },
            { "external", new YamlScalarNode("true") },
        };
        root.Children[key] = networks;
    }

    /// <summary>
    /// The catalog block of the written file is always <c>x-matos</c>: a catalog copy of Mattiverse (<c>x-mattiverse</c>) gets it renamed in its place, and
    /// with both blocks the old one is dropped (<c>x-matos</c> wins, as in <see cref="CatalogParser"/>).
    /// </summary>
    private static void RenameCatalogBlock(YamlMappingNode root)
    {
        var legacy = new YamlScalarNode(Mattiverse.CatalogBlock);
        if (!root.Children.ContainsKey(legacy))
        {
            return;
        }

        var current = new YamlScalarNode(CatalogParser.Block);
        var hasCurrent = root.Children.ContainsKey(current);
        var children = root.Children.ToList();
        root.Children.Clear();
        foreach (var (key, value) in children)
        {
            if (key.Equals(legacy))
            {
                if (!hasCurrent)
                {
                    root.Children.Add(current, value);
                }
            }
            else
            {
                root.Children.Add(key, value);
            }
        }
    }

    private static void SetMapping(YamlMappingNode root, string key, IReadOnlyDictionary<string, string> values)
    {
        var map = new YamlMappingNode();
        foreach (var (name, value) in values.Where(v => !string.IsNullOrWhiteSpace(v.Value)))
        {
            map.Children[new YamlScalarNode(name)] = new YamlScalarNode(value) { Style = ScalarStyle.DoubleQuoted };
        }

        root.Children[new YamlScalarNode(key)] = map;
    }
}

/// <summary>
/// Who publishes which host port of an app: <see cref="OwnPort"/> false when the reverse proxy routes the app (its web service publishes no port), and the
/// ports of the port routes a proxy serves (published on its route service, <c>routes.service</c> of its catalog entry).
/// </summary>
public sealed record ComposePorts(bool OwnPort, IReadOnlyList<int> RoutePorts)
{
    /// <summary>An app without a proxy: its own port, no routes.</summary>
    public static readonly ComposePorts Own = new(true, []);
}
