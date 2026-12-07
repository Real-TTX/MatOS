using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Volumes;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;

namespace MatOS.Tests;

/// <summary>
/// The volumes at install time and the file manager (docs/ARCHITECTURE.md "Volumes and the file explorer", "The file manager"): every volume of an app is a data
/// folder, what it holds guessed from its mounts; the further folders of an app (MATOS_MOUNTS) read, checked and written into the compose file; the choices of a
/// volume and who uses it; a volume given to an app; the bin; the previews; uploads in parts and what runs as a job.
/// </summary>
public class FileManagerTests
{
    private static readonly IOptions<MatOSOptions> Options = Microsoft.Extensions.Options.Options.Create(new MatOSOptions());

    private const string Wiki = """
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
              - config:/app/config
              - /var/run/docker.sock:/var/run/docker.sock
          db:
            image: postgres:17
            volumes:
              - pgdata:/var/lib/postgresql/data
        volumes:
          uploads:
          config:
          pgdata:
          shared:
            external: true
            name: something
          unused:
        """;

    private static CatalogApp Entry(string yaml = Wiki) => CatalogParser.Parse(yaml, "wiki.yml");

    private static InstalledApp App(long? node = null) => new() { Id = 7, Slug = "wiki", Name = "Wiki", ProjectName = "matos-wiki", UiService = "web", UiPort = 3000, HostPort = 8102, NodeId = node };

