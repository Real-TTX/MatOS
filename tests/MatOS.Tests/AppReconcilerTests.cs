using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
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

        Assert.Equal(2, await Reconciler(matdock, database, catalog).ReconcileAsync(log.Add));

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

        Assert.Equal(2, await Reconciler(matdock, database, catalog).ReconcileAsync(log.Add));

        Assert.Equal(["type", "zebra"], await database.Db.InstalledApps.Select(a => a.Slug).Order().ToListAsync());
        Assert.Equal(3, log.Count(l => l.Contains("is left alone: ", StringComparison.Ordinal)));
        Assert.Contains(log, l => l.StartsWith("The stack 'matos-foreign' in MatDock cannot be taken over as an app and is left alone: matos-foreign: the top-level 'x-matos' block is missing.", StringComparison.Ordinal));
    }

    /// <summary>The volume may be named in MatDock by hand: it is where the data lies, whatever the <c>.env</c> says. Without it the next deployment would start empty.</summary>
    [Theory]
    [InlineData("{ external: true, name: by-hand }", "", "by-hand")]
    [InlineData("{ external: true, name: by-hand }", "nas-photos", "by-hand")]
    [InlineData("{ external: true, name: \"${NAS}\" }", "", "nas-of-env")]
    [InlineData("{ external: true }", "", "library")]
    [InlineData("{ external: true, name: \"${GONE}\" }", "", null)]
    public async Task A_volume_named_in_MatDock_by_hand_is_the_choice(string volume, string env, string? kept)
    {
        var compose = Photos.Replace("  library:\n  data:", $"  library: {volume}\n  data:", StringComparison.Ordinal);
        Assert.NotEqual(Photos, compose);
        var matdock = new MatDockWith(new() { ["matos-photos"] = Stack(compose, $"NAS='nas-of-env'\nMATOS_FOLDER_LIBRARY='{env}'\n") });
        await using var database = await TestDatabase.CreateAsync();
        var log = new List<string>();

        await Reconciler(matdock, database, new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance)).ReconcileAsync(log.Add);

        var app = await database.Db.InstalledApps.SingleOrDefaultAsync();
        if (kept is null)
        {
            Assert.Null(app);
            Assert.Contains("which is not a name of a volume", Assert.Single(log), StringComparison.Ordinal);
            return;
        }

        var entry = CatalogParser.Parse(Photos, "photos.yml", filesBesideEntry: true);
        Assert.Equal(kept, AppVariables.Folders(entry, AppVariables.Deserialize(entry, app!.VariablesJson, Protector))["library"]);
    }

    /// <summary>A node whose Docker does not answer, a stack MatDock cannot give: a line in the log each, the others are taken back.</summary>
    [Fact]
    public async Task What_MatDock_does_not_answer_for_never_keeps_the_others_away()
    {
        var entry = CatalogParser.Parse(Photos, "photos.yml", filesBesideEntry: true);
        var matdock = new MatDockWith(new() { ["matos-broken"] = null, ["matos-photos"] = Stack(entry, "library", "nas", []) }, brokenNode: true);
        await using var database = await TestDatabase.CreateAsync();
        var log = new List<string>();

        Assert.Equal(1, await Reconciler(matdock, database, new CatalogService(new AppPaths(NewDataPath()), NullLogger<CatalogService>.Instance)).ReconcileAsync(log.Add));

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
        return new AppReconciler(database.Db, client, new MatDockEngine(client, cache), catalog, Protector, Options.Create(new MatOSOptions()),
            new NodeService(client, database.Db, cache, NullLogger<NodeService>.Instance), NullLogger<AppReconciler>.Instance);
    }

    private static string NewDataPath() => Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"));

    /// <summary>A MatDock with these stacks (name, its answer; null: it answers with an error), all with the mark of MatOS; <paramref name="brokenNode"/>: and a node whose Docker does not answer.</summary>
    private sealed class MatDockWith(Dictionary<string, string?> stacks, bool brokenNode = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery.Replace("/api/v1/", string.Empty, StringComparison.Ordinal);
            var json = path switch
            {
                "status" => """{"version":"1","apiVersion":13}""",
                "environments" => brokenNode
                    ? """[{"id":1,"name":"local","type":"local","status":"online"},{"id":5,"name":"vm1","type":"ssh","host":"vm1.lan","status":"online"}]"""
                    : """[{"id":1,"name":"local","type":"local","status":"online"}]""",
                "stacks?managedBy=matos" => new JsonArray(stacks.Keys.Select(name => (JsonNode)new JsonObject { ["name"] = name }).ToArray()).ToJsonString(),
                "stacks?managedBy=mattiverse" => "[]",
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
