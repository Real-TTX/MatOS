using System.Security.Cryptography;
using System.Text;
using MatOS.Core;
using MatOS.Core.Builder;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Notifications;
using MatOS.Core.Sources;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>
/// The picture of an app for a device (docs/ARCHITECTURE.md "The interface for apps"): the same one the home screen shows, wherever it lies (the catalog, the App
/// Builder, an app source, the app itself for a launcher). The web pages have an address of each kind behind their cookie; a device has this one behind its key.
/// </summary>
public sealed class AppIcons(CatalogService catalog, AppManifests manifests, PlatformClient platform, ManifestCache cache, MatOSDbContext db, AppPaths paths, IWebHostEnvironment environment)
{
    private static readonly FileExtensionContentTypeProvider Types = new();

    /// <summary>The address of the icon of an app; null when it has none that MatOS serves itself (the device draws the initials).</summary>
    public string? UrlOf(InstalledApp app) => VersionOf(catalog.IconOf(app.CatalogId)) is { } version ? $"{AppApi.Root}/apps/{app.Id}/icon?v={version}" : null;

    /// <summary>The address of the icon of an app of the store.</summary>
    public string? UrlOf(CatalogApp app) => VersionOf(app.Icon) is { } version ? $"{AppApi.Root}/store/icon?id={Uri.EscapeDataString(app.Id)}&v={version}" : null;

    private string? VersionOf(string? icon) => NotificationRules.IconUrl(icon) is { } url && ShellRules.IsPath(url) ? Version(AppVersion.Current + url + StampOf(url)) : null;

    /// <summary>The address of the icon of a launcher; it changes with <paramref name="webUrl"/>, the address the pages have (it names the version of the app).</summary>
    public static string UrlOf(InstalledApp app, string launcher, string webUrl)
        => $"{AppApi.Root}/apps/{app.Id}/icon?launcher={Uri.EscapeDataString(launcher)}&v={Version(webUrl)}";

    public async Task<LauncherPicture?> GetAsync(InstalledApp app, string? launcher, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(launcher))
        {
            return await LauncherIconEndpoints.PictureAsync(app, launcher, manifests, platform, cache, ct);
        }

        return await PictureAsync(NotificationRules.IconUrl(catalog.IconOf(app.CatalogId)), ct);
    }

    /// <summary>A picture MatOS serves to its pages, by the address it has there: an icon or a screenshot of the store.</summary>
    public async Task<LauncherPicture?> PictureAsync(string? url, CancellationToken ct)
    {
        if (!ShellRules.IsPath(url))
        {
            return null;
        }

        const string built = "/builder/icon/";
        if (url!.StartsWith(built, StringComparison.Ordinal))
        {
            var slug = url[built.Length..].Split('?')[0];
            var svg = await db.BuiltApps.AsNoTracking().Where(a => a.Slug == slug).Select(a => a.IconSvg).FirstOrDefaultAsync(ct);
            return svg is null || SvgIcon.Problem(svg) is not null ? null : new LauncherPicture("image/svg+xml", Encoding.UTF8.GetBytes(svg));
        }

        if (url.StartsWith(SourceFolder.UrlPrefix, StringComparison.Ordinal))
        {
            return SourcePicture(url) is var (path, sourceType)
                ? new LauncherPicture(sourceType, await File.ReadAllBytesAsync(path, ct))
                : null;
        }

        var file = environment.WebRootFileProvider.GetFileInfo(url.Split('?')[0]);
        if (!file.Exists || file.IsDirectory || !Types.TryGetContentType(file.Name, out var type) || !type.StartsWith("image/", StringComparison.Ordinal))
        {
            return null;
        }

        await using var stream = file.CreateReadStream();
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes, ct);
        return new LauncherPicture(type, bytes.ToArray());
    }

    private (string File, string Type)? SourcePicture(string url)
    {
        var rest = url[SourceFolder.UrlPrefix.Length..].Split('?')[0].Split('/', 2);
        return rest.Length == 2 && long.TryParse(rest[0], out var id) ? SourceEndpoints.PictureOf(paths, id, Uri.UnescapeDataString(rest[1])) : null;
    }

    /// <summary>A source keeps the address of a picture when it changes; the device asks again only for a new one.</summary>
    private string StampOf(string url)
        => url.StartsWith(SourceFolder.UrlPrefix, StringComparison.Ordinal) && SourcePicture(url) is var (path, _) && new FileInfo(path) is { Exists: true } file
            ? FormattableString.Invariant($"|{file.LastWriteTimeUtc.Ticks}|{file.Length}")
            : string.Empty;

    private static string Version(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..10];
}
