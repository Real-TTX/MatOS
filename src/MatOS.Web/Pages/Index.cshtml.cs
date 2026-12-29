using MatOS.Core.Apps;
using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages;

/// <summary>The home screen: a launcher with the installed apps as icons, a few widgets, and the parts of MatOS as apps (on the screen and in the dock).</summary>
public class IndexModel : PageModel
{
    /// <summary>A backup older than this is worth a look (the widget turns amber).</summary>
    public static readonly TimeSpan BackupIsOld = TimeSpan.FromDays(7);

    private readonly AppService _apps;
    private readonly SystemConfigService _config;
    private readonly JobService _jobs;
    private readonly RuntimeReader _docker;
    private readonly BackupService _backups;
    private readonly BackupHub _backupHub;
    private readonly CatalogService _catalog;
    private readonly AppUrls _urls;
    private readonly EngineOverview _engines;
    private readonly HomeContributions _home;
    private readonly UserService _users;
    private readonly MatOS.Core.Integrations.PersonAccess _person;
    private readonly MatOS.Core.Setup.SetupService _setup;
    private readonly MatOS.Core.Setup.GettingStartedService _start;

    public IndexModel(AppService apps, SystemConfigService config, JobService jobs, RuntimeReader docker, BackupService backups, BackupHub backupHub, CatalogService catalog, AppUrls urls, EngineOverview engines, HomeContributions home, UserService users,
        MatOS.Core.Integrations.PersonAccess person, MatOS.Core.Setup.SetupService setup, MatOS.Core.Setup.GettingStartedService start)
    {
        _start = start;
        _home = home;
        _users = users;
        _person = person;
        _setup = setup;
        _backupHub = backupHub;
        _engines = engines;
        _apps = apps;
        _config = config;
        _jobs = jobs;
        _docker = docker;
        _backups = backups;
        _catalog = catalog;
        _urls = urls;
    }

    /// <summary>An installed app on the home screen.</summary>
    /// <param name="App">The app.</param>
    /// <param name="Status">Its state (the badge on the corner).</param>
    /// <param name="Window">What the window of the home screen shows: the app in its frame (<c>/Apps/Open</c>), or its details when it has no web page or is not installed.</param>
    /// <param name="Tab">The address of the app itself, for a new tab (the default of an app), or <c>null</c> when it has none.</param>
    /// <param name="Details">Its page in MatOS.</param>
    /// <param name="Manage">Its page Manage, for an administrator and only for an app of the platform contract (any other has nothing to manage there), or <c>null</c>.</param>
    public sealed record Tile(InstalledApp App, AppStatusView Status, string Window, string? Tab, string Details, string? Manage);

    public string? IconOf(InstalledApp app) => _catalog.IconOf(app.CatalogId);

    /// <summary>The apps and engines with an update that waits (an administrator's home screen only): their icon has a mark (docs/ARCHITECTURE.md "The updates of the apps").</summary>
    public HashSet<long> UpdatesWaiting { get; private set; } = [];

    public bool HasUpdate(InstalledApp? app) => app is not null && UpdatesWaiting.Contains(app.Id);

    public SystemConfig Config { get; private set; } = new();
    public List<Tile> Tiles { get; private set; } = new();
    public DockerEngineInfo Engine { get; private set; } = new(false, null, string.Empty, string.Empty, 0, 0, 0, 0, 0);
    public int Running { get; private set; }
    public int ActiveJobs { get; private set; }
    public DateTime? LastBackup { get; private set; }
    public bool Busy => Tiles.Any(t => t.App.Lifecycle is AppLifecycle.Installing or AppLifecycle.Removing);

    /// <summary>
    /// The first start, for the widget Setup (an administrator's): null until the way to the apps is confirmed (also while only the first engines run, phase
    /// 1: the widget leads to the choices while the setup is not done), else its progress; the widget leads back to the progress screen while it works or a
    /// line failed, and goes once all is done.
    /// </summary>
    public MatOS.Core.Setup.SetupProgressView? SetupProgress { get; private set; }

    /// <summary>
    /// The widget Setup is on the home screen: nothing chosen yet, the run in phase 1 (the first engines, the way to the apps not confirmed), or the first start
    /// still works or has lines to try again.
    /// </summary>
    public bool SetupOpen => SetupProgress is { } p ? !p.Finished || p.AnyFailed || ShowChecklist : !Config.WizardCompleted || (Config.Setup is not null && !MatOS.Core.Setup.SetupPlan.Continued(Config.Setup));

