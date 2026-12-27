using MatOS.Core.Configuration;
using MatOS.Core.Sources;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The pictures of the app sources (docs/ARCHITECTURE.md "App sources"): <c>GET /store/source/{id}/{path}</c>, an icon or a screenshot of the source's
/// repository as its last fetch left it (<see cref="SourceFolder.UrlPrefix"/>). Only pictures, never outside the folder of the source, served as a picture only
/// (the policy of the App Builder's icons: no script, no frame, no request of its own, sandboxed, never sniffed). Every person signed in may see them (an
/// installed app's icon is on their home screen).
/// </summary>
public static class SourceEndpoints
{
    private static readonly Dictionary<string, string> Types = new(StringComparer.OrdinalIgnoreCase)
    {
        [".svg"] = "image/svg+xml",
        [".png"] = "image/png",
        [".webp"] = "image/webp",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
    };

    public static void MapSourceApi(this WebApplication app)
    {
        app.MapGet(SourceFolder.UrlPrefix + "{id:long}/{**path}", (long id, string path, HttpContext http, AppPaths paths) =>
        {
            if (PictureOf(paths, id, path) is not var (file, type))
            {
                return Results.NotFound();
            }

            http.Response.Headers.ContentSecurityPolicy = BuilderEndpoints.IconPolicy;
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, max-age=3600";
            return Results.File(file, type);
        }).RequireAuthorization();
    }

    /// <summary>The file of a picture of a source and its type; null when it is no picture, not there, or outside the folder of the source.</summary>
    internal static (string File, string Type)? PictureOf(AppPaths paths, long id, string path)
    {
        if (!SourceFolder.IsRelativeFile(path) || path.Split('/').Any(s => s is "." or "..") || !Types.TryGetValue(Path.GetExtension(path), out var type))
        {
            return null;
        }

        var root = Path.GetFullPath(paths.SourceRepo(id));
        var file = Path.GetFullPath(Path.Combine(root, path));
        return file.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal) && File.Exists(file) ? (file, type) : null;
    }
}
