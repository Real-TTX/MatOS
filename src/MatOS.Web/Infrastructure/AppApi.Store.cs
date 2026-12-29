using MatOS.Core;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Integrations;
using MatOS.Core.Nodes;
using MatOS.Core.Notifications;
using MatOS.Core.Volumes;
using MatOS.Web.Pages.Store;
using MatOS.Web.Support;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The store for the app on a phone: what there is, the page of an app and its install with the questions of the catalog. Where the data goes (a volume of one's own, a
/// share) and the networks stay in the browser: an install from here takes what the store offers by itself.
/// </summary>
public static partial class AppApi
{
    /// <param name="Name">Another name for it; empty: the name of the store.</param>
    /// <param name="Values">The answers to the questions, by key.</param>
    /// <param name="Node">The computer it runs on; none: this one.</param>
    public sealed record InstallBody(string? Name, Dictionary<string, string?>? Values, long? Node);

    private static void MapStore(RouteGroupBuilder admin)
    {
        admin.MapGet("/store", async (CatalogService catalog, MatOSDbContext db, AppIcons icons, CancellationToken ct) =>
        {
            var copies = await CopiesAsync(db, ct);
            var all = catalog.GetAll().Where(a => !a.Core && !a.MadeHere).ToList();
            return Answer(new
            {
                // the shelves of the store in their order; the app cuts them as its screen is wide
                shelves = Pages.Store.IndexModel.Shelve(all).Select(s => new { category = s.Category, apps = s.Apps.Select(a => StoreAppOf(a, icons, copies)) }),
            });
        });

        admin.MapGet("/store/app", async (string? id, CatalogService catalog, MatOSDbContext db, AppIcons icons, StoreApps store, PortPlanner ports, AppAddresses addresses, NodeService nodes, CancellationToken ct) =>
        {
            if (StoreEntry(catalog, id) is not { } app)
            {
                return NoStoreApp();
            }

            var copies = await CopiesAsync(db, ct);
            var computers = app.Core ? [] : await nodes.ChoicesAsync(ct);
            var onlyHere = AppService.LocalOnly(app);
            var warnings = (await ports.FindConflictsAsync(app, AppVariables.Defaults(app), ownProject: "\0", ct))
                .Select(c => $"Port {c.Port} of this computer is taken by {c.Container}. {app.Name} may not start until that one is stopped.").ToList();
            if (await addresses.HttpsMissingAsync(app, ct))
            {
                warnings.Insert(0, $"{app.Name} works only over HTTPS, and MatOS has no domain yet. Give MatOS a domain first (Settings, Address).");
            }

            if (app.SourceName is { } source)
            {
                warnings.Add($"{app.Name} comes from the app source {source}, not from MatOS. Install it only when you trust its maker.");
            }

            return Answer(new
            {
                app = StoreAppOf(app, icons, copies),
                description = app.Description,
                about = StoreWords.State(app.State),
                homepage = app.Homepage,
                screenshots = app.Screenshots.Select((s, i) => (Shot: s, Number: i)).Where(s => ShellRules.IsPath(StoreImages.Url(s.Shot)))
                    .Select(s => new { path = $"{Root}/store/picture?id={Uri.EscapeDataString(app.Id)}&number={s.Number}&v={AppVersion.Current}", caption = s.Shot.Caption }),
                gets = (await store.ConnectionsAsync(app, ct)).Select(c => new { title = c.Title, text = c.Text }),
                questions = app.Variables.Where(v => !v.Hidden).OrderBy(v => InstallModel.MustAsk(v) ? 0 : v.Advanced ? 2 : 1)
                    .Select(v => new { key = v.Key, label = v.Label, type = v.Type.ToLowerInvariant(), help = v.Help, @default = v.IsSecret ? null : v.Default, generated = v.Generate, needed = InstallModel.MustAsk(v) }),
                computers = onlyHere is null && computers.Any(n => !n.IsLocal)
                    ? computers.Select(n => new { node = n.IsLocal ? (long?)null : n.Id, name = n.DisplayName, online = n.IsLocal || n.IsOnline, current = n.IsLocal }).ToList()
                    : [],
                warnings,
                canInstall = AppStates.CanInstall(app.State) && (!app.Core || !copies.ContainsKey(app.Id)),
                // where its data goes and its networks are chosen there
                page = app.Folders.Count > 0 ? "/Store/Install?id=" + Uri.EscapeDataString(app.Id) : null,
            });
        });

        admin.MapGet("/store/icon", async (string? id, HttpContext http, CatalogService catalog, AppIcons icons, CancellationToken ct) =>
            StoreEntry(catalog, id) is { } app && await icons.PictureAsync(NotificationRules.IconUrl(app.Icon), ct) is { } picture
                ? LauncherIconEndpoints.Picture(http, picture)
                : Problem(StatusCodes.Status404NotFound, "There is no picture."));

        admin.MapGet("/store/picture", async (string? id, int? number, HttpContext http, CatalogService catalog, AppIcons icons, CancellationToken ct) =>
            StoreEntry(catalog, id)?.Screenshots.ElementAtOrDefault(number ?? 0) is { } shot && await icons.PictureAsync(StoreImages.Url(shot), ct) is { } picture
                ? LauncherIconEndpoints.Picture(http, picture)
                : Problem(StatusCodes.Status404NotFound, "There is no picture."));

        admin.MapPost("/store/install", async (string? id, InstallBody? body, CatalogService catalog, AppService apps, JobService jobs, CancellationToken ct) =>
        {
            if (StoreEntry(catalog, id) is not { } app)
            {
                return NoStoreApp();
            }

            var result = await apps.PrepareInstallAsync(new InstallRequest(app.Id, null, body?.Name, InstallValues(app, body?.Values), body?.Node is > 0 ? body.Node : null), ct);
            return result.App is { } installed
                ? Answer(new { job = await jobs.EnqueueAsync(JobKind.Install, $"Install {installed.Name}", installed, AppJobs.Install(installed.Id), ct), app = installed.Id })
                : Problem(StatusCodes.Status409Conflict, string.Join(" ", result.Errors));
        });
    }

    /// <summary>
    /// The answers an install from here takes, pure: only to the questions the catalog asks (nothing about volumes, networks or hidden values), and the choices for the
    /// home screen as the catalog has them.
    /// </summary>
    public static Dictionary<string, string?> InstallValues(CatalogApp app, IReadOnlyDictionary<string, string?>? given)
    {
        var values = app.Variables.Where(v => !v.Hidden && given?.ContainsKey(v.Key) == true).ToDictionary(v => v.Key, v => given![v.Key], StringComparer.Ordinal);
        foreach (var extra in app.Home?.Extras ?? [])
        {
            values[extra.Key] = extra.Default ? "true" : "false";
        }

        return values;
    }

    /// <summary>An app of the store; the ones made here are installed in the App Builder.</summary>
    private static CatalogApp? StoreEntry(CatalogService catalog, string? id) => catalog.Get(id) is { MadeHere: false } app ? app : null;

    private static IResult NoStoreApp() => Problem(StatusCodes.Status404NotFound, "This app is not in the store any more.");

    private static async Task<Dictionary<string, List<(long Id, AppLifecycle Lifecycle)>>> CopiesAsync(MatOSDbContext db, CancellationToken ct)
        => (await db.InstalledApps.AsNoTracking().OrderBy(a => a.Id).Select(a => new { a.Id, a.CatalogId, a.Lifecycle }).ToListAsync(ct))
            .GroupBy(a => a.CatalogId).ToDictionary(g => g.Key, g => g.Select(a => (a.Id, a.Lifecycle)).ToList(), StringComparer.Ordinal);

    private static object StoreAppOf(CatalogApp app, AppIcons icons, Dictionary<string, List<(long Id, AppLifecycle Lifecycle)>> copies) => new
    {
        id = app.Id,
        name = app.Name,
        tagline = app.Tagline,
        category = app.Category,
        icon = icons.UrlOf(app),
        state = app.State,
        soon = !AppStates.CanInstall(app.State),
        installed = copies.GetValueOrDefault(app.Id)?.Select(c => new { app = c.Id, state = c.Lifecycle.ToString().ToLowerInvariant() }).ToList(),
    };
}
