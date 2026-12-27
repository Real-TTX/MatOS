using MatOS.Core.Apps;
using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Jobs;
using MatOS.Core.Networks;
using MatOS.Core.Security;
using MatOS.Web.Controls;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Apps;

public class DetailsModel : PageModel
{
    private readonly AppService _apps;
    private readonly CatalogService _catalog;
    private readonly DockerService _docker;
    private readonly RuntimeReader _runtime;
    private readonly MatOSDbContext _db;
    private readonly ComposeRenderer _names;
    private readonly BackupHub _hub;
    private readonly JobService _jobs;
    private readonly ISecretProtector _protector;
    private readonly AppUrls _urls;
    private readonly SystemConfigService _config;
    private readonly FrameProbe _frames;
    private readonly MatOS.Core.Nodes.NodeService _nodes;
    private readonly BindingBroker _broker;
    private readonly AppManifests _manifests;
    private readonly MatOS.Core.Volumes.VolumeService _volumes;
    private readonly MatOS.Core.Networks.NetworkService _networks;

    public DetailsModel(
        AppService apps,
        CatalogService catalog,
        DockerService docker,
        RuntimeReader runtime,
        MatOSDbContext db,
        ComposeRenderer names,
        BackupHub hub,
        JobService jobs,
        ISecretProtector protector,
        AppUrls urls,
        SystemConfigService config,
        FrameProbe frames,
        MatOS.Core.Nodes.NodeService nodes,
        BindingBroker broker,
        AppManifests manifests,
        MatOS.Core.Volumes.VolumeService volumes,
        MatOS.Core.Networks.NetworkService networks)
    {
        _networks = networks;
        _volumes = volumes;
        _nodes = nodes;
        _broker = broker;
        _manifests = manifests;
        _apps = apps;
        _catalog = catalog;
        _docker = docker;
        _runtime = runtime;
        _db = db;
        _names = names;
        _hub = hub;
        _jobs = jobs;
        _protector = protector;
        _urls = urls;
        _config = config;
        _frames = frames;
    }

    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Tab { get; set; }

    /// <summary>The node the app runs on, when there are nodes besides this machine (docs/ARCHITECTURE.md "Nodes"); null otherwise.</summary>
    public string? RunsOn { get; private set; }

    /// <summary>An administrator may move the app to another node.</summary>
    public bool CanMove { get; private set; }

    /// <summary>The container whose log is shown on the Logs tab.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Container { get; set; }

    public InstalledApp App { get; private set; } = null!;
    public CatalogApp? Catalog { get; private set; }
    public AppStatusView Status { get; private set; } = new("unknown", "Unknown");
    public RuntimeInfo Runtime { get; private set; } = new(RuntimeState.Missing, 0, 0, string.Empty);
    public List<ContainerInfo> Containers { get; private set; } = new();
    public string? OpenUrl { get; private set; }

    /// <summary>The app works only over HTTPS (<see cref="CatalogUi.Https"/>) and opens at a plain-HTTP address: no domain behind the reverse proxy.</summary>
    public bool HttpsMissing => Catalog?.Ui?.Https == true && OpenUrl?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>Whether the window of the home screen may show the app (its frame headers, through the route), for the page of MatOS that asks; null: not asked.</summary>
    public FrameCheck? Frame { get; private set; }
    public string InternalAddress { get; private set; } = string.Empty;
    public Job? ActiveJob { get; private set; }

    /// <summary>Where the configuration of this app lives: the stack in MatDock, the route in Matcad, the DNS record in Matddns.</summary>
    public List<EngineLink> EngineLinks { get; private set; } = new();

    public sealed record EngineLink(string Label, string Engine, string Url);

    public List<CredentialLine> Credentials { get; private set; } = new();
    public List<BackupItem> Backups { get; private set; } = new();

