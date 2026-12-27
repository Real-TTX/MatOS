using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Security;
using MatOS.Core.Volumes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;

namespace MatOS.Core.Apps;

/// <summary>
/// Takes the stacks that MatDock has for MatOS (<c>managedBy: matos</c>) and that MatOS does not know back as apps. That is
/// what happens after a backup was restored in MatDock, or when MatOS's database was lost: the stack still carries everything
/// (the catalog block, the compose, the variables), so nothing has to be entered again.
/// </summary>
/// <remarks>Only the stack says where the data lies: a volume may be named in MatDock by hand, which the <c>.env</c> does not know.</remarks>
public sealed class AppReconciler
{
    private readonly MatOSDbContext _db;
    private readonly MatDockClient _matdock;
    private readonly MatDockEngine _engine;
    private readonly CatalogService _catalog;
    private readonly ISecretProtector _protector;
    private readonly PortPlanner _ports;
    private readonly MatcadClient _matcad;
    private readonly string _prefix;

    private readonly ILogger<AppReconciler> _logger;

    public AppReconciler(
        MatOSDbContext db,
        MatDockClient matdock,
        MatDockEngine engine,
        CatalogService catalog,
        ISecretProtector protector,
        IOptions<MatOSOptions> options,
        MatOS.Core.Nodes.NodeService nodes,
        PortPlanner ports,
        MatcadClient matcad,
        ILogger<AppReconciler> logger)
    {
        _ports = ports;
        _matcad = matcad;
        _logger = logger;
        _nodes = nodes;
        _db = db;
        _matdock = matdock;
        _engine = engine;
        _catalog = catalog;
        _protector = protector;
        _prefix = options.Value.ProjectPrefix + "-";
    }

    private readonly MatOS.Core.Nodes.NodeService _nodes;

