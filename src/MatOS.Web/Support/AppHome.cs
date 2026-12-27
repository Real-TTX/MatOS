using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Updates;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;

namespace MatOS.Web.Support;

/// <summary>An icon of the home screen as the app on a phone gets it (docs/ARCHITECTURE.md "The interface for apps"): an app, or one of the launchers an app brings.</summary>
/// <param name="Key">Its key on the home screen (<c>a:matdrive</c>, <c>a:matdrive/files</c>).</param>
/// <param name="Id">The installed app it belongs to.</param>
/// <param name="Name">What stands under the icon.</param>
/// <param name="App">The name of the app (the same as <paramref name="Name"/> unless it is a launcher).</param>
/// <param name="Icon">The path of the picture, for the key of the device; null: the app draws the initials.</param>
/// <param name="State"><c>online</c>, <c>warn</c>, <c>offline</c>, <c>busy</c> or <c>unknown</c>, as the dot on the tile.</param>
/// <param name="Status">The state in words.</param>
/// <param name="Url">Where it opens; null for an app without a page of its own.</param>
/// <param name="OnHome">False for what the person took off the home screen (or never put there): the app shows it under "More".</param>
/// <param name="Engine">A part of the system an administrator sees apart from the apps.</param>
/// <param name="Badge">The number on the corner, from the app itself.</param>
/// <param name="Update">An update waits (an administrator's).</param>
public sealed record AppHomeItem(string Key, long Id, string Slug, string Name, string App, string? Icon, string State, string Status, string? Url, bool OnHome, bool Engine, long? Badge, bool Update);

/// <summary>The home screen of a person for the app on their phone: the same apps, the same order and the same rules as <c>Pages/Index</c>, without what only the web page draws.</summary>
public sealed class AppHome(
    AppService apps,
    CatalogService catalog,
    SystemConfigService config,
    RuntimeReader docker,
    HomeContributions contributions,
    PersonAccess people,
    UserService users,
    AppUrls urls)
{
    /// <summary>The apps the person may use, as the page Apps has them.</summary>
    public async Task<List<InstalledApp>> VisibleAsync(long? userId, bool isAdmin, CancellationToken ct)
    {
        var all = await apps.ListAsync(ct);
        if (isAdmin)
        {
            return all;
        }

        var person = await people.ForUserAsync(userId, ct);
        return all.Where(a => person is null || person.MayUse(a)).ToList();
    }

    /// <summary>The icons in the person's order, and whether Docker answers (without it every state is unknown).</summary>
    public async Task<(IReadOnlyList<AppHomeItem> Items, bool Docker)> ItemsAsync(long userId, bool isAdmin, HttpRequest request, CancellationToken ct)
    {
        var person = await people.ForUserAsync(userId, ct);
        var visible = (await apps.ListAsync(ct)).Where(a => a.Pinned && (isAdmin || person is null || person.MayUse(a))).ToList();
        var available = (await docker.GetEngineInfoAsync(ct)).Available;
        var runtimes = available ? await apps.GetRuntimesAsync(ct) : [];
        var updates = (await config.GetAsync(ct)).Updates;
        AppStatusView StatusOf(InstalledApp a) => AppStatus.Of(a, runtimes.GetValueOrDefault(a.Slug));

        // As on the page: an app Docker says does not run is not asked, its launchers come from what it said last.
        var notRunning = available ? visible.Where(a => StatusOf(a).Css != "online").Select(a => a.Id).ToHashSet() : null;
        var engines = isAdmin ? visible.Where(a => EngineIds.IsEngine(a.CatalogId)).Select(a => a.Id).ToHashSet() : [];
        var additions = await contributions.BuildAsync(visible.Where(a => !engines.Contains(a.Id)), isAdmin, request, ct, person, notRunning);

        var items = new List<AppHomeItem>();
        var offScreen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var app in visible)
        {
            var status = StatusOf(app);
            var update = isAdmin && AppUpdateRules.Waiting(updates, [app.Id]).Count > 0;
            // MatAi is the one engine a person opens to use it: it is with the apps, as on the page.
            var engine = engines.Contains(app.Id) && app.CatalogId != EngineIds.MatAi;
            if (additions.Launchers.TryGetValue(app.Id, out var launchers))
            {
                var leftOut = HomeExtras.LeftOut(catalog.Get(app.CatalogId), HomeExtras.Read(app.VariablesJson));
                foreach (var l in launchers)
                {
                    var key = $"a:{app.Slug}/{l.LauncherId}";
                    items.Add(new AppHomeItem(key, app.Id, app.Slug, l.Label, app.Name, l.IconUrl is null ? AppIcons.UrlOf(app, catalog) : AppIcons.UrlOf(app, l.LauncherId, l.IconUrl),
                        status.Css, status.Text, l.Tab, true, engine, l.Badge, update));
                    if (leftOut.Contains(l.LauncherId))
                    {
                        offScreen.Add(key);
                    }
                }
            }
            else
            {
                var opens = app.Lifecycle == AppLifecycle.Installed && app.UiService is not null;
                var url = opens ? await urls.OpenUrlAsync(app, request, ct, await apps.StartPathAsync(app, ct)) : null;
                items.Add(new AppHomeItem($"a:{app.Slug}", app.Id, app.Slug, app.Name, app.Name, AppIcons.UrlOf(app, catalog), status.Css, status.Text, url, true, engine, null, update));
            }
        }

        // The engines are not on the home screen until the person puts them there.
        offScreen.UnionWith(items.Where(i => i.Engine).Select(i => i.Key));
        return (Order(items, await users.GetHomeLayoutAsync(userId, ct), offScreen), available);
    }

    /// <summary>
    /// The icons in the order of the person's home screen, read page by page (the apps in a folder where the folder is), then what is not on it. Everything is
    /// there exactly once.
    /// </summary>
    public static IReadOnlyList<AppHomeItem> Order(IReadOnlyList<AppHomeItem> items, HomeLayout layout, IReadOnlyCollection<string> offScreen)
    {
        var byKey = new Dictionary<string, AppHomeItem>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            byKey.TryAdd(item.Key, item);
        }

        var arranged = layout.Arrange(byKey.Keys.ToList(), offScreen);
        var folders = arranged.Folders.ToDictionary(f => f.Key, f => f.Items, StringComparer.Ordinal);
        var on = arranged.Pages.SelectMany(p => p).SelectMany(k => folders.TryGetValue(k, out var inside) ? inside : [k]).Where(byKey.ContainsKey).Distinct(StringComparer.Ordinal).ToList();
        var off = byKey.Keys.Except(on, StringComparer.Ordinal);
        return [.. on.Select(k => byKey[k]), .. off.Select(k => byKey[k] with { OnHome = false })];
    }
}