    /// <summary>The backup tasks that hold this app (the tab Backups): a plan of its engine of all apps, or one that names it, with the states of /Backups.</summary>
    public List<MatOS.Web.Support.BackupTaskView> ProtectedBy { get; private set; } = new();
    public List<ShareLink> Shares { get; private set; } = new();
    public string LogText { get; private set; } = string.Empty;
    public (string Compose, string Env) Files { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    /// <summary>
    /// The tab that is open. Overview, Logs: everyone; Updates, Backups, Sharing and Compose (the stack's files, the query <c>files</c> as before): an administrator.
    /// </summary>
    public string ActiveTab => Tab switch
    {
        "logs" => "logs",
        // Updates only for an installed app (its tab is drawn only then; Check now posts to a handler that wants one).
        "updates" when User.IsAdmin() && App.Lifecycle == AppLifecycle.Installed => Tab,
        "backups" or "files" or "sharing" or "storage" or "network" when User.IsAdmin() => Tab,
        _ => "overview",
    };

    public TabBarModel Tabs
    {
        get
        {
            string Href(string tab) => tab == "overview" ? $"/Apps/Details?id={Id}" : $"/Apps/Details?id={Id}&tab={tab}";
            TabItem Item(string tab, string title, string icon, string? badge = null) => new() { Title = title, Href = Href(tab), Icon = icon, Active = ActiveTab == tab, Badge = badge };

            var tabs = new List<TabItem> { Item("overview", "Overview", "info") };
            var admin = User.IsAdmin();
            if (admin)
            {
                // An app that describes itself (the platform contract) is managed on a page drawn from its description.
                if (Catalog?.Platform == true)
                {
                    tabs.Add(new() { Title = "Manage", Href = $"/Apps/Manage?id={Id}", Icon = "sliders", Active = false });
                }

                if (App.Lifecycle == AppLifecycle.Installed)
                {
                    tabs.Add(Item("updates", "Updates", "arrow-up", UpdatePending ? "1" : null));
                }

                tabs.Add(Item("backups", "Backups", "save"));
                tabs.Add(Item("storage", "Storage", "hard-drive"));
                tabs.Add(Item("network", "Network", "network"));
            }

            tabs.Add(Item("logs", "Logs", "terminal"));
            if (admin)
            {
                tabs.Add(Item("sharing", "Sharing", "link"));
                tabs.Add(Item("files", "Compose", "file-text"));
            }

            return new TabBarModel { Tabs = tabs };
        }
    }

    /// <summary>An update waits for this app (what the last look found).</summary>
    public bool UpdatePending => UpdateState is { Pending: true };

    /// <summary>The version of the app as it says it (the platform contract), else the tag of its image when that names one (not <c>latest</c>); null otherwise.</summary>
    public string? Version { get; private set; }

    /// <summary>The image of the app's main container (its web service, else its first).</summary>
    public string? Image { get; private set; }

    /// <summary>What the containers of the app use right now (a share of the host and bytes); null while nobody measured it (stopped, or MatDock did not answer).</summary>
    public double? CpuPercent { get; private set; }

    public long? MemoryBytes { get; private set; }

    /// <summary>What the app gets from other apps (its bindings as a consumer, and what its entry asks for that is not bound), in plain words.</summary>
    public List<ConnectionRow> Connections { get; private set; } = new();

    public sealed record ConnectionRow(string Capability, string Label, string Icon, string? Provider);

    public bool CanOpen => App.Lifecycle == AppLifecycle.Installed && App.UiService is not null;
    /// <summary>What was last found about the updates of this app (an administrator's), its own choice and what applies (docs/ARCHITECTURE.md "The updates of the apps").</summary>
    public MatOS.Core.Updates.AppUpdateState? UpdateState { get; private set; }

    public string UpdatePolicy { get; private set; } = MatOS.Core.Updates.AppUpdatePolicy.Default;

    public string UpdateEffective { get; private set; } = MatOS.Core.Updates.AppUpdatePolicy.Notify;

    /// <summary>The automatic updates of MatOS (off, apps, all): what the default choice of an app follows.</summary>
    public string AutomaticMode { get; private set; } = MatOS.Core.Updates.UpdateMode.Off;

    /// <summary>The choice posted by the form of the automatic updates of this app.</summary>
    [BindProperty]
    public string? Policy { get; set; }

    /// <summary>Looks for updates of this app now (a job of the app: the page follows it and shows what was found).</summary>
    public async Task<IActionResult> OnPostCheckUpdatesAsync()
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        var app = await _apps.GetAsync(Id, HttpContext.RequestAborted);
        if (app is null || app.Lifecycle != AppLifecycle.Installed)
        {
            return NotFound();
        }

        if (await _jobs.GetActiveAsync(app.Id, HttpContext.RequestAborted) is null)
        {
            await _jobs.EnqueueAsync(JobKind.Update, MatOS.Core.Updates.AppUpdateService.CheckJobTitle, app,
                MatOS.Core.Updates.AppUpdateService.CheckJob([app.Id]), HttpContext.RequestAborted);
        }

        return RedirectToPage(null, null, new { id = app.Id, tab = "updates" }, "app-updates");
    }