    /// <summary>
    /// The widget Setup leads to the list "Getting started" (<c>/Start</c>, in a window): the first start is over without a failed line, it was a run of the
    /// assistant in two phases, and the list is not hidden (<see cref="MatOS.Core.Setup.GettingStarted.ShowFor"/>).
    /// </summary>
    public bool ShowChecklist => SetupProgress is { Finished: true, AnyFailed: false } && MatOS.Core.Setup.GettingStarted.ShowFor(Config);

    /// <summary>How many rows of the list "Getting started" are done, and how many it has (for the widget Setup).</summary>
    public int ChecklistDone { get; private set; }

    public int ChecklistTotal { get; private set; }

    /// <summary>No backup at all, or the newest one is older than <see cref="BackupIsOld"/>; with no app there is nothing to back up yet (no amber for a newcomer).</summary>
    public bool BackupNeedsLook => Tiles.Count > 0 && (LastBackup is not { } last || DateTime.UtcNow - last > BackupIsOld);

    /// <summary>When the newest backup was, in plain words for the widget: today, yesterday, 3 days ago, then its date.</summary>
    public string BackupWhen => LastBackup is not { } last ? (Tiles.Count == 0 ? "None yet" : "Never")
        : (DateTime.UtcNow.Date - last.Date).Days switch
        {
            <= 0 => "Today",
            1 => "Yesterday",
            var days and < 60 => $"{days} days ago",
            _ => last.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
        };

    /// <summary>The line under it: what to do about it, or that all is well.</summary>
    public string BackupNote => Tiles.Count == 0 && LastBackup is null ? "Nothing to back up yet"
        : LastBackup is null ? "Back up your apps"
        : BackupNeedsLook ? "Time for a new one"
        : "Your apps are safe";

    /// <summary>Apps that are not running (stopped, starting, installing, with a problem).</summary>
    public int NotRunning => Tiles.Count - Running;

    /// <summary>An engine on the home screen: its row, and its state from Docker (<c>null</c> when it is not installed). Its window is <see cref="EngineRow.Window"/>.</summary>
    public sealed record EngineTile(EngineRow Row, AppStatusView? Status);

    /// <summary>The engines: in the folder System and in their widget (an administrator's), instead of between the apps.</summary>
    public IReadOnlyList<EngineTile> Engines { get; private set; } = [];

    /// <summary>The parts of MatOS the dock has as it comes (<see cref="Launcher.Dock"/>): the person may change the dock (<see cref="HomeLayout.Dock"/>).</summary>
    public IReadOnlyList<SystemApp> DockAsItComes { get; private set; } = [];

    /// <summary>Something that can be in the dock: a part of MatOS, an app, a launcher of an app, an engine. <paramref name="Data"/> is a <see cref="SystemApp"/>, a <see cref="Tile"/>, a launcher with its tile or an <see cref="EngineTile"/>.</summary>
    public sealed record DockItem(string Key, string Name, object Data);

    /// <summary>The dock as the person keeps it (or as it comes), in order.</summary>
    public IReadOnlyList<DockItem> Dock { get; private set; } = [];

    /// <summary>What else can be in the dock: drawn out of sight, so that "Keep in Dock" and a drag put it there without a reload.</summary>
    public IReadOnlyList<DockItem> DockSpare { get; private set; } = [];

    /// <summary>The person changed the dock (<c>data-dock-custom</c>): "Reset the Dock" is offered.</summary>
    public bool DockCustom { get; private set; }

    /// <summary>A folder the person made: its key, the id of its panel, its name and the apps in it (drawn as the things of a page).</summary>
    public sealed record FolderView(string Key, string Id, string Name, IReadOnlyList<HomeItem> Items)
    {
        /// <summary>What the search finds it by: its name and the names of its apps.</summary>
        public string SearchName => string.Join(' ', Items.Select(i => i.Name).Prepend(Name)).ToLowerInvariant();
    }

    /// <summary>The folders the person made, on a page or off the screen.</summary>
    public IReadOnlyList<FolderView> Folders { get; private set; } = [];

