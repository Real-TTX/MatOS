using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Entities;

namespace MatOS.Tests;

/// <summary>
/// The volumes an uninstall with its data removes by name besides compose (AppService.OwnVolumeNames): a volume MatDock restored when the app moved to another
/// computer has no label of compose, so <c>compose down -v</c> leaves it. Only the app's own volumes, never one the person chose for a data folder.
/// </summary>
public class OwnVolumeTests
{
    private static CatalogApp Entry() => CatalogParser.Parse("""
        x-matos:
          id: photos
          name: Photos
          ui: { service: web, port: 8080 }
        services:
          web:
            image: example/photos
            volumes:
              - data:/data
              - library:/photos
        volumes:
          data:
          library:
        """, "photos.yml");

    [Fact]
    public void Every_own_volume_is_named_as_compose_names_it()
    {
        var app = new InstalledApp { Slug = "photos", ProjectName = "matos-photos" };
        Assert.Equal(["matos-photos_data", "matos-photos_library"], AppService.OwnVolumeNames(app, Entry(), new Dictionary<string, string>()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_volume_the_person_chose_is_never_the_apps_own()
    {
        var app = new InstalledApp { Slug = "photos", ProjectName = "matos-photos" };
        Assert.Equal(["matos-photos_data"], AppService.OwnVolumeNames(app, Entry(), new Dictionary<string, string> { ["library"] = "nas-photos" }));
    }
}
