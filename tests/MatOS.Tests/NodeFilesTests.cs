using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Mcp;
using MatOS.Core.Nodes;
using MatOS.Core.Security;
using MatOS.Core.Volumes;
using MatOS.Web.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>
/// Files, the volumes and the storage of an app across nodes (docs/ARCHITECTURE.md "Nodes", "The file manager", "Volumes and the file explorer"): every call of
/// MatDock for a volume or a file of a node names it (<c>?environment=</c>), the computers of Files, the apps a volume of a node belongs to, the tab Storage asking
/// the app's node, the apps that run on this machine only, and the nodes of the MCP tools.
/// </summary>
public class NodeFilesTests
{
    // ---------------------------------------------------------------- a MatDock that records every request

    private sealed class RecordingMatDock : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _answers = new(StringComparer.Ordinal);
        private readonly HashSet<string> _missing = new(StringComparer.Ordinal);

        /// <summary>Every request as <c>METHOD path?query</c> (the path without <c>/api/v1/</c>).</summary>
        public List<string> Seen { get; } = [];

        public RecordingMatDock On(string request, string json)
        {
            _answers[request] = json;
            return this;
        }

        /// <summary>The request is answered 404 (nothing there).</summary>
        public RecordingMatDock Missing(string request)
        {
            _missing.Add(request);
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery.Replace("/api/v1/", string.Empty, StringComparison.Ordinal);
            var key = $"{request.Method} {Uri.UnescapeDataString(path)}";
            Seen.Add(key);
            if (_missing.Contains(key))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("""{"error":"nothing there"}""", Encoding.UTF8, "application/json") });
            }

            return Task.FromResult(_answers.TryGetValue(key, out var json)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") });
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

    private static MatDockClient Client(RecordingMatDock matdock) => new(new Locator(), new Factory(matdock));

    // ---------------------------------------------------------------- MatDockClient: the node goes with every call

    [Fact]
    public async Task Every_call_of_a_volume_and_its_files_on_a_node_names_the_node()
    {
        var matdock = new RecordingMatDock();
        var client = Client(matdock);
        // The content is consumed (and disposed) by the request: a stream each.

        await client.ListFilesAsync("data", "a b", node: 5);
        await client.StatFileAsync("data", "a", node: 5);
        await client.ReadFileAsync("data", "a.txt", node: 5);
        (await client.DownloadFileAsync("data", "a.txt", range: "bytes=0-1", node: 5)).Dispose();
        await client.UploadFileAsync("data", "a.txt", new MemoryStream([1, 2, 3]), 3, overwrite: true, node: 5);
        await client.AppendFileAsync("data", "a.txt", new MemoryStream([1, 2, 3]), 3, node: 5);
        await client.MakeFolderAsync("data", "new", node: 5);
        await client.MoveFileAsync("data", "a", "b", node: 5);
        await client.CopyFileAsync("data", "a", "c", node: 5);
        await client.DeleteFileAsync("data", "c", node: 5);
        await client.SearchFilesAsync("data", "", "photo", node: 5);
        (await client.ArchiveAsync("data", ["a", "b"], node: 5)).Dispose();
        await client.TransferAsync("data", "a", "other", "", move: false, node: 5);
        await client.ListVolumesAsync(sizes: false, node: 5);
        await client.GetVolumeAsync("data", size: true, node: 5);
        await client.GetVolumeSpaceAsync("data", node: 5);
        await client.CreateVolumeAsync(new JsonObject { ["name"] = "x" }, node: 5);
        await client.TestVolumeAsync("x", node: 5);
        await client.TestVolumeInputAsync(new JsonObject(), node: 5);
        await client.DeleteVolumeAsync("x", node: 5);

        Assert.Equal(20, matdock.Seen.Count);
        Assert.All(matdock.Seen, s => Assert.Contains("environment=5", s, StringComparison.Ordinal));
        Assert.Contains("GET volumes/data/files?path=a b&environment=5", matdock.Seen);
        Assert.Contains("GET volumes/data/files/archive?path=a&path=b&environment=5", matdock.Seen);
        Assert.Contains("POST volumes/transfer?environment=5", matdock.Seen);
        // The mark of a delete follows the node with &, never a second ?.
        Assert.Contains("DELETE volumes/x?environment=5&managedBy=matos", matdock.Seen);
    }

    [Fact]
    public async Task On_this_machine_the_calls_stay_as_they_were()
    {
        var matdock = new RecordingMatDock();
        var client = Client(matdock);

        await client.ListFilesAsync("data", "docs");
        await client.TransferAsync("data", "a", "other", "", move: true);
        await client.DeleteVolumeAsync("x");

        Assert.Equal(["GET volumes/data/files?path=docs", "POST volumes/transfer", "DELETE volumes/x?managedBy=matos"], matdock.Seen);
    }

    [Fact]
    public async Task The_file_manager_passes_its_node_to_every_call_of_a_job()
    {
        var matdock = new RecordingMatDock()
            .On("GET status", """{"version":"1","apiVersion":13}""")
            .On("GET volumes/data/files?path=&environment=5", """{"path":"","entries":[]}""")
            .On("GET volumes/data/files?path=docs&environment=5", """{"path":"docs","entries":[]}""");
        await using var database = await TestDatabase.CreateAsync();
        var (volumes, files) = Services(matdock, database);
        var log = new List<string>();

        await files.RunTransferAsync([new FileItem("data", "a.txt"), new FileItem("data", "b.txt")], "data", "docs", move: true, log.Add, node: 5);
        await files.RunDeleteAsync("data", ["docs/a.txt"], log.Add, node: 5);
        Assert.Null(await files.MakeFolderAsync("data", "", "new", node: 5));
        Assert.Empty(await files.ToBinAsync("data", ["c.txt"], node: 5));

        Assert.NotEmpty(matdock.Seen);
        Assert.All(matdock.Seen.Where(s => !s.StartsWith("GET status", StringComparison.Ordinal) && !s.StartsWith("GET environments", StringComparison.Ordinal)),
            s => Assert.Contains("environment=5", s, StringComparison.Ordinal));
        _ = volumes;
    }

    // ---------------------------------------------------------------- the computers of Files

    private static NodeInfo Node(long id, string name, bool local = false, string status = "online", bool enabled = true)
        => new(id, name, local, local ? null : name + ".lan", 22, "root", status, enabled, "27", "matos", null, null, null, null);

    [Fact]
    public void Files_lists_this_machine_first_then_the_nodes_by_name_and_says_which_is_not_online()
    {
        var nodes = new[] { Node(1, "local", local: true), Node(7, "vm-b"), Node(5, "VM-a", status: "offline") };

        var computers = FileGroups.Computers(nodes, current: 7);

        Assert.Equal(["This machine", "VM-a", "vm-b"], computers.Select(c => c.Name).ToArray());
        Assert.Equal(new long?[] { null, 5, 7 }, computers.Select(c => c.Node).ToArray());
        Assert.Equal([true, false, true], computers.Select(c => c.Online).ToArray());
        Assert.Equal("Offline", computers[1].Status);
        Assert.Equal([false, false, true], computers.Select(c => c.Current).ToArray());
        Assert.Equal(["/Files", "/Files?node=5", "/Files?node=7"], computers.Select(c => c.Href).ToArray());
    }

    [Fact]
    public void Files_has_no_switcher_without_nodes_and_a_node_it_does_not_know_is_this_machine()
    {
        Assert.Empty(FileGroups.Computers([Node(1, "local", local: true)], current: null));
        Assert.Empty(FileGroups.Computers([], current: 3));

        var computers = FileGroups.Computers([Node(1, "local", local: true), Node(5, "vm1")], current: 99);
        Assert.True(computers[0].Current);
        Assert.False(computers[1].Current);
        // The id of the local environment is never a node of the page.
        Assert.True(FileGroups.Computers([Node(1, "local", local: true), Node(5, "vm1")], current: 1)[0].Current);
    }

    [Fact]
    public void A_link_between_the_pages_keeps_the_node()
    {
        Assert.Equal("/Volumes/Edit", NodeQuery.With("/Volumes/Edit", null));
        Assert.Equal("/Volumes/Edit?node=5", NodeQuery.With("/Volumes/Edit", 5));
        Assert.Equal("/Files?volume=data&node=5", NodeQuery.With("/Files?volume=data", 5));
        Assert.Null(NodeQuery.Tabs([], "/Volumes"));
        var tabs = NodeQuery.Tabs(FileGroups.Computers([Node(1, "local", local: true), Node(5, "vm1", status: "offline")], 5), "/Volumes")!;
        Assert.Equal(["/Volumes", "/Volumes?node=5"], tabs.Tabs.Select(t => t.Href).ToArray());
        Assert.Equal("offline", tabs.Tabs[1].Badge);
        Assert.True(tabs.Tabs[1].Active);
    }

    // ---------------------------------------------------------------- the volumes of a node belong to the apps of that node

    private static readonly InstalledApp WikiHere = new() { Id = 1, Slug = "wiki", Name = "Wiki", ProjectName = "matos-wiki" };

    private static readonly InstalledApp WikiThere = new() { Id = 2, Slug = "wiki-2", Name = "Wiki on vm1", ProjectName = "matos-wiki", NodeId = 5 };

    private static FileRoot RootOn(string json, long? node, params InstalledApp[] apps)
        => FileManagerService.Root(VolumeService.Parse(JsonNode.Parse(json)!.AsObject(), VolumeService.AppsOn(apps, node)) with { Node = node, NodeName = node is null ? null : "vm1" });

    [Fact]
    public void A_volume_of_a_node_belongs_only_to_an_app_on_that_node_and_its_group_is_named_after_it()
    {
        const string json = """{"name":"matos-wiki_uploads","kind":"local","stack":"matos-wiki","containers":["matos-wiki-web"]}""";

        var there = RootOn(json, 5, WikiHere, WikiThere);
        Assert.Same(WikiThere, there.Volume.Owner);
        Assert.Equal(["Wiki on vm1"], there.Volume.Users);
        var group = Assert.Single(FileGroups.ByApp([there]));
        Assert.Equal((FileGroupKind.App, "Wiki on vm1", "uploads"), (group.Kind, group.Name, group.Places[0].ShortName));

        // The same project on a node with no app of it: the volume is left over there, never the app of this machine.
        var orphan = RootOn(json, 5, WikiHere);
        Assert.Null(orphan.Volume.Owner);
        Assert.Equal(FileGroupKind.Stack, Assert.Single(FileGroups.ByApp([orphan])).Kind);
        Assert.Same(WikiHere, RootOn(json, null, WikiHere, WikiThere).Volume.Owner);
    }

    [Fact]
    public void A_volume_of_a_node_names_the_node_where_this_machine_was_said()
    {
        var local = RootOn("""{"name":"photos","kind":"local","managedBy":"matos","containers":[]}""", 5).Volume;
        var folder = RootOn("""{"name":"media","kind":"folder","folderPath":"/srv/media","managedBy":"matos","containers":[]}""", 5).Volume;
        Assert.Equal(("vm1", "On vm1"), (local.Address, local.KindLabel));
        Assert.Equal(("/srv/media on vm1", "A folder of vm1"), (folder.Address, folder.KindLabel));
        Assert.Equal("media – /srv/media on vm1", DataFoldersView.Label(folder));
        Assert.Equal("photos – on vm1", DataFoldersView.Label(local));
        // On this machine nothing changes.
        Assert.Equal(("This machine", "On this machine"), (RootOn("""{"name":"p","kind":"local","containers":[]}""", null).Volume.Address, VolumeView.LabelOf(VolumeKind.Local)));
    }

    // ---------------------------------------------------------------- the tab Storage asks the app's node

    private const string WikiEntry = """
        x-matos:
          id: wiki
          name: Wiki
          state: beta
          ui: { service: web, port: 3000 }
          folders:
            - volume: uploads
              name: Uploads
        services:
          web:
            image: example/wiki
            volumes:
              - uploads:/app/uploads
        volumes:
          uploads:
        """;

    private static (VolumeService Volumes, FileManagerService Files) Services(RecordingMatDock matdock, TestDatabase database)
    {
        var client = Client(matdock);
        var cache = new MemoryCache(new MemoryCacheOptions());
        var protector = new DataProtectionSecretProtector(new EphemeralDataProtectionProvider());
        var nodes = new NodeService(client, database.Db, cache, NullLogger<NodeService>.Instance);
        var catalog = new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), NullLogger<CatalogService>.Instance);
        var volumes = new VolumeService(client, new MatDockEngine(client, cache), database.Db, catalog, protector, cache,
            Microsoft.Extensions.Options.Options.Create(new MatOSOptions()), nodes, NullLogger<VolumeService>.Instance);
        return (volumes, new FileManagerService(client, new MatDockEngine(client, cache), volumes, cache));
    }

    private const string Environments = """[{"id":1,"name":"local","type":"local","status":"online"},{"id":5,"name":"vm1","type":"ssh","host":"vm1.lan","status":"STATUS"}]""";

    [Fact]
    public async Task The_tab_Storage_asks_the_node_of_the_app_for_its_volume_its_size_and_the_free_space()
    {
        var matdock = new RecordingMatDock()
            .On("GET status", """{"version":"1","apiVersion":13}""")
            .On("GET environments", Environments.Replace("STATUS", "online", StringComparison.Ordinal))
            .On("GET volumes/matos-wiki_uploads?size=true&environment=5", """{"name":"matos-wiki_uploads","kind":"local","stack":"matos-wiki","sizeBytes":4096,"containers":[]}""")
            .On("GET volumes/matos-wiki_uploads/space?environment=5", """{"totalBytes":1000000,"freeBytes":250000}""");
        await using var database = await TestDatabase.CreateAsync();
        var app = new InstalledApp { Slug = "wiki", Name = "Wiki", CatalogId = "wiki", ProjectName = "matos-wiki", NodeId = 5, NodeAddress = "vm1.lan", VariablesJson = "{}" };
        database.Db.InstalledApps.Add(app);
        await database.Db.SaveChangesAsync();
        var (volumes, _) = Services(matdock, database);

        var row = Assert.Single(await volumes.StorageOfAsync(app, CatalogParser.Parse(WikiEntry, "wiki.yml")));

        Assert.True(row.Own);
        Assert.NotNull(row.Volume);
        Assert.Equal((4096L, 250000L, 1000000L), (row.Volume!.SizeBytes!.Value, row.FreeBytes!.Value, row.TotalBytes!.Value));
        Assert.Equal((5L, "vm1"), (row.Volume.Node!.Value, row.Volume.NodeName!));
        Assert.Equal(app.Id, row.Volume.Owner?.Id);
        Assert.DoesNotContain(matdock.Seen, s => s.StartsWith("GET volumes/", StringComparison.Ordinal) && !s.Contains("environment=5", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_node_that_is_not_online_is_not_asked_for_the_storage_of_its_app()
    {
        var matdock = new RecordingMatDock()
            .On("GET status", """{"version":"1","apiVersion":13}""")
            .On("GET environments", Environments.Replace("STATUS", "offline", StringComparison.Ordinal));
        await using var database = await TestDatabase.CreateAsync();
        var app = new InstalledApp { Slug = "wiki", Name = "Wiki", CatalogId = "wiki", ProjectName = "matos-wiki", NodeId = 5, VariablesJson = "{}" };
        var (volumes, _) = Services(matdock, database);

        var row = Assert.Single(await volumes.StorageOfAsync(app, CatalogParser.Parse(WikiEntry, "wiki.yml")));

        Assert.Null(row.Volume);
        Assert.DoesNotContain(matdock.Seen, s => s.StartsWith("GET volumes", StringComparison.Ordinal));
        Assert.Contains("vm1 is not online (Offline)", await volumes.NodeProblemAsync(5));
        Assert.Null(await volumes.NodeProblemAsync(null));
        Assert.Contains("does not know", await volumes.NodeProblemAsync(42));
        Assert.Empty(await volumes.ChoicesAsync(node: 5));
    }

    // ---------------------------------------------------------------- an image only this machine has

    private static CatalogApp Entry(string service) => CatalogParser.Parse($$"""
        x-matos:
          id: thing
          name: Thing
          state: beta
          ui: { service: web, port: 80 }
        services:
          web:
        {{service}}
        """, "thing.yml");

    [Fact]
    public void An_app_whose_image_is_only_on_this_machine_runs_here_only()
    {
        Assert.Null(AppService.LocalOnly(Entry("    image: nginx:1.27")));
        Assert.Contains("not in a registry", AppService.LocalOnly(Entry("    image: matos-thing:1\n    pull_policy: never")));
        Assert.NotNull(AppService.LocalOnly(Entry("    image: thing:dev\n    build: .")));
        Assert.NotNull(AppService.LocalOnly(Entry("    image: thing:dev\n    pull_policy: build")));
        var built = Entry("    image: nginx:1.27");
        built.MadeHere = true;
        Assert.StartsWith("Thing runs on this machine only: it is built on this machine", AppService.LocalOnly(built));
    }

    [Fact]
    public void Such_an_app_is_not_moved_to_a_node_but_may_come_back_to_this_machine()
    {
        var local = Entry("    image: matos-thing:1\n    pull_policy: never");
        var here = new InstalledApp { Name = "Thing", Engine = "matdock", Lifecycle = AppLifecycle.Installed };
        var there = new InstalledApp { Name = "Thing", Engine = "matdock", Lifecycle = AppLifecycle.Installed, NodeId = 5 };

        Assert.Equal(AppService.LocalOnly(local), AppService.CannotMove(here, local));
        Assert.Null(AppService.CannotMove(there, local));
        Assert.Null(AppService.CannotMove(here, Entry("    image: nginx:1.27")));
        Assert.Contains("part of MatOS", AppService.CannotMove(new InstalledApp { Name = "MatDock", IsCore = true }, local));
    }

    [Fact]
    public void The_volumes_of_its_choice_are_what_keeps_an_app_from_moving()
    {
        var entry = CatalogParser.Parse(WikiEntry, "wiki.yml");
        Assert.Empty(AppService.ChosenVolumes(entry, new Dictionary<string, string>()));
        var chosen = AppService.ChosenVolumes(entry, new Dictionary<string, string> { [entry.Folders[0].Key] = "nas", [AppMounts.Key] = "web|nas|/mnt/n|ro;web|media|/mnt/m|rw" });
        Assert.Equal(["nas", "media"], chosen);
    }

    // ---------------------------------------------------------------- the nodes of the MCP tools

    [Fact]
    public void A_tool_names_a_node_by_its_id_or_its_name_and_this_machine_by_its_words()
    {
        var nodes = new[] { Node(1, "local", local: true), Node(5, "VM1"), Node(7, "vm2", status: "offline"), Node(9, "vm3", enabled: false) };

        Assert.Equal(5, McpRules.FindNode(nodes, "5")?.Id);
        Assert.Equal(5, McpRules.FindNode(nodes, " vm1 ")?.Id);
        Assert.True(McpRules.FindNode(nodes, "This machine")!.IsLocal);
        Assert.True(McpRules.FindNode(nodes, "local")!.IsLocal);
        Assert.Null(McpRules.FindNode(nodes, "nowhere"));
        Assert.Null(McpRules.FindNode(nodes, ""));

        Assert.Null(McpRules.NodeProblem(nodes[0], "This machine"));
        Assert.Null(McpRules.NodeProblem(nodes[1], "vm1"));
        Assert.Contains("list_nodes", McpRules.NodeProblem(null, "nowhere"));
        Assert.Contains("not online", McpRules.NodeProblem(nodes[2], "vm2"));
        Assert.Contains("switched off", McpRules.NodeProblem(nodes[3], "vm3"));
    }

    // ---------------------------------------------------------------- copy and move between two computers

    [Fact]
    public async Task A_file_moved_from_a_node_to_this_machine_is_read_there_written_here_and_removed_there()
    {
        var matdock = new RecordingMatDock()
            .On("GET status", """{"version":"1","apiVersion":13}""")
            .On("GET environments", Environments.Replace("STATUS", "online", StringComparison.Ordinal))
            .On("GET volumes/backup/files?path=", """{"entries":[{"name":"notes.txt","isDirectory":false,"size":3}]}""")
            .On("GET volumes/data/files/stat?path=notes.txt&environment=5", """{"name":"notes.txt","isDirectory":false,"size":5}""")
            .On("GET volumes/data/files/download?path=notes.txt&environment=5", "hello")
            .Missing("GET volumes/backup/files/stat?path=notes (2).txt");
        await using var database = await TestDatabase.CreateAsync();
        var (_, files) = Services(matdock, database);
        var log = new List<string>();

        await files.RunAcrossAsync([new FileItem("data", "notes.txt")], 5, "backup", string.Empty, null, move: true, log.Add);

        // A name that is taken there gets a free one; read on the node, written here (no environment), then removed on the node.
        Assert.Contains("GET volumes/data/files/download?path=notes.txt&environment=5", matdock.Seen);
        Assert.Contains(matdock.Seen, r => r.StartsWith("PUT volumes/backup/files?path=notes (2).txt&overwrite=", StringComparison.Ordinal));
        Assert.DoesNotContain(matdock.Seen, r => r.StartsWith("PUT ", StringComparison.Ordinal) && r.Contains("environment", StringComparison.Ordinal));
        Assert.Equal("DELETE volumes/data/files?path=notes.txt&environment=5", matdock.Seen[^1]);
        Assert.Contains(log, l => l.Contains("1 file (5 B)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_folder_goes_to_another_node_with_everything_in_it_and_a_copy_keeps_it_where_it_was()
    {
        var matdock = new RecordingMatDock()
            .On("GET status", """{"version":"1","apiVersion":13}""")
            .On("GET environments", Environments.Replace("STATUS", "online", StringComparison.Ordinal))
            .On("GET volumes/archive/files?path=&environment=5", """{"entries":[]}""")
            .On("GET volumes/photos/files/stat?path=2026", """{"name":"2026","isDirectory":true,"size":0}""")
            .On("GET volumes/photos/files?path=2026", """{"entries":[{"name":"a.jpg","isDirectory":false,"size":2},{"name":"empty","isDirectory":true,"size":0}]}""")
            .On("GET volumes/photos/files?path=2026/empty", """{"entries":[]}""")
            .On("GET volumes/photos/files/download?path=2026/a.jpg", "ab")
            .Missing("GET volumes/archive/files/stat?path=2026/a.jpg&environment=5");
        await using var database = await TestDatabase.CreateAsync();
        var (_, files) = Services(matdock, database);

        await files.RunAcrossAsync([new FileItem("photos", "2026")], null, "archive", string.Empty, 5, move: false, _ => { });

        // The folder and the empty folder in it are made on the node, the file written there; nothing is removed.
        Assert.Equal(2, matdock.Seen.Count(r => r == "POST volumes/archive/files/folder?environment=5"));
        Assert.Contains(matdock.Seen, r => r.StartsWith("PUT volumes/archive/files?path=2026/a.jpg", StringComparison.Ordinal) && r.EndsWith("environment=5", StringComparison.Ordinal));
        Assert.DoesNotContain(matdock.Seen, r => r.StartsWith("DELETE ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, null, false, null)]
    [InlineData("", 5L, false, 5L)]
    [InlineData("0", 5L, true, null)]
    [InlineData("5", 5L, false, 5L)]
    [InlineData("7", 5L, true, 7L)]
    [InlineData("7", null, true, 7L)]
    [InlineData("0", null, false, null)]
    public void The_computer_a_transfer_goes_to_is_the_same_unless_another_is_named(string? toNode, long? node, bool other, long? to)
    {
        var computer = MatOS.Web.Infrastructure.FileEndpoints.ComputerOf(toNode, node);
        Assert.NotNull(computer);
        Assert.Equal((other, to), computer.Value);
    }

    [Fact]
    public void A_transfer_to_something_that_is_no_computer_is_refused()
        => Assert.Null(MatOS.Web.Infrastructure.FileEndpoints.ComputerOf("vm1", null));
}