    /// <summary>The id of the panel of a folder of the person (<c>os-folder-&lt;id&gt;</c>): its key without <c>f:</c>, letters and digits only.</summary>
    public static string FolderId(string key) => "os-folder-u-" + new string(key[2..].Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());

    public IReadOnlyList<SystemApp> SystemApps { get; private set; } = [];

    /// <summary>What the apps add to the home screen (MatDesign docs/PLATFORM.md "Contributions"): their icons instead of the one of the app, their widgets.</summary>
    public HomeAdditions Additions { get; private set; } = new(new Dictionary<long, IReadOnlyList<LauncherTile>>(), [], null);

    /// <summary>How often the home screen reloads itself: while something installs, else as often as the most eager widget of an app asks.</summary>
    public int? RefreshMs => Busy ? 4000 : Additions.RefreshSeconds * 1000;

    /// <summary>What a thing of the home screen is (the page draws each kind its own way).</summary>
    public enum HomeKind
    {
        Today,
        Engines,
        Apps,
        Backups,
        Activity,
        Docker,
        Setup,
        Start,
        AppWidget,
        AppTile,
        Launcher,
        SystemApp,
        Folder,
        UserFolder,
        EngineApp,
    }

    /// <summary>
    /// One thing of the home screen, which the person can move to another place or page, take off the screen, and (a widget) give another size.
    /// <paramref name="Key"/> is its place in the person's layout (<see cref="HomeLayout"/>): stable as long as the thing exists (<c>w:today</c>, <c>a:&lt;slug&gt;</c>,
    /// <c>a:&lt;slug&gt;/&lt;launcher&gt;</c>, <c>w:&lt;slug&gt;/&lt;widget&gt;</c>, <c>s:jobs</c>, <c>f:system</c>).
    /// </summary>
    /// <param name="Data">What the page draws it from: a <see cref="Tile"/>, a launcher with its tile, an <see cref="AppWidgetView"/> or a <see cref="SystemApp"/>.</param>
    /// <param name="Sizes">The sizes a widget can have (empty for an app).</param>
    /// <param name="Size">Its size now (<see cref="HomeLayout.SizeNames"/>), or <c>null</c> for an app.</param>
    /// <param name="DefaultSize">Its own size, when the person chose none.</param>
    public sealed record HomeItem(string Key, HomeKind Kind, string Name, object? Data = null, IReadOnlyList<string>? Sizes = null, string? Size = null, string? DefaultSize = null);

    /// <summary>The pages of the home screen with what is on each, in the person's order.</summary>
    public IReadOnlyList<IReadOnlyList<HomeItem>> Pages { get; private set; } = [];

    /// <summary>What the person took off the home screen: drawn out of sight, so that it can come back without a reload.</summary>
    public IReadOnlyList<HomeItem> HiddenItems { get; private set; } = [];

    /// <summary>
    /// What starts off the home screen and was never placed (<see cref="ArrangedHome.Spare"/>): the parts of MatOS of the dock and the engines. Drawn out of sight
    /// like <see cref="HiddenItems"/>, so that the drawer All apps lists them and puts them on a page or into the dock without a reload.
    /// </summary>
    public IReadOnlyList<HomeItem> SpareItems { get; private set; } = [];

    /// <summary>The key of an engine as an app of the home screen (the drawer, a page, the dock): <c>a:</c> and its slug, or its catalog id while it is not installed.</summary>
    public static string EngineKey(EngineTile en) => "a:" + (en.Row.App?.Slug ?? en.Row.Catalog.Id);

    /// <summary>The widget gallery (<see cref="HomeGallery"/>): MatOS's widgets, then those of each app.</summary>
    public IReadOnlyList<GalleryGroup> Gallery { get; private set; } = [];

    /// <summary>The apps that head a group of the gallery (their icon and name).</summary>
    public IReadOnlyDictionary<long, InstalledApp> GalleryApps { get; private set; } = new Dictionary<long, InstalledApp>();

    /// <summary>What a widget of MatOS shows, in a few words (the gallery).</summary>
    public static string SystemWidgetText(HomeKind kind) => kind switch
    {
        HomeKind.Today => "The time, the date and a greeting",
        HomeKind.Apps => "How many of your apps run",
        HomeKind.Backups => "When your apps were backed up last",
        HomeKind.Activity => "What MatOS is doing now",
        HomeKind.Engines => "The engines and their state",
        HomeKind.Docker => "The programs running on this machine",
        HomeKind.Setup => "How far the setup is",
        _ => "A way to get started",
    };