    /// <summary>
    /// Takes the apps over (of this machine and of every node that is online: docs/ARCHITECTURE.md "Nodes"). A node or a stack MatDock does not answer for right now is a
    /// line of the log and makes the answer incomplete: the others are taken over, and the next run takes it.
    /// </summary>
    public async Task<Reconciliation> ReconcileAsync(Action<string> log, CancellationToken ct = default)
    {
        if (!await _engine.IsAvailableAsync(ct))
        {
            return new Reconciliation(0, Complete: true);
        }

        var known = (await _db.InstalledApps.Select(a => a.Slug).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        // A stack that is there and was not taken over: one of the same name elsewhere is what a move left behind, never the app.
        var left = new HashSet<string>(StringComparer.Ordinal);
        var fresh = new HashSet<string>(StringComparer.Ordinal);
        var adopted = 0;
        var complete = true;
        var places = new List<(long? Node, string? Address)> { (null, null) };
        places.AddRange((await _nodes.ListAsync(ct)).Where(n => !n.IsLocal && n.IsOnline && n.Host is not null).Select(n => ((long?)n.Id, n.Host)));
        foreach (var (node, address) in places)
        {
            List<string> names;
            try
            {
                names = await _matdock.ListManagedStackNamesAsync(ct, node);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "MatDock did not list the stacks of {Place}", address ?? "this machine");
                log($"Warning: MatDock did not list the stacks of {address ?? "this machine"}: {ex.Message}");
                complete = false;
                if (node is null)
                {
                    // Nor is it known then which stacks of the nodes are only what a move left behind.
                    break;
                }

                continue;
            }

            foreach (var name in names)
            {
                if (!name.StartsWith(_prefix, StringComparison.Ordinal) || known.Contains(name[_prefix.Length..]) || left.Contains(name[_prefix.Length..]))
                {
                    continue;
                }

                var slug = name[_prefix.Length..];
                string? problem = null;
                InstalledApp? app;
                try
                {
                    if (await _matdock.GetStackAsync(name, slug, ct, node) is not { } spec)
                    {
                        continue; // removed since the list was read
                    }

                    app = Adopt(spec, out problem);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
                {
                    _logger.LogWarning(ex, "MatDock did not give the stack {Stack}", name);
                    app = null;
                    problem = ex.Message;
                    complete = false;
                }

                if (app is null)
                {
                    left.Add(slug);
                    log($"The stack '{name}' in MatDock cannot be taken over as an app and is left alone: {problem}");
                    continue;
                }

                app.NodeId = node;
                app.NodeAddress = address;
                known.Add(slug);

                app.SortOrder = known.Count + adopted;
                _db.InstalledApps.Add(app);
                adopted++;
                fresh.Add(slug);
                log($"Took {app.Name} over from MatDock{(node is null ? string.Empty : $" (on node {address})")}.");
            }
        }

        if (adopted > 0)
        {
            await _db.SaveChangesAsync(ct);
        }

        return new Reconciliation(adopted, complete, (await GivePortsAsync(log, ct)).Count(slug => !fresh.Contains(slug)));
    }

    /// <summary>
    /// An app the reverse proxy serves publishes no port of its own (<see cref="ComposePorts"/>), so its stack does not say which one it has, and without one the app
    /// has no address: it gets the port the proxy still serves it on, else a free one as at an install. That goes for every app without a port, also for one an
    /// earlier MatOS took back. Returns the slugs of the apps that got one.
    /// </summary>
    private async Task<List<string>> GivePortsAsync(Action<string> log, CancellationToken ct)
    {
        var apps = await _db.InstalledApps
            .Where(a => a.Lifecycle == AppLifecycle.Installed && a.UiService != null && a.UiPort != null && a.HostPort == null)
            .OrderBy(a => a.SortOrder)
            .ToListAsync(ct);
        if (apps.Count == 0)
        {
            return [];
        }

        var served = new Dictionary<string, int>();
        try
        {
            served = await _matcad.IsInstalledAsync(ct) ? await _matcad.ListPortBindingsAsync(ct) : served;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Matcad did not say on which ports it serves the apps");
            log($"Warning: Matcad did not say on which ports it serves the apps, so they get free ones: {ex.Message}");
        }

        var taken = (await _db.InstalledApps.Where(a => a.HostPort != null).Select(a => a.HostPort!.Value).ToListAsync(ct)).ToHashSet();
        foreach (var app in apps)
        {
            app.HostPort = served.TryGetValue(app.Slug, out var port) && taken.Add(port) ? port : null;
        }

        await _db.SaveChangesAsync(ct);
        foreach (var app in apps.Where(a => a.HostPort is null))
        {
            try
            {
                app.HostPort = await _ports.PlanHostPortAsync(_catalog.Get(app.CatalogId)?.Ui?.HostPort, ProxyPublisher.SelfPort(), ct, app.NodeId);
                await _db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException && !ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "{App} has no port", app.Slug);
                log($"Warning: {app.Name} has no port to be opened on: {ex.Message}");
            }
        }

        var given = apps.Where(a => a.HostPort is not null).ToList();
        given.ForEach(a => log($"{a.Name} is served on port {a.HostPort}."));
        return given.ConvertAll(a => a.Slug);
    }

