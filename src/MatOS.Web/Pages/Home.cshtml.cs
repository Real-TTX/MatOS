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

/// <summary>
/// The home of the classic view (docs/ARCHITECTURE.md "The classic view"): the same apps, folders and widgets as the home screen (<see cref="IndexModel"/>), in the order the
/// person gave them there, as a plain page of the toolkit: nothing to drag, no windows, no wallpaper.
/// </summary>
public class HomeModel : IndexModel
{
    public HomeModel(AppService apps, SystemConfigService config, JobService jobs, RuntimeReader docker, BackupService backups, BackupHub backupHub, CatalogService catalog, AppUrls urls, EngineOverview engines, HomeContributions home, UserService users, MatOS.Core.Integrations.PersonAccess person, MatOS.Core.Setup.SetupService setup, MatOS.Core.Setup.GettingStartedService start)
        : base(apps, config, jobs, docker, backups, backupHub, catalog, urls, engines, home, users, person, setup, start)
    {
    }

    /// <summary>The apps of the person's pages in their order (an engine placed there too), without the parts of MatOS, the widgets and the folders.</summary>
    public IReadOnlyList<HomeItem> AppsInOrder => Pages.SelectMany(p => p).Where(i => i.Kind is HomeKind.AppTile or HomeKind.Launcher or HomeKind.EngineApp).ToList();

    /// <summary>The engines that are not among the apps already.</summary>
    public IReadOnlyList<EngineTile> OtherEngines => Engines.Where(en => !AppsInOrder.Any(i => i.Data is EngineTile shown && shown.Row.Catalog.Id == en.Row.Catalog.Id)).ToList();

    /// <summary>The parts of MatOS: those of the dock, then those of the screen (MatOS itself is this page).</summary>
    public IReadOnlyList<SystemApp> Parts => DockAsItComes.Concat(SystemApps).Where(a => a.Key != Launcher.MatOSKey).DistinctBy(a => a.Key).ToList();
}
