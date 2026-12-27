using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Nodes;
using MatOS.Core.Security;
using MatOS.Core.Sources;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>
/// The stacks MatOS takes back as apps after a lost database or a restore in MatDock (docs/ARCHITECTURE.md "Updates of an app", <see cref="AppReconciler"/>): one whose data
/// lies on a volume the person chose comes back with that choice, and one that cannot be read never keeps the others away.
/// </summary>
public class AppReconcilerTests
{
    private const string Photos = """
        x-matos:
          id: photos
          name: Photos
          icon: docs/Icon.svg
          screenshots:
            - src: docs/Home.png
              caption: The start page
          ui: { service: web, port: 8080 }
          variables:
            - key: DB_PASSWORD
              label: Password
              type: secret
              generate: true
          folders:
            - volume: library
              name: Photo library
        services:
          web:
            image: example/photos
            volumes:
              - library:/photos
              - data:/data
        volumes:
          library:
          data:
        """;

    private static ComposeRenderer Renderer() => new(Options.Create(new MatOSOptions()));

    /// <summary>What MatDock holds of an app whose folder <paramref name="folder"/> lies on <paramref name="volume"/>: the compose file and the <c>.env</c>.</summary>
    private static string Stack(CatalogApp entry, string folder, string volume, Dictionary<string, string> variables)
    {
        variables[FolderKeys.Of(folder)] = volume;
        var app = new InstalledApp { Slug = entry.Id, Name = "My " + entry.Name, CatalogId = entry.Id, ProjectName = "matos-" + entry.Id, UiService = entry.Ui?.Service, UiPort = entry.Ui?.Port, HostPort = 8190 };
        return Stack(Renderer().Render(entry, app, folders: new Dictionary<string, string> { [folder] = volume }), AppVariables.BuildEnvFile(new Dictionary<string, string> { ["TZ"] = "UTC" }, variables));
    }

    private static string Stack(string compose, string env = "") => new JsonObject { ["composeYaml"] = compose, ["envContent"] = env }.ToJsonString();

    [Fact]
    public async Task An_app_on_a_volume_the_person_chose_is_taken_back_with_its_choice()
    {
        var catalog = new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance);
        // MatPhoto of the built-in catalog, and an app of a source that is lost with the database: only its stack still describes it.
        var matphoto = catalog.Get("matphoto")!;
        var photos = CatalogParser.Parse(Photos, "photos.yml", filesBesideEntry: true);
        var library = matphoto.Folders.First(f => f.Declared).Volume;
        var matdock = new MatDockWith(new()
        {
            ["matos-matphoto"] = Stack(matphoto, library, "nas-photos", []),
            ["matos-photos"] = Stack(photos, "library", "nas-more", new() { ["DB_PASSWORD"] = "secret-word" }),
        });
        await using var database = await TestDatabase.CreateAsync();
        var log = new List<string>();

        Assert.Equal(new Reconciliation(2, Complete: true), await Reconciler(matdock, database, catalog).ReconcileAsync(log.Add));

