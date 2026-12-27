using System.Security.Cryptography;
using System.Text;
using MatOS.Core.Apps;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The icons the apps put on the home screen (contract 2, <c>contributes.launchers</c>): <c>GET /apps/icon/{id}/{launcher}</c>. MatOS asks the app inside Docker, so the
/// browser never needs the app's own address for it, and cuts an SVG to its tile (<see cref="LauncherIcon"/>): the home screen rounds the corners, a margin
/// would be a frame. Only the picture the app names for that launcher, served as a picture only (the policy of the App Builder's icons).
/// </summary>
public static class LauncherIconEndpoints
{
    /// <summary>How long MatOS keeps a picture; a new version of the app has another address (<see cref="Url"/>).</summary>
    private static readonly TimeSpan Kept = TimeSpan.FromHours(6);

    /// <summary>The address of a launcher's icon; it changes with the version of the app and the path it names, so the browser may keep the picture.</summary>
    public static string Url(InstalledApp app, PlatformLauncher launcher, PlatformDefinition definition)
        => $"/apps/icon/{app.Id}/{Uri.EscapeDataString(launcher.Id)}?v={Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{definition.App.Version}|{launcher.Icon}")))[..10]}";

    // [FromServices]: PlatformClient has a method BindAsync (a binding of an app), which a minimal API would take for its own way to read a parameter.
    public static void MapLauncherIcons(this WebApplication app)
    {
        app.MapGet("/apps/icon/{id:long}/{launcher}", async (long id, string launcher, HttpContext http, AppService apps, AppManifests manifests, [FromServices] PlatformClient platform, ManifestCache cache, CancellationToken ct) =>
            await apps.GetAsync(id, ct) is { } installed && await PictureAsync(installed, launcher, manifests, platform, cache, ct) is { } picture
                ? Picture(http, picture)
                : Results.NotFound()).RequireAuthorization();
    }

    /// <summary>The picture an app names for one of its launchers, cut to its tile and kept a while; null when it has none or does not answer.</summary>
    internal static async Task<LauncherPicture?> PictureAsync(InstalledApp installed, string launcher, AppManifests manifests, PlatformClient platform, ManifestCache cache, CancellationToken ct)
    {
        if (!manifests.Describes(installed))
        {
            return null;
        }

        var definition = await manifests.GetAsync(installed, ct: ct) ?? manifests.LastKnown(installed);
        if (definition?.Contributes?.Launchers?.FirstOrDefault(l => l.Id == launcher) is not { } named || !ShellRules.IsPath(named.Icon))
        {
            return null;
        }

        var key = $"{installed.Id}:icon:{definition.App.Version}:{named.Icon}";
        if (!cache.TryGet<LauncherPicture>(key, out var picture) || picture is null)
        {
            picture = await platform.GetPictureAsync(installed, named.Icon, ct);
            if (picture is null)
            {
                return null;
            }

            if (picture.Type == "image/svg+xml")
            {
                picture = picture with { Bytes = Encoding.UTF8.GetBytes(LauncherIcon.Fill(Encoding.UTF8.GetString(picture.Bytes).TrimStart('\uFEFF'))) };
            }

            cache.Set(key, picture, Kept);
        }

        return picture;
    }

    /// <summary>Served as a picture only: no script, no frame, no request of its own, never sniffed.</summary>
    internal static IResult Picture(HttpContext http, LauncherPicture picture)
    {
        http.Response.Headers.ContentSecurityPolicy = BuilderEndpoints.IconPolicy;
        http.Response.Headers.XContentTypeOptions = "nosniff";
        http.Response.Headers.CacheControl = "private, max-age=86400";
        return Results.File(picture.Bytes, picture.Type);
    }
}