    /// <summary>What a widget of an app shows, in a few words (the gallery).</summary>
    public static string WidgetText(AppWidgetView w) => w.Widget.Kind switch
    {
        "list" => $"A list from {w.App.Name}",
        "meter" => $"A value of {w.App.Name} with a bar",
        "tiles" => $"A few numbers of {w.App.Name}",
        _ => $"A number of {w.App.Name}",
    };

    /// <summary>
    /// The person never arranged their home screen, so it is drawn as it comes (<c>data-os-default</c>): js/os.js keeps this order and lets later things fill
    /// what is left of a full screen before the next page begins. An arrangement of their own is drawn just as they left it.
    /// </summary>
    public bool AsItComes { get; private set; }

    /// <summary>
    /// Where the person put each thing, per number of columns (<see cref="HomeLayout.Cells"/>, <c>data-os-cells</c>): js/os.js places the things there
    /// (js/home-grid.js) and sends them back with every save. <c>{}</c> while nothing was put anywhere: the pages flow as they always did.
    /// </summary>
    public string CellsJson { get; private set; } = "{}";

    /// <summary>The widget Today, which has the page's heading, is off the screen: the heading is there for a screen reader alone.</summary>
    public bool TodayHidden => HiddenItems.Any(i => i.Kind == HomeKind.Today);

    /// <summary>The class of the grid for a size of a widget: two cells, two by two, four by two.</summary>
    public static string SizeCss(string? size) => size switch { "medium" => "os-w2x2", "wide" => "os-w4x2", _ => "os-w2" };

    private static readonly IReadOnlyList<string> SmallOrMedium = ["small", "medium"];
    private static readonly IReadOnlyList<string> MediumOrWide = ["medium", "wide"];

