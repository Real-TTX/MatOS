using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Integrations;
using MatOS.Web.Pages.Store;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>What the store says about an app before its install, the same for the page (<c>/Store/Install</c>) and the app on a phone (<c>/api/apps/v1/store</c>).</summary>
public sealed class StoreApps(MatOSDbContext db, SystemConfigService config)
{
    /// <summary>What the app gets from MatOS, in plain words.</summary>
    public async Task<List<StoreConnection>> ConnectionsAsync(CatalogApp app, CancellationToken ct)
    {
        var baseDomain = (await config.GetAsync(ct)).BaseDomain;
        var result = new List<StoreConnection>();
        if (app.Core || app.Role != AppRoles.App)
        {
            result.Add(new("layers", "A part of MatOS", "It does its work for all your apps. MatOS sets it up and keeps it connected."));
        }

        if (app.Uses(Capabilities.IdentityOidc))
        {
            result.Add(new("key", "One sign-in", app.SignInNote is { Length: > 0 } note ? note : "You sign in with your MatOS account. No new password to remember."));
        }
        else if (app.Role == AppRoles.App && app.Ui is not null)
        {
            result.Add(new("user", "Its own sign-in", "It keeps its own accounts, apart from your MatOS account."));
        }

        if (app.Uses(Capabilities.MailSmtp))
        {
            result.Add(new("mail", "Mail", "It sends its mail through MatOS. Nothing to set up."));
        }

        if (app.Ui is not null)
        {
            result.Add(new("home", "On your home screen", "Its icon goes on your home screen, and it opens in a window there."));
            if (!string.IsNullOrWhiteSpace(baseDomain) && app.Role != AppRoles.Proxy)
            {
                var slug = await FreeSlugAsync(app.Id, ct);
                result.Add(new("globe", "Its own address", $"People reach it at {ProxyPublisher.HostFor(slug, baseDomain)}."));
            }
        }

        if (!app.Core)
        {
            result.Add(new("archive", "Backups", "MatOS can back it up and bring it back, like your other apps."));
        }

        return result;
    }

    /// <summary>The name the install will give the app (as AppService does: its id, or the id with -2, -3 ... when that is taken).</summary>
    private async Task<string> FreeSlugAsync(string id, CancellationToken ct)
    {
        var taken = (await db.InstalledApps.Select(a => a.Slug).ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var slug = id;
        for (var n = 2; taken.Contains(slug); n++)
        {
            slug = $"{id}-{n}";
        }

        return slug;
    }
}