        var apps = await database.Db.InstalledApps.AsNoTracking().OrderBy(a => a.Slug).ToListAsync();
        Assert.Equal(["My MatPhoto", "My Photos"], apps.Select(a => a.Name));
        Assert.All(apps, a => Assert.Equal(8190, a.HostPort));
        var kept = AppVariables.Deserialize(matphoto, apps[0].VariablesJson, Protector);
        Assert.Equal("nas-photos", AppVariables.Folders(matphoto, kept)[library]);
        kept = AppVariables.Deserialize(photos, apps[1].VariablesJson, Protector);
        Assert.Equal("nas-more", AppVariables.Folders(photos, kept)["library"]);
        Assert.Equal("secret-word", kept["DB_PASSWORD"]);
        Assert.DoesNotContain("secret-word", apps[1].VariablesJson, StringComparison.Ordinal);
        Assert.Equal(2, log.Count);
    }

    /// <summary>Every app of the built-in catalog, each of its data folders on a volume of the person, is read back from the stack MatOS writes for it.</summary>
    [Fact]
    public void Every_built_in_app_is_read_back_from_its_stack()
    {
        var entries = new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance).GetAll();
        Assert.Contains(entries, e => e.Folders.Any(f => f.Declared));
        foreach (var entry in entries)
        {
            var chosen = entry.Folders.ToDictionary(f => f.Volume, f => "my-" + f.Volume, StringComparer.Ordinal);
            var app = new InstalledApp { Slug = entry.Id, Name = entry.Name, CatalogId = entry.Id, ProjectName = "matos-" + entry.Id, UiService = entry.Ui?.Service, UiPort = entry.Ui?.Port, HostPort = 8190 };

            var back = CatalogParser.Parse(Renderer().Render(entry, app, folders: chosen, shares: chosen.Values.ToHashSet()), app.ProjectName, deployed: true);

            Assert.Equal(entry.Id, back.Id);
            Assert.Equal(entry.ServiceNames, back.ServiceNames);
            Assert.All(chosen, c => Assert.Equal(c.Value, back.DeployedOn[c.Key]));
            Assert.Equal(entry.Folders.Where(f => f.Declared).Select(f => f.Volume), back.Folders.Select(f => f.Volume));
        }
    }

    [Fact]
    public async Task A_stack_that_cannot_be_read_never_keeps_the_others_away()
    {
        var good = CatalogParser.Parse(Photos.Replace("id: photos", "id: zebra", StringComparison.Ordinal), "zebra.yml", filesBesideEntry: true);
        var matdock = new MatDockWith(new()
        {
            ["matos-foreign"] = Stack("services:\n  web:\n    image: nginx\n"),
            ["matos-key"] = Stack(Photos + "\n? [a, b]\n: 1\n"),
            ["matos-text"] = Stack("not: [yaml"),
            ["matos-type"] = Stack(Photos.Replace("type: secret", "type:", StringComparison.Ordinal), "DB_PASSWORD='x'"),
            ["matos-zebra"] = Stack(good, "library", "nas", []),
        });
        await using var database = await TestDatabase.CreateAsync();
        var catalog = new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance);
        var log = new List<string>();

        Assert.Equal(new Reconciliation(2, Complete: true), await Reconciler(matdock, database, catalog).ReconcileAsync(log.Add));

        Assert.Equal(["type", "zebra"], await database.Db.InstalledApps.Select(a => a.Slug).Order().ToListAsync());
        Assert.Equal(3, log.Count(l => l.Contains("is left alone: ", StringComparison.Ordinal)));
        Assert.Contains(log, l => l.StartsWith("The stack 'matos-foreign' in MatDock cannot be taken over as an app and is left alone: matos-foreign: the top-level 'x-matos' block is missing.", StringComparison.Ordinal));
    }

    /// <summary>The volume may be named in MatDock by hand: it is where the data lies, whatever the <c>.env</c> says. Without it the next deployment would start empty.</summary>
    [Theory]
    [InlineData("library", "{ external: true, name: by-hand }", "", "by-hand")]
    [InlineData("library", "{ external: true, name: by-hand }", "nas-photos", "by-hand")]
    [InlineData("library", "{ external: true, name: \"${NAS}-${MV_SLUG}\" }", "", "nas-of-env-photos")]
    [InlineData("library", "{ external: true }", "", "library")]
    [InlineData("library", "{ external: true, name: \"${GONE}\" }", "", null)]
    [InlineData("library", "", "nas-photos", "")]
    [InlineData("library", "{ external: false }", "nas-photos", "")]
    [InlineData("library", "{ external: yes, name: by-hand }", "nas-photos", "by-hand")]
    [InlineData("data", "{ external: TRUE, name: by-hand }", "nas-photos", "by-hand")]
    [InlineData("data", "{ external: { name: by-hand } }", "nas-photos", "by-hand")]
    [InlineData("data", "{ external: \"${WHO_KNOWS}\" }", "nas-photos", "nas-photos")]
    [InlineData("data", "{ name: by-hand }", "nas-photos", "nas-photos")]
    [InlineData("library", "{ external: no, name: by-hand }", "nas-photos", "nas-photos")]
    [InlineData("library", "{ <<: { external: true, name: by-hand } }", "nas-photos", "nas-photos")]
    [InlineData("data", "{ external: true, name: by-hand }", "", "by-hand")]
    [InlineData("data", "{ external: true, name: by-hand }", null, "by-hand")]
    [InlineData("data", "", null, "")]
    public async Task A_volume_named_in_MatDock_by_hand_is_the_choice(string folder, string volume, string? env, string? kept)
    {
        // "library" is named in the folders of the entry, "data" is a folder MatOS found itself. A third volume is the entry's own external one, a fourth a further folder.
        var compose = Photos.Replace($"\n  {folder}:", $"\n  {folder}: {volume}", StringComparison.Ordinal)
            .Replace("      - data:/data", "      - data:/data\n      - certs:/certs\n      - matos-mount-1:/more", StringComparison.Ordinal)
            + "\n  certs: { external: true }\n  matos-mount-1: { external: true, name: more }\n";
        var chosen = env is null ? string.Empty : $"{FolderKeys.Of(folder)}='{env}'\n";
        var matdock = new MatDockWith(new() { ["matos-photos"] = Stack(compose, $"MV_SLUG='photos'\nNAS='nas-of-env'\n{chosen}") });
        await using var database = await TestDatabase.CreateAsync();
        var log = new List<string>();
        var paths = new AppPaths(NewDataPath());
        if (env is null)
        {
            Directory.CreateDirectory(paths.CatalogPath);
            // A stack of before the choice of volumes has no value for its folders: which of its volumes are folders, the entry of the store says.
            File.WriteAllText(Path.Combine(paths.CatalogPath, "photos.yml"), Photos.Replace("Home.png", "home.png", StringComparison.Ordinal));
        }

        await Reconciler(matdock, database, new CatalogService(paths, NullLogger<CatalogService>.Instance)).ReconcileAsync(log.Add);

        var app = await database.Db.InstalledApps.SingleOrDefaultAsync();
        if (kept is null)
        {
            Assert.Null(app);
            Assert.Contains("which is not a name of a volume", Assert.Single(log), StringComparison.Ordinal);
            return;
        }

        var entry = CatalogParser.Parse(Photos, "photos.yml", filesBesideEntry: true);
        var values = AppVariables.Deserialize(entry, app!.VariablesJson, Protector);
        Assert.Equal(kept, AppVariables.Folders(entry, values).GetValueOrDefault(folder, string.Empty));
        Assert.Subset(new HashSet<string> { "NAS", FolderKeys.Of(folder) }, values.Keys.ToHashSet());
    }

    /// <summary>
    /// The port of an app the proxy serves is not in its stack: the one Matcad still serves it on, else the wanted one, else a free one; also for an app that an earlier
    /// MatOS took back without one. A port in the stack stays.
    /// </summary>
    [Fact]
    public async Task An_app_the_proxy_serves_gets_its_port_back()
    {
        CatalogApp Entry(string id, int port) => CatalogParser.Parse($"x-matos:\n  id: {id}\n  name: {id}\n  ui: {{ service: web, port: 80, hostPort: {port} }}\nservices:\n  web: {{ image: nginx }}\n", id + ".yml");
        string Served(CatalogApp entry, bool own = false) => Stack(Renderer().Render(entry, new InstalledApp
        {
            Slug = entry.Id, Name = entry.Id, CatalogId = entry.Id, ProjectName = "matos-" + entry.Id, UiService = "web", UiPort = 80, HostPort = 8190,
        }, ports: new ComposePorts(own, [])), string.Empty);
        CatalogApp[] entries = [Entry("moved", 8300), Entry("wanted", 8301), Entry("taken", 8302), Entry("own", 8303), Entry("old", 8304)];
        var paths = new AppPaths(NewDataPath());
        Directory.CreateDirectory(paths.CatalogPath);
        foreach (var entry in entries)
        {
            File.WriteAllText(Path.Combine(paths.CatalogPath, entry.Id + ".yml"), entry.ComposeYaml);
        }

        var matdock = new MatDockWith(entries.Where(e => e.Id != "old").ToDictionary(e => "matos-" + e.Id, e => (string?)Served(e, own: e.Id == "own")))
        {
            // "taken" was served on a port another app has now; a route made by hand and one of a domain say nothing.
            Routes = """
                [{"id":1,"host":"","listenPort":8302,"managedBy":"matos","binding":"moved"},{"id":2,"host":"","listenPort":8302,"managedBy":"matos","binding":"taken"},
                 {"id":3,"host":"","listenPort":8399,"managedBy":null,"binding":null},{"id":4,"host":"wanted.example.org","listenPort":null,"managedBy":"matos","binding":"wanted"}]
                """,
        };
        await using var database = await TestDatabase.CreateAsync();
        database.Db.InstalledApps.Add(new InstalledApp { Slug = "old", Name = "old", CatalogId = "old", ProjectName = "matos-old", UiService = "web", UiPort = 80, Lifecycle = AppLifecycle.Installed });
        await database.Db.SaveChangesAsync();
        var reconciler = Reconciler(matdock, database, new CatalogService(paths, NullLogger<CatalogService>.Instance));

        Assert.Equal(new Reconciliation(4, Complete: true, Repaired: 1), await reconciler.ReconcileAsync(_ => { }));

        var ports = await database.Db.InstalledApps.ToDictionaryAsync(a => a.Slug, a => a.HostPort);
        Assert.Equal(new Dictionary<string, int?> { ["moved"] = 8302, ["wanted"] = 8301, ["taken"] = 8100, ["own"] = 8190, ["old"] = 8304 }, ports);
        Assert.False((await reconciler.ReconcileAsync(_ => { })).Changed);
    }

    /// <summary>Without an answer of Matcad every app still gets a port, no two the same, and the log says why it may be another one.</summary>
    [Fact]
    public async Task Without_Matcad_the_apps_get_free_ports()
    {
        string Served(string id) => Stack($"x-matos:\n  id: {id}\n  name: {id}\n  ui: {{ service: web, port: 80 }}\nservices:\n  web: {{ image: nginx }}\n", string.Empty);
        var matdock = new MatDockWith(new() { ["matos-a"] = Served("a"), ["matos-b"] = Served("b") }) { Failing = "GET routes/manual" };
        await using var database = await TestDatabase.CreateAsync();
        var log = new List<string>();

        await Reconciler(matdock, database, new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance)).ReconcileAsync(log.Add);

        Assert.Equal([8100, 8102], (await database.Db.InstalledApps.Select(a => a.HostPort!.Value).ToListAsync()).Order());
        Assert.Contains(log, line => line.Contains("Matcad did not say", StringComparison.Ordinal));
    }

    /// <summary>my-data and my_data have one key: the entry's own external volume, and an unnamed volume of an engine, never change the choice of the folder.</summary>
    [Theory]
    [InlineData("", true, "{ external: true, name: theirs }", "nas")]
    [InlineData("", true, "{ external: true, name: theirs }", "")]
    [InlineData("", false, "{ external: true, name: theirs }", "nas")]
    [InlineData("", false, "{ external: yes, name: theirs }", "nas")]
    [InlineData("  core: true\n", true, "", "nas")]
    public async Task A_volume_that_is_no_data_folder_never_changes_the_choice_of_one(string more, bool named, string other, string chosen)
    {
        var folders = named ? "  folders: [{ volume: my-data, name: Data }]\n" : string.Empty;
        var entry = CatalogParser.Parse($"x-matos:\n  id: photos\n  name: Photos\n{more}  ui: {{ service: web, port: 80 }}\n{folders}services:\n  web:\n"
            + $"    image: nginx\n    volumes: [\"my-data:/data\", \"my_data:/other\"]\nvolumes:\n  my-data:\n  my_data: {other}\n", "photos.yml");
        var app = new InstalledApp { Slug = "photos", Name = "Photos", CatalogId = "photos", ProjectName = "matos-photos", UiService = "web", UiPort = 80, HostPort = 8190 };
        var values = new Dictionary<string, string> { [FolderKeys.Of("my-data")] = chosen };
        var stack = Stack(Renderer().Render(entry, app, folders: AppVariables.Folders(entry, values)), AppVariables.BuildEnvFile(new Dictionary<string, string>(), values));
        await using var database = await TestDatabase.CreateAsync();

        await Reconciler(new MatDockWith(new() { ["matos-photos"] = stack }), database, new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance)).ReconcileAsync(_ => { });

        Assert.Equal(values, AppVariables.Deserialize(entry, (await database.Db.InstalledApps.SingleAsync()).VariablesJson, Protector));
    }

    /// <summary>A volume the entry itself has external, in whatever words, is no choice of the person: the next render is the same.</summary>
    [Theory]
    [InlineData("{ external: true, name: theirs }")]
    [InlineData("{ external: yes, name: theirs }")]
    [InlineData("{ external: { name: theirs } }")]
    public async Task An_external_volume_of_the_entry_is_no_choice(string volume)
    {
        var paths = new AppPaths(NewDataPath());
        Directory.CreateDirectory(paths.CatalogPath);
        var yaml = $"x-matos:\n  id: photos\n  name: Photos\n  ui: {{ service: web, port: 80 }}\nservices:\n  web:\n    image: nginx\n    volumes: [\"data:/data\"]\nvolumes:\n  data: {volume}\n";
        File.WriteAllText(Path.Combine(paths.CatalogPath, "photos.yml"), yaml);
        var entry = CatalogParser.Parse(yaml, "photos.yml");
        var app = new InstalledApp { Slug = "photos", Name = "Photos", CatalogId = "photos", ProjectName = "matos-photos", UiService = "web", UiPort = 80, HostPort = 8190 };
        var values = entry.Folders.ToDictionary(f => f.Key, _ => string.Empty);
        var rendered = Renderer().Render(entry, app, folders: AppVariables.Folders(entry, values));
        await using var database = await TestDatabase.CreateAsync();

        await Reconciler(new MatDockWith(new() { ["matos-photos"] = Stack(rendered, AppVariables.BuildEnvFile(new Dictionary<string, string>(), values)) }), database, new CatalogService(paths, NullLogger<CatalogService>.Instance)).ReconcileAsync(_ => { });

        var back = await database.Db.InstalledApps.SingleAsync();
        Assert.Equal(rendered, Renderer().Render(entry, back, folders: AppVariables.Folders(entry, AppVariables.Deserialize(entry, back.VariablesJson, Protector))));
    }

    /// <summary>What a move could not remove stays on the old computer under the same name: it is never taken for the app that MatDock could not give right now.</summary>
    [Theory]
    [InlineData("GET stacks/matos-photos")]
    [InlineData("GET stacks?managedBy=matos")]
    public async Task What_a_move_left_on_a_node_is_not_taken_for_the_app(string failing)
    {
        var photos = Stack(CatalogParser.Parse(Photos, "photos.yml", filesBesideEntry: true), "library", "nas", []);
        var matdock = new MatDockWith(new() { ["matos-photos"] = photos }, node: new() { ["matos-photos"] = photos }) { Failing = failing };
        await using var database = await TestDatabase.CreateAsync();
        var catalog = new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance);

        Assert.Equal(new Reconciliation(0, Complete: false), await Reconciler(matdock, database, catalog).ReconcileAsync(_ => { }));
        Assert.Empty(await database.Db.InstalledApps.ToListAsync());

        matdock.Failing = null;
        Assert.Equal(new Reconciliation(1, Complete: true), await Reconciler(matdock, database, catalog).ReconcileAsync(_ => { }));
        Assert.Null((await database.Db.InstalledApps.SingleAsync()).NodeId);
    }

    /// <summary>A node whose Docker does not answer, a stack MatDock cannot give: a line in the log each, the others are taken back.</summary>
    [Fact]
    public async Task What_MatDock_does_not_answer_for_never_keeps_the_others_away()
    {
        var entry = CatalogParser.Parse(Photos, "photos.yml", filesBesideEntry: true);
        var matdock = new MatDockWith(new() { ["matos-broken"] = null, ["matos-photos"] = Stack(entry, "library", "nas", []) }, brokenNode: true);
        await using var database = await TestDatabase.CreateAsync();
        var log = new List<string>();

        Assert.Equal(new Reconciliation(1, Complete: false), await Reconciler(matdock, database, new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance)).ReconcileAsync(log.Add));

        Assert.Equal("photos", (await database.Db.InstalledApps.SingleAsync()).Slug);
        Assert.Contains(log, l => l.StartsWith("The stack 'matos-broken' in MatDock cannot be taken over as an app and is left alone: ", StringComparison.Ordinal));
        Assert.Contains(log, l => l.StartsWith("Warning: MatDock did not list the stacks of vm1.lan: ", StringComparison.Ordinal));
    }

    /// <summary>An app of a source that is still in the settings knows its source again, as after an install.</summary>
    [Fact]
    public async Task An_app_of_a_source_knows_its_source_again()
    {
        var paths = new AppPaths(NewDataPath());
        Directory.CreateDirectory(Path.Combine(paths.SourceRepo(7), "docs"));
        File.WriteAllText(Path.Combine(paths.SourceRepo(7), "matos.yml"), Photos);
        File.WriteAllText(Path.Combine(paths.SourceRepo(7), "docs", "Home.png"), "png");
        var catalog = new CatalogService(paths, NullLogger<CatalogService>.Instance, CatalogSourceList.Fixed(new CatalogSourceInfo(7, "Mine", false, null)));
        await using var database = await TestDatabase.CreateAsync();

        await Reconciler(new MatDockWith(new() { ["matos-photos"] = Stack(catalog.Get("photos")!, "library", "nas", []) }), database, catalog).ReconcileAsync(_ => { });

        var app = await database.Db.InstalledApps.SingleAsync();
        Assert.Equal((7L, "Mine"), (app.SourceId!.Value, app.SourceName));
    }

    /// <summary>An entry that names an external volume as a data folder is still refused in the store: there is nothing to choose.</summary>
    [Fact]
    public void An_entry_cannot_offer_an_external_volume()
    {
        var entry = Photos.Replace("  library:\n  data:", "  library: { external: true }\n  data:", StringComparison.Ordinal);
        Assert.NotEqual(Photos, entry);
        Assert.Contains("external volume already", Assert.Throws<FormatException>(() => CatalogParser.Parse(entry, "photos.yml", filesBesideEntry: true)).Message, StringComparison.Ordinal);
        Assert.Equal(["library", "data"], CatalogParser.Parse(entry, "matos-photos", deployed: true).Folders.Select(f => f.Volume));
    }

    private static readonly DataProtectionSecretProtector Protector = new(new EphemeralDataProtectionProvider());

    private static AppReconciler Reconciler(MatDockWith matdock, TestDatabase database, CatalogService catalog)
    {
        var client = new MatDockClient(new Locator(), new Factory(matdock));
        var cache = new MemoryCache(new MemoryCacheOptions());
        var options = Options.Create(new MatOSOptions());
        return new AppReconciler(database.Db, client, new MatDockEngine(client, cache), catalog, Protector, options,
            new NodeService(client, database.Db, cache, NullLogger<NodeService>.Instance),
            new PortPlanner(database.Db, new DockerService(new NoDocker(), options, NullLogger<DockerService>.Instance), options, client),
            new MatcadClient(new Locator(), new Factory(matdock)), NullLogger<AppReconciler>.Instance);
    }

    /// <summary>The Docker of this machine: one container of somebody else on port 8101, whatever really runs here.</summary>
    private sealed class NoDocker() : DockerCli(Options.Create(new MatOSOptions()), NullLogger<DockerCli>.Instance)
    {
        public override Task<CliResult> RunAsync(IEnumerable<string> args, string? workingDirectory = null, string? stdin = null, CancellationToken ct = default)
            => Task.FromResult(args.First() == "ps" ? new CliResult(0, "other\t0.0.0.0:8101->80/tcp\n", "") : new CliResult(1, "", "no Docker"));
    }

    private static string NewDataPath() => Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>
    /// A MatDock with these stacks (name, its answer; null: it answers with an error), all with the mark of MatOS; <paramref name="node"/>: and a node with stacks of its own,
    /// <paramref name="brokenNode"/>: whose Docker does not answer.
    /// </summary>
    private sealed class MatDockWith(Dictionary<string, string?> stacks, bool brokenNode = false, Dictionary<string, string?>? node = null) : HttpMessageHandler
    {
        /// <summary>The request that gets an error right now.</summary>
        public string? Failing { get; set; }

        /// <summary>The routes of the Matcad of the same machine (<c>GET routes/manual</c>).</summary>
        public string Routes { get; set; } = "[]";

        private static string Names(Dictionary<string, string?> stacks) => new JsonArray(stacks.Keys.Select(name => (JsonNode)new JsonObject { ["name"] = name }).ToArray()).ToJsonString();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery.Replace("/api/v1/", string.Empty, StringComparison.Ordinal);
            var json = path switch
            {
                "status" => """{"version":"1","apiVersion":13}""",
                _ when Failing == "GET " + path => null,
                "environments" => brokenNode || node is not null
                    ? """[{"id":1,"name":"local","type":"local","status":"online"},{"id":5,"name":"vm1","type":"ssh","host":"vm1.lan","status":"online"}]"""
                    : """[{"id":1,"name":"local","type":"local","status":"online"}]""",
                "routes/manual" => Routes,
                "stacks?managedBy=matos" => Names(stacks),
                "stacks?managedBy=mattiverse" => "[]",
                "stacks?managedBy=matos&environment=5" => node is null ? null : Names(node),
                "stacks?managedBy=mattiverse&environment=5" => "[]",
                _ when path.EndsWith("?environment=5", StringComparison.Ordinal) => node?.GetValueOrDefault(path.Replace("stacks/", string.Empty, StringComparison.Ordinal).Replace("?environment=5", string.Empty, StringComparison.Ordinal)),
                _ => stacks.GetValueOrDefault(path.Replace("stacks/", string.Empty, StringComparison.Ordinal)),
            };
            return Task.FromResult(new HttpResponseMessage(json is null ? HttpStatusCode.BadGateway : HttpStatusCode.OK) { Content = new StringContent(json ?? "{}", Encoding.UTF8, "application/json") });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Locator : EngineLocator
    {
        public Locator() : base(null!, null!, null!, null!, null!)
        {
        }

        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default)
            => Task.FromResult<EngineEndpoint?>(new EngineEndpoint(null!, "http://matdock.test", "key"));
    }
}