    /// <summary>Saves what the automatic updates do with this app.</summary>
    public async Task<IActionResult> OnPostUpdatePolicyAsync([FromServices] MatOS.Core.Updates.AppUpdateService updates)
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        if (await _apps.GetAsync(Id, HttpContext.RequestAborted) is not { } app)
        {
            return NotFound();
        }

        await updates.SetPolicyAsync(app.Id, Policy, HttpContext.RequestAborted);
        StatusMessage = $"Automatic updates of {app.Name}: {MatOS.Core.Updates.AppUpdatePolicy.Label(Policy)}.";
        return RedirectToPage(null, null, new { id = app.Id, tab = "updates" }, "app-updates");
    }

    /// <summary>Where the app keeps its data (the tab Storage).</summary>
    public List<MatOS.Core.Volumes.AppStorageRow> Storage { get; private set; } = [];

    /// <summary>Why the volumes of the app's node cannot be asked for now (it is not online), or null: the tab Storage says so instead of sizes.</summary>
    public string? StorageProblem { get; private set; }

    /// <summary>The query that names the app's node on the pages of the volumes and Files (<c>&amp;node=&lt;id&gt;</c>), empty on this machine.</summary>
    public string NodeQuery => App.NodeId is { } node ? "&node=" + node.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    /// <summary>The tab Network (docs/ARCHITECTURE.md "Networks"): its networks, whom it reaches, its choice; null before the tab is read.</summary>
    public NetworkTabView? Network { get; private set; }

    /// <summary>The boxes of the choice of networks the tab posts.</summary>
    [BindProperty]
    public NetworkInput Net { get; set; } = new();

    /// <summary>
    /// Saves which networks the app is on and queues the job that applies it (the system parts that follow it first, then the app). A refusal comes back as the
    /// message of the page.
    /// </summary>
    public async Task<IActionResult> OnPostNetworksAsync()
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        var ct = HttpContext.RequestAborted;
        if (await _apps.GetAsync(Id, ct) is not { } app)
        {
            return NotFound();
        }

        if (await _jobs.GetActiveAsync(app.Id, ct) is not null)
        {
            TempData["IsError"] = true;
            StatusMessage = $"A task of {app.Name} is running: change its networks when it is done.";
            return RedirectToPage(null, null, new { id = app.Id, tab = "network" }, "app-network");
        }

        var choice = Net.ToChoice();
        var previous = AppNetworks.Format(AppNetworks.ChoiceOf(app.VariablesJson));
        var errors = await _apps.SetNetworksAsync(app.Id, choice, ct);
        if (errors.Count > 0)
        {
            TempData["IsError"] = true;
            StatusMessage = string.Join(" ", errors);
            this.AuditFailed("app.networks", app.Slug, StatusMessage);
            return RedirectToPage(null, null, new { id = app.Id, tab = "network" }, "app-network");
        }

        var jobId = await _jobs.EnqueueAsync(JobKind.Network, $"Networks of {app.Name}: {AppNetworks.Describe(choice, await _networks.GroupsAsync(ct))}", app,
            AppJobs.Networks(app.Id, previous), ct);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    /// <summary>What the tab Network shows.</summary>
    private async Task<NetworkTabView> NetworkTabAsync(CancellationToken ct)
    {
        var unavailable = await _networks.UnavailableAsync(ct);
        var groups = await _networks.GroupsAsync(ct);
        var plan = await _networks.PlanAsync(ct);
        var apps = await _db.InstalledApps.AsNoTracking().OrderBy(a => a.Name).ToListAsync(ct);
        var naming = _networks.Naming;
        var choice = AppNetworks.ChoiceOf(App.VariablesJson);
        Net = NetworkInput.From(choice);

        var rows = new List<NetworkTabRow>();
        if (App.NodeId is not null)
        {
            // On a node (docs/ARCHITECTURE.md "Networks", "Nodes"): the networks of its choice there, no system part joins them.
            rows.AddRange(plan.Of(App.Id).Select(n => new NetworkTabRow(n, NetworkService.LabelOf(n, naming, groups, apps), null)));
        }
        else
        {
            var chosen = plan.Chosen.GetValueOrDefault(App.Id) ?? [naming.Shared];
            var bindings = await _db.AppBindings.AsNoTracking().Where(b => b.ProviderAppId == App.Id).Select(b => b.ConsumerAppId).ToListAsync(ct);
            foreach (var network in plan.Of(App.Id))
            {
                // Why it is there: its own choice, else the apps that use it on that network (the hub rule).
                var because = chosen.Contains(network)
                    ? null
                    : apps.Where(a => a.Id != App.Id && (plan.Chosen.GetValueOrDefault(a.Id)?.Contains(network) ?? false)
                                      && (bindings.Contains(a.Id) || (App.Role == AppRoles.Proxy && a.UiService is not null)))
                        .Select(a => a.Name).ToList();
                rows.Add(new NetworkTabRow(network, NetworkService.LabelOf(network, naming, groups, apps), because));
            }
        }

        // Only apps of its computer: an app on another computer is reached at the address of its node and its port.
        var reaches = plan.Reaches(App.Id)
            .Select(r => (App: apps.FirstOrDefault(a => a.Id == r.App), r.Through))
            .Where(r => r.App is not null)
            .Select(r => new NetworkReachRow(r.App!, r.Through.Select(n => NetworkService.LabelOf(n, naming, groups, apps)).ToList()))
            .OrderBy(r => r.App.IsCore ? 0 : 1).ThenBy(r => r.App.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        // Without MatDock's networks the choice can still go back to All apps (an app that chose before MatDock was put back); not on a node, where every network is MatDock's.
        return new NetworkTabView(unavailable, groups, rows, reaches, choice,
            !App.IsCore && Catalog is { Core: false } && (unavailable is null || (!choice.IsDefault && App.NodeId is null)),
            await _apps.StackChangedAsync(App, ct), await NotAppliedAsync(plan, groups, apps, ct));
    }

    /// <summary>
    /// What the page says when the app is not deployed on the networks of the plan (its choice was saved but never applied, a deploy fell back to All apps): read from
    /// its stack in the engine, so the tab never shows an isolation that is not there. Null while a task of the app runs, or when it is right or cannot be read.
    /// </summary>
    private async Task<string?> NotAppliedAsync(NetworkPlan plan, IReadOnlyCollection<NetworkGroup> groups, IReadOnlyCollection<InstalledApp> apps, CancellationToken ct)
    {
        if (App.Lifecycle != AppLifecycle.Installed || await _jobs.GetActiveAsync(App.Id, ct) is not null
            || await _apps.DeployedNetworksAsync(App, plan.Of(App.Id), ct) is not { } deployed || deployed.SetEquals(plan.Of(App.Id)))
        {
            return null;
        }

        var naming = _networks.Naming;
        var now = deployed.Count == 0 ? "a network of its own on its node" : string.Join(", ", deployed.Select(n => NetworkService.LabelOf(n, naming, groups, apps)));
        return $"Not applied yet: {App.Name} is deployed on {now} now, not on what is shown below. Save its networks to apply them.";
    }

    /// <summary>The choices of the catalog's home.extras the person ticked (the card "On the home screen").</summary>
    [BindProperty]
    public List<string> HomeExtras { get; set; } = new();

    /// <summary>
    /// Saves which launchers of the catalog's home.extras start on the home screen (docs/CATALOG.md "Choices for the home screen"). Only MatOS reads it: nothing is
    /// deployed again. An icon the person already put on a page stays there.
    /// </summary>
    public async Task<IActionResult> OnPostHomeExtrasAsync()
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        if (await _apps.GetAsync(Id, HttpContext.RequestAborted) is not { } app)
        {
            return NotFound();
        }

        var changed = await _apps.SetHomeExtrasAsync(app.Id, HomeExtras, HttpContext.RequestAborted);
        if (changed is null)
        {
            return NotFound();
        }

        this.Audit("app.home", app.Slug, changed);
        StatusMessage = $"{app.Name} on the home screen: {changed}.";
        return RedirectToPage(null, null, new { id = app.Id }, "app-home");
    }

    /// <summary>The choices of the catalog's home.extras and whether each is on now.</summary>
    public IReadOnlyList<(CatalogHomeExtra Extra, bool On)> HomeChoices
        => Catalog?.Home?.Extras is { Count: > 0 } extras
            ? extras.Select(e => (e, MatOS.Core.Catalog.HomeExtras.Chosen(e, MatOS.Core.Catalog.HomeExtras.Read(App.VariablesJson)))).ToList()
            : [];

    public bool IsBusy => App.Lifecycle is AppLifecycle.Installing or AppLifecycle.Removing || ActiveJob is not null;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        if (User.IsAdmin())
        {
            Credentials = AppCredentials.Deserialize(App.CredentialsJson, _protector);
        }

        var nodes = await _nodes.ChoicesAsync(ct);
        if (App.NodeId is not null || nodes.Any(n => !n.IsLocal))
        {
            RunsOn = await _nodes.NameOfAsync(App.NodeId, ct);
            CanMove = User.IsAdmin() && nodes.Count > 1 && AppService.CannotMove(App, Catalog) is null;
        }

        var main = Containers.FirstOrDefault(c => c.Service == App.UiService) ?? Containers.FirstOrDefault();
        Image = main?.Image;
        Version = AppVersionOf.Of(await _manifests.GetAsync(App, ct: ct), Image);

        switch (ActiveTab)
        {
            case "overview":
                await LoadUsageAsync(ct);
                Connections = await ConnectionsAsync(ct);
                break;
            case "logs":
                var container = Containers.FirstOrDefault(c => c.Name == Container) ?? Containers.FirstOrDefault();
                Container = container?.Name;
                LogText = container is null ? "The app has no containers." : await _runtime.GetLogsAsync(container.Name, 400, ct, App.NodeId);
                break;
            case "backups" when User.IsAdmin():
                // The same tasks, rules and states as /Backups (docs/ARCHITECTURE.md "Backup tasks"): a plan of the app's engine that holds it.
                var board = await MatOS.Web.Support.BackupBoard.LoadAsync(HttpContext.RequestServices, ct);
                Backups = board.Items.Where(b => b.AppSlug == App.Slug && !b.IsVolume).Take(50).ToList();
                ProtectedBy = board.TasksOf(App);
                break;
            case "files" when User.IsAdmin():
                var stack = await _apps.ReadStackAsync(App, ct);
                Files = stack is null ? (string.Empty, string.Empty) : (stack.Compose, MaskSecrets(stack.Env));
                break;
            case "storage" when User.IsAdmin():
                // docs/ARCHITECTURE.md "The page of an app": where it keeps its data, how big, how much is free; changed on the page Data folders.
                // On another node everything is asked there (docs/ARCHITECTURE.md "Nodes"); a node that is not online is not asked.
                StorageProblem = await _volumes.NodeProblemAsync(App.NodeId, ct);
                Storage = Catalog is null ? [] : await _volumes.StorageOfAsync(App, Catalog, ct);
                break;
            case "network" when User.IsAdmin():
                // docs/ARCHITECTURE.md "Networks": its networks, whom it reaches directly, and its choice.
                Network = await NetworkTabAsync(ct);
                break;
            case "sharing" when User.IsAdmin():
                Shares = await _db.ShareLinks.AsNoTracking().Where(s => s.AppId == App.Id).OrderByDescending(s => s.CreateDate).ToListAsync(ct);
                break;
        }

        return Page();
    }

    public Task<IActionResult> OnPostStartAsync() => LifecycleAsync("start", "Start");

    public Task<IActionResult> OnPostStopAsync() => LifecycleAsync("stop", "Stop");

    public Task<IActionResult> OnPostRestartAsync() => LifecycleAsync("restart", "Restart");

    /// <summary>Runs the install again for an app whose install (or restore) failed: pull, start, wait, set up.</summary>
    public async Task<IActionResult> OnPostRetryAsync()
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        var app = await _apps.GetAsync(Id, HttpContext.RequestAborted);
        if (app is null || app.Lifecycle != AppLifecycle.Failed)
        {
            return NotFound();
        }

        app.Lifecycle = AppLifecycle.Installing;
        app.StatusMessage = null;
        await _db.SaveChangesAsync(HttpContext.RequestAborted);

        var jobId = await _jobs.EnqueueAsync(JobKind.Install, $"Install {app.Name} (retry)", app, AppJobs.Install(app.Id), HttpContext.RequestAborted);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    public async Task<IActionResult> OnPostDeleteShareAsync(long shareId)
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        var link = await _db.ShareLinks.FirstOrDefaultAsync(s => s.Id == shareId && s.AppId == Id, HttpContext.RequestAborted);
        if (link is not null)
        {
            _db.ShareLinks.Remove(link);
            await _db.SaveChangesAsync(HttpContext.RequestAborted);
            StatusMessage = "The link no longer works.";
        }

        return RedirectToPage(new { id = Id, tab = "sharing" });
    }

    public string ShareUrl(ShareLink link) => $"{Request.Scheme}://{Request.Host}/s/{link.Token}";

    private async Task<IActionResult> LifecycleAsync(string command, string label)
    {
        if (!User.IsAdmin())
        {
            return Forbid();
        }

        var app = await _apps.GetAsync(Id, HttpContext.RequestAborted);
        if (app is null)
        {
            return NotFound();
        }

        var jobId = await _jobs.EnqueueAsync(Enum.Parse<JobKind>(label), $"{label} {app.Name}", app, AppJobs.Lifecycle(app.Id, command), HttpContext.RequestAborted);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    private async Task<bool> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        var app = await _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == Id, ct);
        if (app is null)
        {
            return false;
        }

        App = app;
        Catalog = _catalog.Get(app.CatalogId);
        Containers = await _runtime.ListContainersAsync(app.Slug, ct);
        Runtime = DockerService.Summarize(Containers);
        Status = AppStatus.Of(app, Runtime);
        OpenUrl = await _urls.OpenUrlAsync(app, Request, ct);
        Frame = OpenUrl is not null && app.Lifecycle == AppLifecycle.Installed ? await _frames.CheckAsync(app, OpenUrl, $"{Request.Scheme}://{Request.Host}", ct) : null;
        InternalAddress = app.UiService is null ? string.Empty : $"{_names.UiHost(app)}:{app.UiPort}";
        ActiveJob = await _jobs.GetActiveAsync(app.Id, ct);
        if (User.IsAdmin())
        {
            var updates = (await _config.GetAsync(ct)).Updates;
            UpdateState = updates.Apps.GetValueOrDefault(MatOS.Core.Updates.AppUpdatePolicy.Key(app.Id));
            UpdatePolicy = MatOS.Core.Updates.AppUpdatePolicy.Normalize(updates.AppPolicies.GetValueOrDefault(MatOS.Core.Updates.AppUpdatePolicy.Key(app.Id)));
            UpdateEffective = MatOS.Core.Updates.AppUpdatePolicy.Effective(updates, app.Id);
            AutomaticMode = updates.EffectiveMode;
            EngineLinks = await FindEngineLinksAsync(app, ct);
        }

        return true;
    }

    /// <summary>
    /// The engines keep the configuration of the app: this links to where it can be seen and changed. The pages of the engines are
    /// the lists (stacks, routes, domains); what MatOS wrote there is marked "Managed by matos".
    /// </summary>
    private async Task<List<EngineLink>> FindEngineLinksAsync(InstalledApp app, CancellationToken ct)
    {
        var ids = EngineIds.All.ToArray();
        var engines = await _db.InstalledApps.AsNoTracking()
            .Where(a => ids.Contains(a.CatalogId) && a.Lifecycle == AppLifecycle.Installed)
            .ToListAsync(ct);

        async Task<string?> UrlAsync(string engineId, string path)
        {
            var engine = engines.FirstOrDefault(a => a.CatalogId == engineId);
            var url = engine is null ? null : await _urls.OpenUrlAsync(engine, Request, ct);
            return url is null ? null : url.TrimEnd('/') + path;
        }

        var links = new List<EngineLink>();
        if (app.Engine == EngineIds.MatDock && await UrlAsync(EngineIds.MatDock, "/Stacks") is { } stacks)
        {
            links.Add(new EngineLink("Stack", "MatDock", stacks));
        }

        if (!string.IsNullOrEmpty(app.PublicUrl) && await UrlAsync(EngineIds.Matcad, "/Routes") is { } routes)
        {
            links.Add(new EngineLink("Route and certificate", "Matcad", routes));
        }

        if (!string.IsNullOrEmpty(app.PublicUrl) && (await _config.GetAsync(ct)).Dns.IsConfigured && await UrlAsync(EngineIds.Matddns, "/Domains") is { } domains)
        {
            links.Add(new EngineLink("DNS record", "Matddns", domains));
        }

        return links;
    }

    /// <summary>What the running containers of the app use, from the Task Manager's reading (MatDock); nothing when it was not measured.</summary>
    private async Task LoadUsageAsync(CancellationToken ct)
    {
        if (!Containers.Any(c => c.IsRunning))
        {
            return;
        }

        var (tasks, measured) = await _runtime.ListTasksAsync(ct, App.NodeId);
        var own = tasks.Where(t => t.Own && t.Container.Instance == App.Slug && t.CpuPercent is not null).ToList();
        if (!measured || own.Count == 0)
        {
            return;
        }

        CpuPercent = own.Sum(t => t.CpuPercent ?? 0);
        MemoryBytes = own.Sum(t => t.MemoryBytes ?? 0);
    }

    /// <summary>The bindings of the app as a consumer, then what its entry consumes that nothing provides yet.</summary>
    private async Task<List<ConnectionRow>> ConnectionsAsync(CancellationToken ct)
    {
        var bound = await _broker.ListAsync(App, ct);
        var rows = bound.Select(b => new ConnectionRow(b.Capability, CapabilityNames.Label(b.Capability), CapabilityNames.Icon(b.Capability), b.Provider)).ToList();
        foreach (var wanted in Catalog?.Consumes ?? [])
        {
            if (rows.All(r => r.Capability != wanted.Capability))
            {
                rows.Add(new ConnectionRow(wanted.Capability, CapabilityNames.Label(wanted.Capability), CapabilityNames.Icon(wanted.Capability), null));
            }
        }

        return rows;
    }

    /// <summary>The <c>.env</c> of an app holds its secrets; the page shows the keys and hides the values of secret variables.</summary>
    private string MaskSecrets(string env)
    {
        var secretKeys = Catalog?.Variables.Where(v => v.IsSecret).Select(v => v.Key).ToHashSet() ?? [];
        var lines = env.Split('\n').Select(line =>
        {
            var eq = line.IndexOf('=');
            return eq > 0 && secretKeys.Contains(line[..eq].Trim()) ? line[..(eq + 1)] + "'••••••••'" : line;
        });
        return string.Join('\n', lines);
    }
}

/// <summary>One network of an app on its tab Network: the Docker name, what it is in words, and the apps it joined it for (null: its own choice).</summary>
public sealed record NetworkTabRow(string Network, string Label, IReadOnlyList<string>? For);

/// <summary>An app the app reaches directly, and on which networks.</summary>
public sealed record NetworkReachRow(InstalledApp App, IReadOnlyList<string> Through);

/// <summary>
/// The tab Network of an app: why networks cannot be chosen (null when they can), the groups, its networks, whom it reaches, its choice, whether the choice can be
/// changed here (an app on this machine, no engine) and whether its stack was changed by hand in MatDock.
/// </summary>
public sealed record NetworkTabView(
    string? Unavailable,
    IReadOnlyList<NetworkGroup> Groups,
    IReadOnlyList<NetworkTabRow> Networks,
    IReadOnlyList<NetworkReachRow> Reaches,
    NetworkChoice Choice,
    bool CanChange,
    bool StackChanged,
    string? NotApplied = null);