    /// <summary>
    /// The short tour of the home screen (coach marks, js/onboarding.js): on the first visit of an account (<c>User.HomeTourSeenAt</c>), or asked for with
    /// <c>?tour=1</c>. The page says so to the layout (<c>ViewData["Tour"]</c>), which then loads its style and script.
    /// </summary>
    public bool ShowTour { get; private set; }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        await ArrangeAsync();
        // The end of the first start (?start=1) opens the list "Getting started" instead: its row, or ?tour=1, starts the tour then.
        ShowTour = Request.Query["tour"] == "1"
            || (Request.Query["start"] != "1" && User.GetUserId() is { } userId && Request.Headers["X-Requested-With"] != "fetch" && await _users.TourDueAsync(userId, HttpContext.RequestAborted));
    }

    private async Task LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        var isAdmin = User.IsAdmin();
        Config = await _config.GetAsync(ct);
        if (isAdmin)
        {
            UpdatesWaiting = Config.Updates.Apps.Keys.Select(k => long.TryParse(k, out var id) ? id : 0)
                .Where(id => id > 0 && MatOS.Core.Updates.AppUpdateRules.Waiting(Config.Updates, [id]).Count > 0).ToHashSet();
        }

        Engine = await _docker.GetEngineInfoAsync(ct);

        // What MatIdentity says the person may use (null: it says nothing, a local account or no MatIdentity): an app they may not use has no icon and no widget.
        var person = await _person.ForUserAsync(User.GetUserId(), ct);
        var apps = (await _apps.ListAsync(ct)).Where(a => a.Pinned && (isAdmin || person is null || person.MayUse(a))).ToList();
        var runtimes = Engine.Available ? await _apps.GetRuntimesAsync(ct) : new Dictionary<string, RuntimeInfo>();

        Tiles = new List<Tile>(apps.Count);
        foreach (var a in apps.Where(a => !(isAdmin && EngineIds.IsEngine(a.CatalogId))))
        {
            var runtime = runtimes.GetValueOrDefault(a.Slug);
            var details = $"/Apps/Details?id={a.Id}";
            var opens = a.Lifecycle == AppLifecycle.Installed && a.UiService is not null;
            var tab = opens ? await _urls.OpenUrlAsync(a, Request, ct) : null;
            Tiles.Add(new Tile(a, AppStatus.Of(a, runtime), opens ? $"/Apps/Open?id={a.Id}" : details, tab, details,
                isAdmin && _catalog.Get(a.CatalogId)?.Platform == true ? $"/Apps/Manage?id={a.Id}" : null));
        }

        Running = Tiles.Count(t => t.Status.Css == "online");
        // an app Docker says does not run is not asked: its launchers and widgets stay, asleep (only when Docker answers, else every app would look stopped)
        var notRunning = Engine.Available ? Tiles.Where(t => t.Status.Css != "online").Select(t => t.App.Id).ToHashSet() : null;
        Additions = await _home.BuildAsync(Tiles.Select(t => t.App), isAdmin, Request, ct, person, notRunning);

        if (isAdmin)
        {
            ActiveJobs = await _jobs.CountActiveAsync(ct);
            LastBackup = await LastBackupAsync(ct);
            SetupProgress = MatOS.Core.Setup.SetupPlan.Continued(Config.Setup) ? await _setup.ProgressAsync(ct) : null;
            if (ShowChecklist)
            {
                var items = await _start.ItemsAsync(User.GetUserId(), ct);
                ChecklistDone = items.Count(i => i.Done);
                ChecklistTotal = items.Count;
            }
        }

        if (isAdmin)
        {
            // The state from Docker, which the apps had already: the widget and the folder ask no engine (the window of one does).
            Engines = (await _engines.ListAsync(Request, askApi: false, ct))
                .Select(r => new EngineTile(r, r.App is null ? null : AppStatus.Of(r.App, runtimes.GetValueOrDefault(r.App.Slug))))
                .ToList();
        }

        DockAsItComes = Launcher.Dock(isAdmin, isAdmin ? Config.Updates.Notice : null);
        SystemApps = Launcher.OnScreen(isAdmin, ActiveJobs);
    }

    /// <summary>
    /// What a newcomer finds on the second page instead of the first: the parts that speak of the machine (the engines, Docker, the running tasks, the
    /// folder System), in this order. They stay a swipe away; the first page leads with the person's apps and the friendly widgets.
    /// </summary>
    public static readonly IReadOnlyList<string> MachineKeys = ["w:engines", "w:docker", "s:tasks", "s:jobs", "f:system"];

    /// <summary>
    /// Everything on the home screen in its own order (today, the first start, the widgets Apps, Backups and Activity, the apps and People, the widgets of
    /// the apps; then what speaks of the machine), placed on the pages as the person left them (<see cref="HomeLayout.Arrange"/>): what is new joins the end of
    /// the first page. A person who never arranged anything gets the home screen as it comes: the first page for them, the second for the machine
    /// (<see cref="MachineKeys"/>).
    /// </summary>
    private async Task ArrangeAsync()
    {
        var isAdmin = User.IsAdmin();
        var items = new List<HomeItem>();
        void Widget(string key, HomeKind kind, string name, IReadOnlyList<string> sizes, string size, object? data = null)
            => items.Add(new HomeItem(key, kind, name, data, sizes, size, size));

        Widget("w:today", HomeKind.Today, "Today", MediumOrWide, "medium");
        if (isAdmin && SetupOpen)
        {
            Widget("w:setup", HomeKind.Setup, "Setup", SmallOrMedium, "small");
        }

        if (Tiles.Count == 0)
        {
            Widget("w:start", HomeKind.Start, isAdmin ? "Get started" : "No apps yet", SmallOrMedium, "small");
        }

        Widget("w:apps", HomeKind.Apps, "Apps", SmallOrMedium, "small");
        if (isAdmin)
        {
            Widget("w:backups", HomeKind.Backups, "Backups", SmallOrMedium, "small");
            Widget("w:activity", HomeKind.Activity, "Activity", SmallOrMedium, "small");
        }

        // Then the apps as a row of icons (beside Today, under the small widgets) and People, then the widgets of the apps, which js/os.js starts on a row of
        // their own under the icons. So the first page is calm: no icon wedged into a hole between widgets, and on a phone the apps are on the first page.
        // The launchers the person left out at the install (the catalog's home.extras, docs/CATALOG.md "Choices for the home screen") start off the screen like the
        // parts of MatOS below: in All apps, until the person puts one on a page.
        var offScreen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tile in Tiles)
        {
            if (Additions.Launchers.TryGetValue(tile.App.Id, out var launchers))
            {
                var leftOut = HomeExtras.LeftOut(_catalog.Get(tile.App.CatalogId), HomeExtras.Read(tile.App.VariablesJson));
                foreach (var l in launchers)
                {
                    var key = $"a:{tile.App.Slug}/{l.LauncherId}";
                    items.Add(new HomeItem(key, HomeKind.Launcher, l.Label, (tile, l)));
                    if (leftOut.Contains(l.LauncherId))
                    {
                        offScreen.Add(key);
                    }
                }
            }
            else
            {
                items.Add(new HomeItem($"a:{tile.App.Slug}", HomeKind.AppTile, tile.App.Name, tile));
            }
        }

        items.AddRange(SystemApps.Select(app => new HomeItem(app.Key, HomeKind.SystemApp, app.Name, app)));

        // What the drawer All apps has besides: the parts of MatOS of the dock and the engines (the folder System has them too). They start off the screen
        // (HomeLayout.Arrange, offScreen) until the person puts them on a page.
        foreach (var app in DockAsItComes)
        {
            items.Add(new HomeItem(app.Key, HomeKind.SystemApp, app.Name, app));
            offScreen.Add(app.Key);
        }

        foreach (var en in Engines)
        {
            items.Add(new HomeItem(EngineKey(en), HomeKind.EngineApp, en.Row.Catalog.Name, en));
            // MatAi is the one engine a person opens to use it (the chat, the agents): its icon is with the apps once it is installed.
            if (en.Row.Catalog.Id != EngineIds.MatAi || !en.Row.Installed)
            {
                offScreen.Add(EngineKey(en));
            }
        }

        foreach (var w in Additions.Widgets)
        {
            var own = w.Widget.Size is { } s && HomeLayout.SizeNames.Contains(s) ? s : "small";
            Widget($"w:{w.App.Slug}/{w.Widget.Id}", HomeKind.AppWidget, $"{w.Widget.Label} · {w.App.Name}", HomeLayout.SizeNames, own, w);
        }

        // The machine, an administrator's. Docker means nothing to a person who only uses the apps.
        if (Engines.Count > 0)
        {
            Widget("w:engines", HomeKind.Engines, "System", MediumOrWide, "medium");
        }

        if (isAdmin)
        {
            Widget("w:docker", HomeKind.Docker, "This machine", SmallOrMedium, "small");
        }

        if (Engines.Count > 0)
        {
            items.Add(new HomeItem("f:system", HomeKind.Folder, "System"));
        }

        // A key twice (an app that names two launchers alike) is one place: the first.
        var byKey = new Dictionary<string, HomeItem>(StringComparer.Ordinal);
        foreach (var item in items.Where(i => HomeLayout.IsKey(i.Key)))
        {
            byKey.TryAdd(item.Key, item);
        }

        var layout = User.GetUserId() is { } userId ? await _users.GetHomeLayoutAsync(userId, HttpContext.RequestAborted) : HomeLayout.Empty;

        // A widget of an app the person placed, while the app is not running and said nothing since MatOS started (else HomeContributions has it from what the
        // app said last): it keeps its place and the size the person chose, asleep, instead of dropping out of the arrangement.
        foreach (var key in layout.Pages.SelectMany(p => p).Concat(layout.Hidden).Where(k => !byKey.ContainsKey(k)))
        {
            if (AsleepWidget(key, layout) is { } asleep)
            {
                byKey[key] = asleep;
            }
        }

        var keys = byKey.Keys.ToList();
        var asItComes = new List<IReadOnlyList<string>> { keys.Where(k => !MachineKeys.Contains(k) && !offScreen.Contains(k)).ToList(), MachineKeys.Where(byKey.ContainsKey).ToList() }
            .Where(p => p.Count > 0)
            .ToList();
        HomeItem Sized(string key)
        {
            var item = byKey[key];
            return item.Sizes is { Count: > 0 } sizes ? item with { Size = layout.SizeOf(key, sizes.ToList(), item.DefaultSize ?? sizes[0]) } : item;
        }

        AsItComes = layout.Pages.Count == 0;
        CellsJson = System.Text.Json.JsonSerializer.Serialize(layout.CellsJson());
        var arranged = layout.OrDefault(asItComes).Arrange(keys, offScreen);

        // The person's folders: a thing of a page like an app, with the apps in it (HomeLayout.Arrange keeps them out of the pages).
        Folders = arranged.Folders.Select(f => new FolderView(f.Key, FolderId(f.Key), f.Name, f.Items.Select(Sized).ToList())).ToList();
        foreach (var folder in Folders)
        {
            byKey[folder.Key] = new HomeItem(folder.Key, HomeKind.UserFolder, folder.Name, folder);
        }

        Pages = arranged.Pages.Select(p => (IReadOnlyList<HomeItem>)p.Select(Sized).ToList()).ToList();
        // MatOS itself is never off the screen (Launcher.MatOSKey): taken off it all the same (an older version), it waits with what was never placed.
        HiddenItems = arranged.Hidden.Where(k => k != Launcher.MatOSKey).Select(Sized).ToList();
        SpareItems = arranged.Spare.Concat(arranged.Hidden.Where(k => k == Launcher.MatOSKey)).Select(Sized).ToList();
        var matosPlaced = arranged.Pages.Any(p => p.Contains(Launcher.MatOSKey)) || arranged.Folders.Any(f => f.Items.Contains(Launcher.MatOSKey));

        // The widget gallery: every widget there is, on the screen or not (what the person removed waits there), grouped by where it comes from.
        Gallery = HomeGallery.Groups(byKey.Values.Where(i => i.Sizes is { Count: > 0 }).Select(i => i.Data is AppWidgetView w
            ? new GalleryWidget(i.Key, w.Widget.Label, WidgetText(w), w.App.Name, i.Sizes!, i.DefaultSize ?? "small", w.App.Id)
            : new GalleryWidget(i.Key, i.Name, SystemWidgetText(i.Kind), HomeGallery.System, i.Sizes!, i.DefaultSize ?? "small")));
        GalleryApps = Tiles.Select(t => t.App).Where(a => Gallery.Any(g => g.AppId == a.Id)).ToDictionary(a => a.Id);

        // The dock: the parts of MatOS it has as it comes, then every app and part of MatOS of the screen; the person's own order, or the dock as it comes.
        var dockable = new Dictionary<string, DockItem>(StringComparer.Ordinal);
        foreach (var app in DockAsItComes)
        {
            dockable.TryAdd(app.Key, new DockItem(app.Key, app.Name, app));
        }

        foreach (var item in items.Where(i => i.Kind is HomeKind.SystemApp or HomeKind.AppTile or HomeKind.Launcher or HomeKind.EngineApp && HomeLayout.IsAppKey(i.Key)))
        {
            dockable.TryAdd(item.Key, new DockItem(item.Key, item.Name, item.Data!));
        }

        DockCustom = layout.Dock is not null;
        var inDock = Launcher.KeepMatOS(layout.DockOr(DockAsItComes.Select(a => a.Key).ToList(), dockable.Keys), matosPlaced);
        Dock = inDock.Select(k => dockable[k]).ToList();
        DockSpare = dockable.Values.Where(d => !inDock.Contains(d.Key)).ToList();
    }

    /// <summary>
    /// The place of a widget (<paramref name="key"/>, <c>w:&lt;slug&gt;/&lt;widget&gt;</c>) of an app that is installed but not running and gave nothing since MatOS started:
    /// asleep, with its id in words and the size the person chose (else small). Null for any other key, and for an app that runs (it no longer has that widget).
    /// </summary>
    private HomeItem? AsleepWidget(string key, HomeLayout layout)
    {
        if (!HomeLayout.TryAppWidget(key, out var slug, out var id) || Tiles.FirstOrDefault(t => t.App.Slug == slug) is not { } tile || tile.Status.Css == "online")
        {
            return null;
        }

        var size = layout.SizeOf(key, HomeLayout.SizeNames, "small");
        var widget = new MatOS.Core.Integrations.PlatformWidget(id, HomeLayout.WidgetName(id), "stat", size);
        var view = new AppWidgetView(tile.App, widget, SizeCss(size), "apps", null, null, null, "ok", null, [], Asleep: true);
        return new HomeItem(key, HomeKind.AppWidget, $"{widget.Label} · {tile.App.Name}", view, HomeLayout.SizeNames, size, size);
    }

    /// <summary>The newest backup in any engine (MatDock keeps its own); a MatDock that does not answer in time leaves the widget at what MatOS knows itself.</summary>
    private async Task<DateTime?> LastBackupAsync(CancellationToken ct)
    {
        try
        {
            return await _backupHub.LastSucceededAtAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return await _backups.LastSucceededAtAsync(ct);
        }
    }
}