    /// <summary>The app a stack describes, or null with what is wrong with it: one stack that cannot be read never keeps the others from being taken back.</summary>
    private InstalledApp? Adopt(StackSpec spec, out string? problem)
    {
        problem = null;
        var env = EnvFileParser.Parse(spec.Env);
        var variables = env.Where(kv => !EnvFileParser.IsBuiltIn(kv.Key)).ToDictionary(kv => kv.Key, kv => kv.Value);

        try
        {
            // The stack's own x-matos block describes the app; the live catalog entry (if it still exists) wins for the questions.
            var fromStack = CatalogParser.Parse(spec.Compose, spec.Name, deployed: true);
            var catalog = _catalog.Get(fromStack.Id) ?? fromStack;
            foreach (var (volume, name) in fromStack.DeployedOn)
            {
                // Only the data folders, those of the entry or with a value in the .env: a volume the entry has external itself, and a further folder of the person
                // (AppMounts), are none. In doubt the .env counts: my-data and my_data have one key, so which of them its value is for cannot be told.
                var key = FolderKeys.Of(volume);
                var known = variables.ContainsKey(key);
                if (name is null
                    || !(known || (name.Length > 0 && catalog.Folders.Any(f => f.Volume == volume)))
                    || fromStack.DeployedOn.Keys.Count(v => FolderKeys.Of(v) == key) > 1
                    || (catalog != fromStack && name.Length > 0 && catalog.DeployedOn.GetValueOrDefault(volume) == name))
                {
                    continue;
                }

                // Without the volume the next deployment would put the app on an empty one of its own.
                var chosen = EnvSubstitution.Apply(name, env);
                variables[key] = chosen.Length == 0 && name.Length == 0 || VolumePaths.IsVolumeName(chosen)
                    ? chosen
                    : throw new FormatException($"{spec.Name}: the volume '{volume}' lies on '{chosen}', which is not a name of a volume.");
            }

            return new InstalledApp
            {
                Slug = spec.Slug,
                CatalogId = catalog.Id,
                Name = ReadName(spec.Compose) ?? catalog.Name,
                Role = catalog.Role,
                IsCore = catalog.Core,
                SourceId = catalog.SourceId,
                SourceName = catalog.SourceName,
                ProjectName = spec.Name,
                UiService = catalog.Ui?.Service,
                UiPort = catalog.Ui?.Port,
                UiPath = catalog.Ui?.Path,
                HostPort = catalog.Ui is null ? null : ReadHostPort(spec.Compose, catalog.Ui.Service, catalog.Ui.Port),
                Lifecycle = AppLifecycle.Installed,
                Engine = "matdock",
                ComposeSha = ComposeHash.Of(spec.Compose),
                VariablesJson = AppVariables.Serialize(catalog, variables, _protector),
                CredentialsJson = AppCredentials.Serialize(AppCredentials.Build(catalog, variables), _protector),
            };
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _logger.LogWarning(ex, "The stack {Stack} of MatDock does not describe an app of MatOS: it is not taken over", spec.Name);
            problem = ex.Message;
            return null;
        }
    }

    /// <summary>The display name MatOS wrote into the <c>x-matdock</c> block (the user may have renamed the app).</summary>
    private static string? ReadName(string compose)
    {
        var root = YamlText.Deserialize<Dictionary<string, object>>(new DeserializerBuilder().Build(), compose);
        return root.TryGetValue("x-matdock", out var block) && block is IDictionary<object, object> map && map.TryGetValue("name", out var name)
            ? name?.ToString()
            : null;
    }

    private static int? ReadHostPort(string compose, string service, int containerPort)
    {
        var root = YamlText.Deserialize<Dictionary<string, object>>(new DeserializerBuilder().Build(), compose);
        if (!root.TryGetValue("services", out var servicesNode) || servicesNode is not IDictionary<object, object> services ||
            !services.TryGetValue(service, out var serviceNode) || serviceNode is not IDictionary<object, object> svc ||
            !svc.TryGetValue("ports", out var portsNode) || portsNode is not IList<object> ports)
        {
            return null;
        }

        foreach (var port in ports.Select(p => p?.ToString() ?? string.Empty))
        {
            var parts = port.Split(':');
            if (parts.Length >= 2 && parts[^1].Split('/')[0] == containerPort.ToString() && int.TryParse(parts[^2], out var host))
            {
                return host;
            }
        }

        return null;
    }
}

/// <summary>
/// What a run of <see cref="AppReconciler"/> did: how many apps it took over, whether MatDock answered for every stack, and how many apps MatOS knew already got the
/// port they had none of (<see cref="Changed"/>: there is something to connect).
/// </summary>
public sealed record Reconciliation(int Adopted, bool Complete, int Repaired = 0)
{
    public bool Changed => Adopted + Repaired > 0;
}
