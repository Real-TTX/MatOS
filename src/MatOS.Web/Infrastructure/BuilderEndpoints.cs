using MatOS.Core.Builder;
using MatOS.Core.Data;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The endpoints of the App Builder (docs/ARCHITECTURE.md "The App Builder"):
/// <list type="bullet">
/// <item><c>GET /builder/icon/{slug}</c>: the <c>icon.svg</c> of a built app, checked by <see cref="SvgIcon"/>. It is served as a picture only: a policy that allows
/// nothing but its own inline styles, sandboxed, never sniffed. Every person signed in may see it (an installed app's icon is on their home screen).</item>
/// <item><c>GET /api/builder/{id}/live</c>: what the AI does for an app now (the step, its words, the summary and the files it writes), for the live view of the
/// conversation (js/builder.js). Administrators only.</item>
/// <item><c>GET /api/builder/{id}/models</c>: the model the app is written with (<c>current</c>, null for the model of the binding) and the models MatAi lists
/// (<c>models</c>), for the chip of the composer (js/builder.js). It asks MatAi, so the page asks for it after it has loaded, never while it is drawn.
/// Administrators only.</item>
/// <item><c>GET /builder/source/{id}/{number}</c>: the source of a version as the zip kept in the app's volume. Administrators only.</item>
/// </list>
/// </summary>
public static class BuilderEndpoints
{
    public const string IconPath = "/builder/icon/{slug}";

    /// <summary>The policy of an icon: no script, no frame, no request of its own.</summary>
    public const string IconPolicy = "default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox";

    /// <summary>What the AI does for an app now, for the page and the app on a phone (<see cref="AppApi"/>); null when it does nothing.</summary>
    public static object? LiveOf(LiveWork? work)
    {
        if (work is null)
        {
            return null;
        }

        var view = BuilderStream.View(work.Text);
        return new
        {
            active = true,
            waiting = false,
            phase = work.Phase,
            version = work.Version,
            messageId = work.MessageId,
            attempt = work.Attempt,
            seconds = (int)(DateTime.UtcNow - work.Started).TotalSeconds,
            chars = work.Length,
            reply = view.Reply,
            summary = view.Summary,
            files = view.Files.Select(f => new { path = f.Path, lines = f.Lines, done = f.Done }),
        };
    }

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

        app.MapGet("/api/builder/{id:long}/live", async (long id, BuilderService builder, BuilderLive live, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            if (LiveOf(live.Get(id)) is { } now)
            {
                return Results.Json(now);
            }

            var app = await builder.GetAsync(id, ct);
            return app is null ? Results.NotFound() : Results.Json(new { active = false, waiting = BuilderService.Busy(app) });
        }).RequireAuthorization("AdminOnly");

        app.MapGet("/api/builder/{id:long}/models", async (long id, BuilderService builder, BuilderAi ai, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            var app = await builder.GetAsync(id, ct);
            return app is null ? Results.NotFound() : Results.Json(new { current = app.Model, models = await ai.ModelsAsync(ct) });
        }).RequireAuthorization("AdminOnly");

        app.MapGet("/builder/source/{id:long}/{number:int}", async (long id, int number, BuilderService builder, CancellationToken ct) =>
        {
            var app = await builder.GetAsync(id, ct);
            if (app is null || !app.Versions.Any(v => v.Number == number && v.State == BuildState.Built))
            {
                return Results.NotFound();
            }

            try
            {
                var zip = await builder.ReadZipAsync(app, number, ct);
                return Results.File(zip, "application/zip", $"{app.Slug}-version-{number}.zip");
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                return Results.Problem("The source could not be read from the volume: " + ex.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        }).RequireAuthorization("AdminOnly");
    }
}
