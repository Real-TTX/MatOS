using System.Text.Json.Nodes;
using MatOS.Core.Entities;
using MatOS.Core.Volumes;

namespace MatOS.Tests;

/// <summary>
/// The two views of Files (docs/ARCHITECTURE.md "The file manager"): "Apps" groups the volumes by their compose project (the label, never the name) and cuts the
/// project off a volume's name only when it is there; "Volumes" lists every volume by its whole name.
/// </summary>
public class FileGroupTests
{
    private static readonly InstalledApp Drive = new() { Id = 1, Slug = "matdrive", Name = "MatDrive", ProjectName = "mattiverse-matdrive" };

    private static readonly InstalledApp Proxy = new() { Id = 2, Slug = "matcad", Name = "Matcad", ProjectName = "mattiverse-matcad" };

    private static FileRoot Root(string json, params InstalledApp[] apps) => FileManagerService.Root(VolumeService.Parse(JsonNode.Parse(json)!.AsObject(), apps));

    [Theory]
    [InlineData("myapp_data", "myapp", "data")]
    [InlineData("mattiverse-matcad_caddy-data", "mattiverse-matcad", "caddy-data")]
    [InlineData("myapp_data_old", "myapp", "data_old")]
    [InlineData("other_data", "myapp", "other_data")]
    [InlineData("myapp-data", "myapp", "myapp-data")]
    [InlineData("myapp_", "myapp", "myapp_")]
    [InlineData("myapp", "myapp", "myapp")]
    [InlineData("MyApp_data", "myapp", "MyApp_data")]
    [InlineData("nas", null, "nas")]
    [InlineData("nas", "", "nas")]
    public void The_name_of_the_project_is_cut_off_only_when_it_is_there(string volume, string? stack, string expected)
        => Assert.Equal(expected, FileGroups.ShortName(volume, stack));

    [Fact]
    public void Apps_groups_by_the_compose_project_and_names_a_group_after_its_app()
    {
        var roots = new[]
        {
            Root("""{"name":"mattiverse-matdrive_matdrive-data","kind":"local","stack":"mattiverse-matdrive","containers":[]}""", Drive, Proxy),
            Root("""{"name":"mattiverse-matcad_caddy-logs","kind":"local","stack":"mattiverse-matcad","containers":[]}""", Drive, Proxy),
            Root("""{"name":"mattiverse-matcad_caddy-data","kind":"local","stack":"mattiverse-matcad","containers":[]}""", Drive, Proxy),
            Root("""{"name":"mattiverse-matdrive_db","kind":"local","stack":"mattiverse-matdrive","containers":[]}""", Drive, Proxy),
            Root("""{"name":"nas","kind":"smb","managedBy":"matos","containers":[]}""", Drive, Proxy),
            Root("""{"name":"e2e-local","kind":"local","managedBy":"matos","containers":[]}""", Drive, Proxy),
            Root("""{"name":"matos-old_uploads","kind":"local","stack":"matos-old","containers":["matos-wiki-web-1"]}""", Drive, Proxy),
            Root("""{"name":"stray","kind":"local","containers":["mattiverse-matdrive-web"]}""", Drive, Proxy),
        };

        var groups = FileGroups.ByApp(roots);

        Assert.Equal(["matos", "stack:mattiverse-matcad", "stack:mattiverse-matdrive", "stack:matos-old", "other"], groups.Select(g => g.Key));
        Assert.Equal(["MatOS", "Matcad", "MatDrive", "matos-old", "Other volumes"], groups.Select(g => g.Name));
        Assert.Equal([FileGroupKind.MatOS, FileGroupKind.App, FileGroupKind.App, FileGroupKind.Stack, FileGroupKind.Other], groups.Select(g => g.Kind));

        Assert.Equal(["e2e-local", "nas"], groups[0].Places.Select(p => p.ShortName));
        Assert.Equal(["caddy-data", "caddy-logs"], groups[1].Places.Select(p => p.ShortName));
        Assert.Same(Proxy, groups[1].App);
        Assert.Equal(["db", "matdrive-data"], groups[2].Places.Select(p => p.ShortName));
        Assert.Equal("mattiverse-matdrive_db", groups[2].Places[0].Name);
        Assert.Equal(["uploads"], groups[3].Places.Select(p => p.ShortName));
        Assert.Null(groups[3].App);
        Assert.Equal(["stray"], groups[4].Places.Select(p => p.ShortName));
    }

    [Fact]
    public void A_project_is_read_from_its_label_not_guessed_from_the_name()
    {
        // A volume named like a project but labelled with none stays whole, and one of a project whose name it does not start with keeps its name.
        var lookalike = Root("""{"name":"mattiverse-matdrive_backup","kind":"local","managedBy":"matos","containers":[]}""", Drive);
        var external = Root("""{"name":"photos","kind":"local","stack":"mattiverse-matdrive","containers":[]}""", Drive);

        var groups = FileGroups.ByApp([lookalike, external]);

        Assert.Equal(["matos", "stack:mattiverse-matdrive"], groups.Select(g => g.Key));
        Assert.Equal("mattiverse-matdrive_backup", groups[0].Places.Single().ShortName);
        Assert.Equal("photos", groups[1].Places.Single().ShortName);
        Assert.Equal("MatDrive", groups[1].Name);
    }

    [Fact]
    public void Volumes_lists_every_volume_by_its_whole_name_MatOS_s_own_first()
    {
        var roots = new[]
        {
            Root("""{"name":"mattiverse-matdrive_db","kind":"local","stack":"mattiverse-matdrive","containers":[]}""", Drive),
            Root("""{"name":"Nas","kind":"smb","managedBy":"matos","containers":[]}""", Drive),
            Root("""{"name":"archive","kind":"local","managedBy":"matos","containers":[]}""", Drive),
            Root("""{"name":"another","kind":"local","stack":"shop","containers":[]}""", Drive),
        };

        Assert.Equal(["archive", "Nas", "another", "mattiverse-matdrive_db"], FileGroups.ByVolume(roots).Select(r => r.Name));
    }

    [Fact]
    public void No_volumes_no_groups() => Assert.Empty(FileGroups.ByApp([]));
}
