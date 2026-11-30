using MatOS.Core.Builder;
using MatOS.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The icons of the apps of the App Builder (docs/ARCHITECTURE.md "The App Builder"): <c>GET /builder/icon/{slug}</c>, the <c>icon.svg</c> the AI drew, checked by
/// <see cref="SvgIcon"/> when it was built. It is served as a picture only: a policy that allows nothing but its own inline styles, sandboxed, never sniffed. Every person
/// signed in may see it (an installed app's icon is on their home screen).
/// </summary>
public static class BuilderEndpoints
{
    public const string IconPath = "/builder/icon/{slug}";

    /// <summary>The policy of an icon: no script, no frame, no request of its own.</summary>
    public const string IconPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";

    public static void MapBuilderApi(this WebApplication app)
    {
        app.MapGet(IconPath, async (string slug, HttpContext http, MatOSDbContext db, CancellationToken ct) =>
        {
            var svg = await db.BuiltApps.AsNoTracking().Where(a => a.Slug == slug).Select(a => a.IconSvg).FirstOrDefaultAsync(ct);
            if (svg is null || SvgIcon.Problem(svg) is not null)
            {
                return Results.NotFound();
            }

            http.Response.Headers.ContentSecurityPolicy = IconPolicy;
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, max-age=86400";
            return Results.Text(svg, "image/svg+xml; charset=utf-8");
        }).RequireAuthorization();
    }
}
