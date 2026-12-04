using System.Text.Json.Nodes;
using MatOS.Core.Catalog;
using MatOS.Core.Entities;
using MatOS.Core.Volumes;
using MatOS.Web.Support;

namespace MatOS.Tests;

/// <summary>
/// The choices of an install (docs/CATALOG.md "Choices for the home screen", docs/ARCHITECTURE.md "Volumes and the file explorer"): the launchers of an entry's
/// home.extras taken or left, kept as a variable and read by the home screen; a folder of this machine as a volume (MatDock apiVersion 13): its rules, MatDock's
/// answer in MatOS's words, and the choice "A folder of this machine…" of the forms.
/// </summary>
public class InstallChoicesTests
{
    private const string Gate = """
        x-matos:
          id: gate
          name: Gate
          state: beta
          platform: true
          ui: { service: web, port: 8080 }
          home:
            extras:
              - id: quick-connect
                label: Quick connect apps
                text: One click, a host, Enter.
                launchers: [terminal, ssh, " rdp ", vnc, ssh]
              - id: extras-off
                label: More
                launchers: [more]
                default: false
        services:
          web:
            image: example/gate
        """;

    private static CatalogApp Entry(string yaml = Gate) => CatalogParser.Parse(yaml, "gate.yml");

    private static CatalogApp BuiltIn(string id)
    {
        using var stream = typeof(CatalogService).Assembly.GetManifestResourceStream($"catalog/{id}.yml")!;
        using var reader = new StreamReader(stream);
        return CatalogParser.Parse(reader.ReadToEnd(), id + ".yml");
    }

    // ---------------------------------------------------------------- the home screen

    [Fact]
    public void An_extra_names_its_launchers_once_and_gets_a_hidden_variable_with_its_default()
    {
        var app = Entry();
        var quick = app.Home!.Extras[0];
        Assert.Equal("MATOS_HOME_QUICK_CONNECT", quick.Key);
        Assert.Equal(["terminal", "ssh", "rdp", "vnc"], quick.Launchers);
        Assert.True(quick.Default);

        var variable = app.Variables.Single(v => v.Key == quick.Key);
        Assert.True(variable.Hidden);
        Assert.Equal("true", variable.Default);
        Assert.Equal("false", app.Variables.Single(v => v.Key == "MATOS_HOME_EXTRAS_OFF").Default);
    }