    private static Dictionary<string, object> Parse(string yaml) => new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml);

    private static IDictionary<object, object> Map(object node) => (IDictionary<object, object>)node;

    // ---------------------------------------------------------------- every volume of an app

    [Fact]
    public void Every_named_volume_that_a_service_mounts_is_a_data_folder()
    {
        var app = Entry();
        // The one the entry names first, then the others in the order of the file: never an external one, one no service mounts, or a bind mount.
        Assert.Equal(["uploads", "config", "pgdata"], app.Folders.Select(f => f.Volume).ToArray());
        Assert.True(app.Folders[0].Declared);
        Assert.Equal((FolderKind.Settings, "The settings of web."), (app.Folders[1].Kind, app.Folders[1].Purpose));
        Assert.Equal(["web:/app/config"], app.Folders[1].Mounts);
        Assert.Equal((FolderKind.Database, true), (app.Folders[2].Kind, app.Folders[2].WantsLocalDisk));
    }

    [Fact]
    public void An_engine_keeps_only_the_folders_it_names()
    {
        var core = Entry(Wiki.Replace("  state: beta", "  state: beta\n  core: true", StringComparison.Ordinal));
        Assert.Equal(["uploads"], core.Folders.Select(f => f.Volume).ToArray());
    }

    [Theory]
    [InlineData("db:/var/lib/mysql", FolderKind.Database)]
    [InlineData("redis:/data", FolderKind.Database)]
    [InlineData("web:/config", FolderKind.Settings)]
    [InlineData("web:/var/log/app", FolderKind.Logs)]
    [InlineData("web:/backups", FolderKind.Backups)]
    [InlineData("web:/media/movies", FolderKind.Media)]
    [InlineData("web:/var/www/uploads", FolderKind.Files)]
    [InlineData("web:/root/.cache", FolderKind.Cache)]
    [InlineData("web:/srv/app", FolderKind.Data)]
    public void What_a_volume_holds_is_guessed_from_where_it_is_mounted(string mount, FolderKind kind)
        => Assert.Equal(kind, CatalogFolder.Guess([mount]));

    [Fact]
    public void A_found_volume_is_labelled_only_when_it_is_put_elsewhere()
    {
        var renderer = new ComposeRenderer(Options);
        var own = Parse(renderer.Render(Entry(), App()));
        var labels = Map(Map(Map(own["services"])["web"])["labels"]);
        Assert.Equal("own", labels["matos.folder.uploads"]);
        Assert.False(labels.ContainsKey("matos.folder.config"));

        var chosen = Parse(renderer.Render(Entry(), App(), folders: new Dictionary<string, string> { ["config"] = "nas-config" }));
        Assert.Equal("nas-config", Map(Map(Map(chosen["services"])["web"])["labels"])["matos.folder.config"]);
        Assert.Equal("nas-config", Map(Map(chosen["volumes"])["config"])["name"]);
        Assert.Equal("true", Map(Map(chosen["volumes"])["config"])["external"]);
    }

    // ---------------------------------------------------------------- further folders

    [Fact]
    public void Further_folders_are_read_and_written_in_their_own_form()
    {
        var mounts = AppMounts.Parse("web|nas-photos|/mnt/photos|ro; db|backup-share|/backups/|rw;broken|x;web|v|/p|maybe");
        Assert.Equal(2, mounts.Count);
        Assert.Equal(new AppMount("web", "nas-photos", "/mnt/photos", true), mounts[0]);
        Assert.Equal("web|nas-photos|/mnt/photos|ro;db|backup-share|/backups|rw", AppMounts.Format(mounts));
        Assert.Equal("matos-mount-1", AppMount.Alias(0));
        Assert.Equal("nas-photos at web:/mnt/photos, read-only", mounts[0].Describe());
        Assert.Empty(AppMounts.Parse(null));
        Assert.Equal(string.Empty, AppMounts.Format([]));
    }

    [Theory]
    [InlineData("/mnt/photos", "/mnt/photos")]
    [InlineData(" /mnt//photos/ ", "/mnt/photos")]
    [InlineData("/data/My Photos 2026", "/data/My Photos 2026")]
    [InlineData("mnt/photos", null)]
    [InlineData("/mnt/../etc", null)]
    [InlineData("/mnt/./x", null)]
    [InlineData("/mnt/a:b", null)]
    [InlineData("/mnt/a;b", null)]
    [InlineData("/mnt/a|b", null)]
    [InlineData("/mnt/a'b", null)]
    [InlineData("/", null)]
    [InlineData("", null)]
    public void A_folder_inside_the_app_is_a_plain_absolute_path(string path, string? normal)
        => Assert.Equal(normal, AppMounts.NormalizePath(path));

    [Fact]
    public void A_further_folder_is_checked_against_the_app()
    {
        var app = Entry();
        Assert.Empty(AppMounts.Validate(app, [new AppMount("web", "nas", "/mnt/photos", true), new AppMount("db", "dumps", "/dumps", false)]));
        Assert.Contains("no part called", Assert.Single(AppMounts.Validate(app, [new AppMount("worker", "nas", "/mnt/x", false)])));
        Assert.Contains("not the name of a volume", Assert.Single(AppMounts.Validate(app, [new AppMount("web", "bad name", "/mnt/x", false)])));
        Assert.Contains("system of the app", Assert.Single(AppMounts.Validate(app, [new AppMount("web", "nas", "/etc", false)])));
        Assert.Contains("system of the app", Assert.Single(AppMounts.Validate(app, [new AppMount("web", "nas", "/proc/self", false)])));
        Assert.Contains("used twice", Assert.Single(AppMounts.Validate(app, [new AppMount("web", "nas", "/mnt/x", false), new AppMount("web", "other", "/mnt/x/", false)])));
        // A place the app mounts itself is taken.
        Assert.Contains("used twice", Assert.Single(AppMounts.Validate(app, [new AppMount("web", "nas", "/app/uploads", false)])));
        Assert.Contains("at most", AppMounts.Validate(app, Enumerable.Range(0, AppMounts.Max + 1).Select(i => new AppMount("web", "v", "/mnt/" + i, false)).ToList())[0]);
    }

    [Fact]
    public void Further_folders_are_kept_with_the_variables_and_an_update_never_fails_on_them()
    {
        var app = Entry();
        var errors = new List<string>();
        var values = AppVariables.Resolve(app, new Dictionary<string, string?> { [AppMounts.Key] = "web|nas|/mnt/photos|ro" }, null, errors);
        Assert.Empty(errors);
        Assert.Equal("web|nas|/mnt/photos|ro", values[AppMounts.Key]);
        Assert.Single(AppVariables.Mounts(values));

        // Kept when the form does not name them; a mount that no longer fits the entry is dropped without an error.
        var kept = AppVariables.Resolve(app, new Dictionary<string, string?>(), new Dictionary<string, string>(values) { [AppMounts.Key] = "web|nas|/mnt/photos|ro;gone|nas|/x|rw" }, errors);
        Assert.Empty(errors);
        Assert.Equal("web|nas|/mnt/photos|ro", kept[AppMounts.Key]);

        // Typed ones are checked; an empty answer removes them.
        AppVariables.Resolve(app, new Dictionary<string, string?> { [AppMounts.Key] = "web|nas|/etc|rw" }, null, errors);
        Assert.Single(errors);
        var none = AppVariables.Resolve(app, new Dictionary<string, string?> { [AppMounts.Key] = "" }, values, errors = []);
        Assert.Empty(errors);
        Assert.False(none.ContainsKey(AppMounts.Key));
    }

    [Fact]
    public void A_further_folder_is_an_external_volume_in_its_service()
    {
        var mounts = new List<AppMount> { new("web", "nas-photos", "/mnt/photos", true), new("db", "dumps", "/dumps", false) };
        var compose = Parse(new ComposeRenderer(Options).Render(Entry(), App(), mounts: mounts));
        var volumes = Map(compose["volumes"]);
        Assert.Equal("nas-photos", Map(volumes["matos-mount-1"])["name"]);
        Assert.Equal("true", Map(volumes["matos-mount-1"])["external"]);
        Assert.Equal("dumps", Map(volumes["matos-mount-2"])["name"]);
        var web = Map(Map(compose["services"])["web"]);
        Assert.Contains("matos-mount-1:/mnt/photos:ro", (IList<object>)web["volumes"]);
        Assert.Equal("nas-photos:/mnt/photos:ro", Map(web["labels"])["matos.mount.1"]);
        var db = Map(Map(compose["services"])["db"]);
        Assert.Contains("matos-mount-2:/dumps", (IList<object>)db["volumes"]);
        Assert.False(Map(web["labels"]).ContainsKey("matos.mount.2"));
    }

    [Fact]
    public void A_network_share_is_mounted_without_the_files_of_the_image()
    {
        // Docker copies the files of an image into an empty volume; onto a share it cannot (times, owners), so a share is mounted with nocopy.
        var yaml = Wiki.Replace("      - config:/app/config", "      - config:/app/config:z\n      - type: volume\n        source: uploads\n        target: /more", StringComparison.Ordinal);
        var compose = Parse(new ComposeRenderer(Options).Render(Entry(yaml), App(),
            folders: new Dictionary<string, string> { ["uploads"] = "nas", ["config"] = "nas-config", ["pgdata"] = "local-db" },
            mounts: [new AppMount("web", "nas", "/mnt/n", true), new AppMount("web", "local-db", "/mnt/l", false)],
            shares: new HashSet<string> { "nas", "nas-config" }));
        var web = (IList<object>)Map(Map(compose["services"])["web"])["volumes"];
        Assert.Contains("uploads:/app/uploads:nocopy", web);
        Assert.Contains("config:/app/config:z,nocopy", web);
        Assert.Equal("true", Map(Map(web.OfType<IDictionary<object, object>>().Single(m => (string)m["target"] == "/more"))["volume"])["nocopy"]);
        Assert.Contains("matos-mount-1:/mnt/n:ro,nocopy", web);
        Assert.Contains("matos-mount-2:/mnt/l", web);
        // A volume of this machine keeps the files of the image.
        Assert.Contains("pgdata:/var/lib/postgresql/data", (IList<object>)Map(Map(compose["services"])["db"])["volumes"]);
    }

    [Fact]
    public void On_another_node_the_chosen_volumes_of_that_node_are_rendered_as_here()
    {
        // docs/ARCHITECTURE.md "Nodes": an app on a node chooses among the volumes of its node; the compose file names them as external volumes, as on this machine.
        var compose = Parse(new ComposeRenderer(Options).Render(Entry(), App(node: 3),
            folders: new Dictionary<string, string> { ["uploads"] = "node-photos" },
            mounts: [new AppMount("web", "nas", "/mnt/x", true)],
            shares: new HashSet<string> { "nas" }));
        var volumes = Map(compose["volumes"]);
        Assert.Equal("nas", Map(volumes["matos-mount-1"])["name"]);
        Assert.Equal("true", Map(volumes["matos-mount-1"])["external"]);
        Assert.Equal("node-photos", Map(volumes["uploads"])["name"]);
        Assert.Equal("true", Map(volumes["uploads"])["external"]);
        var web = Map(Map(compose["services"])["web"]);
        Assert.Contains("matos-mount-1:/mnt/x:ro,nocopy", (IList<object>)web["volumes"]);
        Assert.Equal("node-photos", Map(web["labels"])["matos.folder.uploads"]);
        // Still no shared network there.
        Assert.False(compose.ContainsKey("networks") && Map(compose["networks"]).ContainsKey("matos"));
    }

    // ---------------------------------------------------------------- choices, uses, giving a volume to an app

    private static VolumeView Volume(string json, params InstalledApp[] apps) => VolumeService.Parse(JsonNode.Parse(json)!.AsObject(), apps);

    [Fact]
    public void A_volume_can_be_chosen_when_it_is_MatOS_s_own_or_no_app_owns_it()
    {
        var app = App();
        var own = Volume("""{"name":"nas","kind":"smb","managedBy":"matos","containers":[]}""");
        var leftOver = Volume("""{"name":"matos-old_data","kind":"local","stack":"matos-old","containers":[]}""");
        var otherProject = Volume("""{"name":"shop_db","kind":"local","stack":"shop","containers":[]}""");
        var anonymous = Volume("""{"name":"0f3a9c","kind":"local","containers":[]}""");
        var ofApp = Volume("""{"name":"matos-wiki_uploads","kind":"local","stack":"matos-wiki","containers":[]}""", app);
        var otherTool = Volume("""{"name":"portainer","kind":"local","managedBy":"someone","containers":[]}""");
        var driver = Volume("""{"name":"weird","kind":"other","containers":[]}""");
        var copyOfMatOS = Volume("""{"name":"restore-copy","kind":"local","managedBy":"mattiverse","containers":[]}""");
        Assert.Equal(["nas", "restore-copy", "matos-old_data"],
            VolumeService.Choices([leftOver, ofApp, own, otherTool, driver, copyOfMatOS, otherProject, anonymous], "matos").Select(v => v.Name).ToArray());
    }

    [Fact]
    public void What_an_app_keeps_on_volumes_of_its_choice()
    {
        var catalog = Entry();
        var values = new Dictionary<string, string> { ["MATOS_FOLDER_UPLOADS"] = "nas", ["MATOS_FOLDER_CONFIG"] = "", [AppMounts.Key] = "web|nas|/mnt/n|ro" };
        var uses = VolumeService.Uses(App(), catalog, values).ToList();
        Assert.Equal(2, uses.Count);
        Assert.Equal(("nas", "Uploads", "uploads"), (uses[0].Volume, uses[0].What, uses[0].Folder));
        Assert.Equal(("nas", "web:/mnt/n (read-only)"), (uses[1].Volume, uses[1].What));
        Assert.NotNull(uses[1].Mount);
    }

    [Fact]
    public void A_volume_given_to_an_app_becomes_a_data_folder_or_a_further_folder()
    {
        var catalog = Entry();
        var values = new Dictionary<string, string> { ["MATOS_FOLDER_UPLOADS"] = "", [AppMounts.Key] = "web|old|/mnt/n|rw" };
        var asFolder = VolumeJobs.Choices(catalog, values, "nas", new VolumeTarget(7, "config", null));
        Assert.Equal("nas", asFolder["MATOS_FOLDER_CONFIG"]);
        Assert.Equal(string.Empty, asFolder["MATOS_FOLDER_UPLOADS"]);
        Assert.False(asFolder.ContainsKey(AppMounts.Key));

        // A further folder at the same place replaces the one there.
        var asMount = VolumeJobs.Choices(catalog, values, "nas", new VolumeTarget(7, null, new AppMount("web", "x", "/mnt/n/", true)));
        Assert.Equal("web|nas|/mnt/n|ro", asMount[AppMounts.Key]);
        var added = VolumeJobs.Choices(catalog, values, "nas", new VolumeTarget(7, null, new AppMount("web", "x", "/mnt/m", false)));
        Assert.Equal("web|old|/mnt/n|rw;web|nas|/mnt/m|rw", added[AppMounts.Key]);

        Assert.Throws<InvalidOperationException>(() => VolumeJobs.Choices(catalog, values, "nas", new VolumeTarget(7, "nope", null)));
    }

    // ---------------------------------------------------------------- the bin

    [Fact]
    public void A_thing_in_the_bin_knows_when_it_was_deleted_and_where_it_came_from()
    {
        var at = new DateTime(2026, 11, 30, 10, 15, 0, DateTimeKind.Utc);
        var id = FileBin.NewId(at, "Photos/2026/Holiday ä");
        Assert.Matches(@"^20261130T101500Z-[0-9a-f]{6}~[A-Za-z0-9_-]+$", id);
        Assert.Equal((at, "Photos/2026/Holiday ä"), FileBin.ParseId(id));
        Assert.Equal((at, (string?)""), FileBin.ParseId(FileBin.NewId(at, "")));

        // A very deep folder is not kept: the thing comes back to the top.
        var deep = FileBin.NewId(at, string.Join('/', Enumerable.Repeat("folder", 40)));
        Assert.DoesNotContain("~", deep);
        Assert.Equal((at, (string?)null), FileBin.ParseId(deep));

        Assert.Null(FileBin.ParseId("photo.jpg"));
        Assert.Null(FileBin.ParseId("20261399T999999Z-abcdef"));
        // A place that would lead out or into the bin itself is no place.
        Assert.Null(FileBin.ParseId("20261130T101500Z-abcdef~" + Convert.ToBase64String("../etc"u8.ToArray()).TrimEnd('='))!.Value.Parent);
        Assert.Null(FileBin.ParseId("20261130T101500Z-abcdef~" + Convert.ToBase64String(".matos-bin/x"u8.ToArray()).TrimEnd('='))!.Value.Parent);

        var item = new BinItem(id, "beach.jpg", false, 10, at, "Photos");
        Assert.Equal($".matos-bin/{id}/beach.jpg", item.Path);
        Assert.Equal("Photos/beach.jpg", item.Origin);
        Assert.Equal("beach.jpg", (item with { Parent = null }).Origin);
    }

    [Fact]
    public void Only_a_writable_volume_of_MatOS_has_a_bin()
    {
        var app = App();
        Assert.True(FileBin.HasBin(Volume("""{"name":"nas","kind":"smb","managedBy":"matos","containers":[]}""")));
        Assert.False(FileBin.HasBin(Volume("""{"name":"nas","kind":"smb","managedBy":"matos","readOnly":true,"containers":[]}""")));
        Assert.False(FileBin.HasBin(Volume("""{"name":"matos-wiki_uploads","kind":"local","stack":"matos-wiki","containers":[]}""", app)));
        Assert.False(FileBin.HasBin(Volume("""{"name":"foreign","kind":"local","containers":[]}""")));
        Assert.True(FileBin.IsInBin(".matos-bin"));
        Assert.True(FileBin.IsInBin(".matos-bin/x/y"));
        Assert.False(FileBin.IsInBin(".matos-binary"));
    }

    [Fact]
    public void A_name_that_is_taken_gets_a_number()
    {
        Assert.Equal("a.jpg", FileBin.FreeName("a.jpg", ["b.jpg"]));
        Assert.Equal("a (2).jpg", FileBin.FreeName("a.jpg", ["a.jpg"]));
        Assert.Equal("a (3).jpg", FileBin.FreeName("a.jpg", ["a.jpg", "a (2).jpg"]));
        Assert.Equal("folder (2)", FileBin.FreeName("folder", ["folder"]));
        Assert.Equal(".env (2)", FileBin.FreeName(".env", [".env"]));
    }

    // ---------------------------------------------------------------- previews, uploads, jobs

    [Theory]
    [InlineData("a.PNG", FilePreview.Image, "image/png")]
    [InlineData("report.pdf", FilePreview.Pdf, "application/pdf")]
    [InlineData("film.mp4", FilePreview.Video, "video/mp4")]
    [InlineData("clip.webm", FilePreview.Video, "video/webm")]
    [InlineData("song.mp3", FilePreview.Audio, "audio/mpeg")]
    [InlineData("notes.md", FilePreview.Text, null)]
    [InlineData("page.html", FilePreview.Text, null)]
    [InlineData("archive.zip", FilePreview.None, null)]
    public void The_preview_and_the_type_a_file_is_shown_with(string name, FilePreview preview, string? type)
    {
        Assert.Equal(preview, VolumePaths.PreviewOf(name));
        Assert.Equal(type, VolumePaths.InlineType(name));
    }

    [Fact]
    public void An_upload_in_parts_lies_beside_its_place_until_it_is_complete()
    {
        Assert.Equal("Photos/.big.iso" + FileManagerService.PartialSuffix, FileManagerService.PartialPath("Photos/big.iso"));
        Assert.Equal(".a" + FileManagerService.PartialSuffix, FileManagerService.PartialPath("a"));
    }

    [Fact]
    public void What_may_take_long_runs_as_a_job()
    {
        var files = new[] { new FileItem("a", "x.txt") };
        var folder = new[] { new FileItem("a", "photos") };
        Func<FileItem, bool> isFolder = i => i.Path == "photos";
        Assert.False(FileManagerService.NeedsJob(files, "a", move: true, isFolder));
        Assert.False(FileManagerService.NeedsJob(files, "a", move: false, isFolder));
        Assert.False(FileManagerService.NeedsJob(folder, "a", move: true, isFolder));
        Assert.True(FileManagerService.NeedsJob(folder, "a", move: false, isFolder));
        Assert.True(FileManagerService.NeedsJob(files, "b", move: true, isFolder));
        Assert.True(FileManagerService.NeedsJob(files, "b", move: false, isFolder));
    }

    [Fact]
    public async Task A_part_that_does_not_fit_the_file_is_refused_before_MatDock_is_asked()
    {
        var service = new FileManagerService(null!, null!, null!, null!);
        Assert.Contains("does not fit", (await service.UploadPartAsync("v", "a", 10, 5, false, Stream.Null, 1)).Error);
        Assert.Contains("does not fit", (await service.UploadPartAsync("v", "a", -1, 5, false, Stream.Null, 1)).Error);
        Assert.Contains("GB", (await service.UploadPartAsync("v", "a", 0, FileManagerService.MaxFileBytes + 1, false, Stream.Null, 1)).Error);
    }
}