    [Theory]
    [InlineData("platform: true", "      - id: Bad\n        label: x\n        launchers: [a]", "lowercase")]
    [InlineData("platform: true", "      - id: a\n        label: x\n        launchers: []", "names no launcher")]
    [InlineData("platform: true", "      - id: a\n        launchers: [a]", "needs a label")]
    [InlineData("platform: true", "      - id: a\n        label: x\n        launchers: [a]\n      - id: a\n        label: y\n        launchers: [b]", "named twice")]
    [InlineData("platform: false", "      - id: a\n        label: x\n        launchers: [a]", "needs 'platform: true'")]
    public void A_wrong_extra_is_an_error_of_the_entry(string platform, string extras, string message)
    {
        var yaml = $"""
            x-matos:
              id: gate
              name: Gate
              {platform}
              ui: {"{"} service: web, port: 8080 {"}"}
              home:
                extras:
            {extras}
            services:
              web:
                image: example/gate
            """;
        var ex = Assert.Throws<FormatException>(() => CatalogParser.Parse(yaml, "gate.yml"));
        Assert.Contains(message, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_extra_is_on_by_its_default_until_the_person_says_false()
    {
        var app = Entry();
        var quick = app.Home!.Extras[0];

        // Installed before the choice was there: the default (and the other one, off by default, is left out).
        Assert.True(HomeExtras.Chosen(quick, new Dictionary<string, string>()));
        Assert.Equal(["more"], HomeExtras.LeftOut(app, new Dictionary<string, string>()).ToArray());

        var off = new Dictionary<string, string> { [quick.Key] = "false", ["MATOS_HOME_EXTRAS_OFF"] = "true" };
        Assert.False(HomeExtras.Chosen(quick, off));
        Assert.Equal(["rdp", "ssh", "terminal", "vnc"], HomeExtras.LeftOut(app, off).Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("more", HomeExtras.LeftOut(app, off));

        Assert.True(HomeExtras.Chosen(quick, new Dictionary<string, string> { [quick.Key] = "True" }));
        Assert.Empty(HomeExtras.LeftOut(null, off));
    }

    [Fact]
    public void The_choices_are_read_from_the_stored_variables_without_a_key()
    {
        Assert.Equal("false", HomeExtras.Read("""{"MATOS_HOME_QUICK_CONNECT":"false","SECRET":"CfDJ8…"}""")["MATOS_HOME_QUICK_CONNECT"]);
        Assert.Empty(HomeExtras.Read("not json"));
        Assert.Empty(HomeExtras.Read(null));
    }

    [Fact]
    public void Matgate_offers_its_quick_connect_apps_and_a_terminal_of_this_machine()
    {
        var app = BuiltIn("matgate");
        var quick = Assert.Single(app.Home!.Extras);
        Assert.Equal("quick-connect", quick.Id);
        Assert.Equal(["terminal", "ssh", "rdp", "vnc"], quick.Launchers);
        Assert.True(quick.Default);
        Assert.Contains("MATGATE_TERMINAL_HOST: host.docker.internal", app.ComposeYaml, StringComparison.Ordinal);
        Assert.Contains("host.docker.internal:host-gateway", app.ComposeYaml, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- a folder of this machine

    [Theory]
    [InlineData("/srv/photos")]
    [InlineData("/mnt/disk2/media/")]
    [InlineData("/home/anna/Bilder")]
    [InlineData("/var/lib/photos")]
    [InlineData("/data")]
    public void A_folder_of_your_own_is_fine(string path) => Assert.Null(VolumeService.FolderProblem(path));

    [Theory]
    [InlineData("", "Say which folder")]
    [InlineData("srv/photos", "starts with /")]
    [InlineData("/srv/../etc", "starts with /")]
    [InlineData("/srv//photos", "starts with /")]
    [InlineData("/srv/a,b", "starts with /")]
    [InlineData("/srv/\"x\"", "starts with /")]
    [InlineData("/", "whole disk")]
    [InlineData("/etc", "belongs to the system")]
    [InlineData("/etc/ssh", "belongs to the system")]
    [InlineData("/var/lib/docker/volumes/x/_data", "belongs to the system")]
    [InlineData("/proc/1", "belongs to the system")]
    [InlineData("/usr", "belongs to the system")]
    [InlineData("/var", "holds /var/lib/containerd")]
    [InlineData("/var/lib", "holds /var/lib/containerd")]
    [InlineData("/snap/x", "belongs to the system")]
    public void A_folder_of_the_system_or_a_strange_path_is_refused(string path, string message)
        => Assert.Contains(message, VolumeService.FolderProblem(path), StringComparison.Ordinal);

    [Fact]
    public void A_folder_is_checked_like_the_other_kinds_and_is_never_read_only_itself()
    {
        Assert.Null(VolumeService.Validate(new VolumeInput { Name = "photos", Kind = VolumeKind.Folder, Path = "/srv/photos" }, isEdit: false));
        Assert.NotNull(VolumeService.Validate(new VolumeInput { Name = "photos", Kind = VolumeKind.Folder, Path = "/etc" }, isEdit: false));
        Assert.NotNull(VolumeService.Validate(new VolumeInput { Name = "photos", Kind = VolumeKind.Folder }, isEdit: false));
        Assert.Contains("read-only", VolumeService.Validate(new VolumeInput { Name = "photos", Kind = VolumeKind.Folder, Path = "/srv/photos", ReadOnly = true }, isEdit: false));
    }

    [Fact]
    public void MatDocks_folder_volume_is_a_folder_of_this_machine()
    {
        var folder = VolumeService.Parse(JsonNode.Parse("""
            {"name":"photos","kind":"folder","folderPath":"/srv/photos","managedBy":"matos","containers":[],"sizeBytes":4096}
            """)!.AsObject(), new List<InstalledApp>());
        Assert.Equal(VolumeKind.Folder, folder.Kind);
        Assert.True(folder.IsFolder);
        Assert.False(folder.IsShare);
        Assert.True(folder.Ours);
        Assert.Equal("/srv/photos", folder.Path);
        Assert.Equal("/srv/photos on this machine", folder.Address);
        Assert.Equal("A folder of this machine", folder.KindLabel);
        Assert.Equal("photos – /srv/photos on this machine", DataFoldersView.Label(folder));
        Assert.Single(VolumeService.Choices([folder], "matos"));
    }

    [Fact]
    public void A_folder_still_to_make_is_no_volume_of_a_form()
    {
        Assert.True(DataFoldersView.IsNew(DataFoldersView.NewFolder));
        Assert.True(DataFoldersView.IsNew(DataFoldersView.NewShare));
        Assert.False(DataFoldersView.IsNew("photos"));

        var app = CatalogParser.Parse("""
            x-matos:
              id: photos
              name: Photos
              ui: { service: web, port: 8080 }
              folders:
                - volume: library
                  name: Photo library
            services:
              web:
                image: example/photos
                volumes:
                  - library:/photos
            volumes:
              library:
            """, "photos.yml");
        var values = new Dictionary<string, string?> { [app.Folders[0].Key] = DataFoldersView.NewFolder };
        var mounts = new List<MountInput> { new() { Service = "web", Volume = DataFoldersView.NewFolder, Path = "/mnt/x" } };
        var errors = VolumeForm.Check(app, values, mounts, []);
        Assert.Contains(errors, e => e.Contains("make the new folder first", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("choose the volume it shows", StringComparison.Ordinal));
        Assert.Equal(string.Empty, values[app.Folders[0].Key]);
    }
}
