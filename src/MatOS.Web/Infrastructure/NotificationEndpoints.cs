using System.Text.Json;

using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Logging;
using MatOS.Core.Notifications;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The notifications over HTTP (docs/ARCHITECTURE.md "Notifications"):
/// <list type="bullet">
/// <item><c>POST /api/notify</c> and <c>POST /api/notify/resolve</c>: an app hands a notification to MatOS (capability <c>notify</c>), signed in by its token
/// <c>Authorization: Bearer mon_…</c> (never a cookie);</item>
/// <item><c>GET /api/notifications</c>: the unread count and the newest of the person (the bell of the home screen); <c>POST /api/notifications/test</c>: a
/// test the person sends themself (with <c>mail=1</c> a mail through MatSMTP, answered at once);</item>
/// <item>the person's own changes (the notification center, js/os-notify.js): <c>POST /api/notifications/{id}/read</c> and <c>/{id}/unread</c>, <c>POST /api/notifications/read</c>
/// (all, or <c>?source=</c> one group), <c>DELETE /api/notifications/{id}</c>, <c>POST /api/notifications/clear</c> (all or <c>?source=</c>; a soft delete that answers
/// the token <c>undo</c>) and <c>POST /api/notifications/restore</c> <c>{ undo }</c> (within <see cref="NotificationRules.UndoWithin"/>); each answers <see cref="CenterAnswer"/>;</item>
/// <item><c>GET /api/push/key</c>, <c>POST /api/push/subscribe</c>, <c>POST /api/push/unsubscribe</c>: the browsers of the person for Web Push.</item>
/// </list>
/// The person's calls carry the anti-forgery token of the page (header <c>RequestVerificationToken</c>).
/// </summary>
public static class NotificationEndpoints
{
    public const string NotifyPath = NotifyLink.Path;
    public const string ListPath = "/api/notifications";
    public const string PushKeyPath = "/api/push/key";

    /// <summary>The largest body an app may post (a notification is a few hundred bytes).</summary>
    public const int MaxBody = 16 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>What an app posts to <c>/api/notify</c>.</summary>
    public sealed record NotifyBody(string? Title, string? Text, string? Severity, string? Link, string? Key, string? Audience, string? To);

    /// <summary>What an app posts to <c>/api/notify/resolve</c>.</summary>
    public sealed record ResolveBody(string? Key);

    /// <summary>What the Undo of a clear posts to <c>/api/notifications/restore</c>: the token the clear answered.</summary>
    public sealed record RestoreBody(string? Undo);

    /// <summary>The most notifications one look of the notification center gets.</summary>
    public const int MaxPanel = 100;

    /// <summary>What a browser posts to <c>/api/push/subscribe</c> (the JSON of its <c>PushSubscription</c>).</summary>
    public sealed record SubscribeBody(string? Endpoint, SubscribeKeys? Keys);

    public sealed record SubscribeKeys(string? P256dh, string? Auth);

    public static void MapNotificationApi(this WebApplication app)
    {
        app.MapPost(NotifyPath, async (HttpContext http, MatOSDbContext db, NotifyTokens tokens, NotifyRateLimit limit, NotificationHub hub, CancellationToken ct) =>
        {
            var (caller, refusal) = await CallerAsync(http, db, tokens, ct);
            if (caller is null)
            {
                return refusal!;
            }

            if (!limit.Allow(caller.Id, DateTime.UtcNow))
            {
                return Results.Json(new { error = $"At most {NotificationRules.PerAppPerMinute} notifications a minute." }, statusCode: StatusCodes.Status429TooManyRequests);
            }

            var body = await ReadAsync<NotifyBody>(http, ct);
            if (body is null)
            {
                return Results.Json(new { error = "The body must be JSON: title, text, severity, link, key, audience, to." }, statusCode: StatusCodes.Status400BadRequest);
            }

            var severity = NotificationRules.ParseSeverity(body.Severity);
            if (severity is null)
            {
                return Results.Json(new { error = "severity must be info, success, warning or error." }, statusCode: StatusCodes.Status400BadRequest);
            }

            var result = await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, severity.Value, body.Title ?? string.Empty, body.Text, body.Link, body.Key,
                body.Audience ?? NotificationAudience.Admins, body.To), caller.Slug, caller.Name, ct);
            return result.Ok
                ? Results.Json(new { people = result.People, created = result.New, merged = result.Merged }, statusCode: StatusCodes.Status202Accepted)
                : Results.Json(new { error = string.Join(" ", result.Problems) }, statusCode: StatusCodes.Status400BadRequest);
        }).AllowAnonymous().DisableAntiforgery();

        app.MapPost(NotifyPath + "/resolve", async (HttpContext http, MatOSDbContext db, NotifyTokens tokens, NotificationHub hub, CancellationToken ct) =>
        {
            var (caller, refusal) = await CallerAsync(http, db, tokens, ct);
            if (caller is null)
            {
                return refusal!;
            }

            var body = await ReadAsync<ResolveBody>(http, ct);
            if (string.IsNullOrWhiteSpace(body?.Key) || body.Key.Length > NotificationRules.MaxKey)
            {
                return Results.Json(new { error = "key is required." }, statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(new { resolved = await hub.ResolveAsync(caller.Slug, body.Key.Trim(), ct) });
        }).AllowAnonymous().DisableAntiforgery();

        app.MapGet(ListPath, async (HttpContext http, NotificationHub hub, MatOSDbContext db, CatalogService catalog, int? limit, string? show, CancellationToken ct) =>
        {
            if (http.User.GetUserId() is not { } userId)
            {
                return Results.Unauthorized();
            }

            var unread = await hub.UnreadCountAsync(userId, ct);
            var rows = await hub.ListAsync(userId, unreadOnly: show == "unread", limit: Math.Clamp(limit ?? 10, 1, MaxPanel), ct: ct);
            // The icon of each source (the notification center groups by it): MatOS's planet, an app's icon of the catalog, else its initials (the page draws them).
            var icons = await hub.IconsAsync(catalog, rows, ct);
            var items = rows.Select(n => new
            {
                id = n.Id,
                kind = n.Kind,
                severity = NotificationRules.WordOf(n.Severity),
                title = n.Title,
                text = n.Text,
                link = n.Link,
                source = n.SourceName,
                app = n.Source,
                icon = icons.GetValueOrDefault(n.Source),
                count = n.Count,
                at = DateTime.SpecifyKind(n.LastRaisedAt, DateTimeKind.Utc),
                read = n.ReadAt is not null,
                resolved = n.ResolvedAt is not null,
            });
            return Results.Json(new { unread, items });
        }).RequireAuthorization();

        // The notification center of the home screen (js/os-notify.js): read, unread, clear and the undo of a clear. Each answers the unread count, so the bell
        // follows at once. A clear is a soft delete and answers the token that undoes it (the toast's Undo posts it to /restore).
        app.MapPost(ListPath + "/{id:long}/read", (HttpContext http, IAntiforgery antiforgery, NotificationHub hub, ILogger<NotificationHub> log, long id, CancellationToken ct)
            => ActAsync(http, antiforgery, hub, ct, async userId =>
            {
                var changed = await hub.MarkReadAsync(userId, id, ct);
                log.LogDebug("Notification {Id} marked as read ({Changed})", id, changed);
                return (changed, null);
            })).RequireAuthorization();

        app.MapPost(ListPath + "/{id:long}/unread", (HttpContext http, IAntiforgery antiforgery, NotificationHub hub, ILogger<NotificationHub> log, long id, CancellationToken ct)
            => ActAsync(http, antiforgery, hub, ct, async userId =>
            {
                var changed = await hub.MarkUnreadAsync(userId, id, ct) ? 1 : 0;
                log.LogDebug("Notification {Id} marked as unread ({Changed})", id, changed);
                return (changed, null);
            })).RequireAuthorization();

        app.MapPost(ListPath + "/read", (HttpContext http, IAntiforgery antiforgery, NotificationHub hub, ILogger<NotificationHub> log, string? source, CancellationToken ct)
            => ActAsync(http, antiforgery, hub, ct, async userId =>
            {
                var group = NotificationRules.GroupOf(source);
                var changed = await hub.MarkReadAsync(userId, null, ct, group);
                log.LogInformation("{Changed} notifications marked as read ({Source})", changed, group ?? "all");
                return (changed, null);
            })).RequireAuthorization();

        app.MapDelete(ListPath + "/{id:long}", (HttpContext http, IAntiforgery antiforgery, NotificationHub hub, ILogger<NotificationHub> log, long id, CancellationToken ct)
            => ActAsync(http, antiforgery, hub, ct, async userId =>
            {
                var cleared = await hub.ClearAsync(userId, id, ct);
                log.LogDebug("Notification {Id} cleared ({Changed})", id, cleared.Count);
                return (cleared.Count, cleared.Undo);
            })).RequireAuthorization();

        app.MapPost(ListPath + "/clear", (HttpContext http, IAntiforgery antiforgery, NotificationHub hub, ILogger<NotificationHub> log, string? source, CancellationToken ct)
            => ActAsync(http, antiforgery, hub, ct, async userId =>
            {
                var group = NotificationRules.GroupOf(source);
                var cleared = await hub.ClearAsync(userId, null, ct, group);
                log.LogInformation("{Changed} notifications cleared ({Source})", cleared.Count, group ?? "all");
                if (cleared.Count > 0)
                {
                    http.Audit("notifications.clear", group ?? "all", $"{cleared.Count} cleared", AuditOutcome.Succeeded);
                }

                return (cleared.Count, cleared.Undo);
            })).RequireAuthorization();

        app.MapPost(ListPath + "/restore", RestoreAsync).RequireAuthorization();

        app.MapPost(ListPath + "/test", async (HttpContext http, IAntiforgery antiforgery, NotificationHub hub, MatOSDbContext db, MatOSMail mail,
            MatOS.Core.Configuration.SystemConfigService config, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery) || http.User.GetUserId() is not { } userId)
            {
                return Results.BadRequest();
            }

            var person = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, ct);
            if (person is null)
            {
                return Results.NotFound();
            }

            if (http.Request.Query["mail"] == "1")
            {
                // The test of the mail: handed to MatSMTP now, so the page can say what MatSMTP answered.
                var to = NotificationHub.AddressOf(person, NotificationPreferences.Parse(person.NotificationSettings), await config.GetAsync(ct));
                var sent = to is null
                    ? new MailOutcome(false, "There is no e-mail address for you yet: enter one in the rules.")
                    : await mail.SendAsync(to, "[MatOS] A test of your notifications", "This is the test you sent yourself from Account, Notifications. The mail of MatOS arrives.", ct);
                return Results.Json(new { ok = sent.Ok, message = sent.Message });
            }

            var result = await hub.RaiseAsync(new NotificationInput(NotificationKinds.Test, NotificationSeverity.Info, "A test of your notifications",
                "You sent this yourself. It shows here, and by mail and push as your rules say.", "/Notifications", null, NotificationAudience.Person, person.Username), ct);
            return Results.Json(new { ok = result.People > 0, created = result.New });
        }).RequireAuthorization();

        app.MapGet(PushKeyPath, async (HttpContext http, WebPushSender push, MatOSDbContext db, CancellationToken ct) =>
        {
            var userId = http.User.GetUserId();
            return Results.Json(new
            {
                key = await push.PublicKeyAsync(ct),
                offered = PushOffered(http.Request),
                browsers = userId is null ? 0 : await db.PushSubscriptions.CountAsync(p => p.UserId == userId, ct),
            });
        }).RequireAuthorization();

        app.MapPost("/api/push/subscribe", async (HttpContext http, IAntiforgery antiforgery, MatOSDbContext db, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery) || http.User.GetUserId() is not { } userId)
            {
                return Results.BadRequest();
            }

            if (!PushOffered(http.Request))
            {
                return Results.Json(new { error = "Push messages need MatOS on https (its own domain or the free address)." }, statusCode: StatusCodes.Status400BadRequest);
            }

            var body = await ReadAsync<SubscribeBody>(http, ct);
            var p256dh = WebPush.FromBase64Url(body?.Keys?.P256dh);
            var auth = WebPush.FromBase64Url(body?.Keys?.Auth);
            if (body is null || !WebPush.UsableEndpoint(body.Endpoint) || p256dh is not { Length: 65 } || auth is not { Length: >= 16 })
            {
                return Results.Json(new { error = "This browser gave no usable subscription." }, statusCode: StatusCodes.Status400BadRequest);
            }

            // One row per browser: the same endpoint again (another person in the same browser takes it over).
            var existing = await db.PushSubscriptions.FirstOrDefaultAsync(p => p.Endpoint == body.Endpoint, ct);
            var row = existing ?? new PushSubscription { Token = Guid.NewGuid().ToString("N"), Endpoint = body.Endpoint! };
            row.UserId = userId;
            row.P256dh = body.Keys!.P256dh!.Trim();
            row.Auth = body.Keys.Auth!.Trim();
            row.Device = DeviceOf(http.Request.Headers.UserAgent.ToString());
            row.Failures = 0;
            if (existing is null)
            {
                if (await db.PushSubscriptions.CountAsync(p => p.UserId == userId, ct) >= 20)
                {
                    return Results.Json(new { error = "You have 20 browsers with push already; remove one in Account, Notifications." }, statusCode: StatusCodes.Status400BadRequest);
                }

                db.PushSubscriptions.Add(row);
            }

            await db.SaveChangesAsync(ct);
            return Results.Json(new { ok = true, token = row.Token });
        }).RequireAuthorization();

        app.MapPost("/api/push/unsubscribe", async (HttpContext http, IAntiforgery antiforgery, MatOSDbContext db, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery) || http.User.GetUserId() is not { } userId)
            {
                return Results.BadRequest();
            }

            var body = await ReadAsync<SubscribeBody>(http, ct);
            var rows = await db.PushSubscriptions.Where(p => p.UserId == userId && p.Endpoint == body!.Endpoint).ToListAsync(ct);
            db.PushSubscriptions.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
            return Results.Json(new { removed = rows.Count });
        }).RequireAuthorization();
    }

    /// <summary>
    /// <c>POST /api/notifications/restore</c> <c>{ undo }</c>: the undo of a clear. The body is read once, before the change: the change is tried again while
    /// SQLite is busy (<see cref="ActAsync"/>), and the body of a request can be read only once.
    /// </summary>
    public static async Task<IResult> RestoreAsync(HttpContext http, IAntiforgery antiforgery, NotificationHub hub, ILogger<NotificationHub> log, CancellationToken ct)
    {
        var body = await ReadAsync<RestoreBody>(http, ct);
        return await ActAsync(http, antiforgery, hub, ct, async userId =>
        {
            var changed = await hub.RestoreAsync(userId, body?.Undo, ct);
            log.LogInformation("{Changed} cleared notifications brought back", changed);
            return (changed, null);
        });
    }
    /// <summary>
    /// A change of the person's own notifications: the anti-forgery token checked, the change made (again from the start while SQLite is busy with another
    /// write, <see cref="DbBusy"/>), and the answer <see cref="CenterAnswer"/> with the unread count after it.
    /// </summary>
    private static async Task<IResult> ActAsync(HttpContext http, IAntiforgery antiforgery, NotificationHub hub, CancellationToken ct, Func<long, Task<(int Changed, string? Undo)>> change)
    {
        if (!await ValidAsync(http, antiforgery) || http.User.GetUserId() is not { } userId)
        {
            return Results.BadRequest();
        }

        var db = http.RequestServices.GetRequiredService<MatOSDbContext>();
        var log = http.RequestServices.GetRequiredService<ILogger<NotificationHub>>();
        var (changed, undo) = await DbBusy.RetryAsync(db, () => change(userId), log, ct);
        return Results.Json(new CenterAnswer(changed, await hub.UnreadCountAsync(userId, ct), undo), Json);
    }

    /// <summary>Push is offered only to a MatOS on https (its own domain or the free address): a browser subscribes nowhere else, and MatOS needs no service for it.</summary>
    public static bool PushOffered(HttpRequest request) => request.IsHttps;

    /// <summary>The app whose token signs the call in, or the answer that refuses it (401, the same for every reason).</summary>
    private static async Task<(InstalledApp? App, IResult? Refusal)> CallerAsync(HttpContext http, MatOSDbContext db, NotifyTokens tokens, CancellationToken ct)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var unauthorized = Results.Json(new { error = "A valid notify token is required (Authorization: Bearer MATOS_NOTIFY_TOKEN)." }, statusCode: StatusCodes.Status401Unauthorized);
        if (NotifyTokens.AppIdOf(token) is not { } appId)
        {
            return (null, unauthorized);
        }

        var app = await db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == appId, ct);
        if (app is null || !NotifyTokens.Matches(await tokens.KeyAsync(ct), app, token!))
        {
            return (null, unauthorized);
        }

        return (app, null);
    }

    private static async Task<T?> ReadAsync<T>(HttpContext http, CancellationToken ct) where T : class
    {
        if (http.Request.ContentLength is > MaxBody)
        {
            return null;
        }

        try
        {
            return await JsonSerializer.DeserializeAsync<T>(http.Request.Body, Json, ct);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }

    private static async Task<bool> ValidAsync(HttpContext http, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    /// <summary>A short name of the browser from its user agent (<c>Edge on Windows</c>), for the list of browsers.</summary>
    public static string DeviceOf(string? userAgent)
    {
        var ua = userAgent ?? string.Empty;
        var browser = ua.Contains("Edg/", StringComparison.Ordinal) ? "Edge" : ua.Contains("Firefox/", StringComparison.Ordinal) ? "Firefox"
            : ua.Contains("Chrome/", StringComparison.Ordinal) ? "Chrome" : ua.Contains("Safari/", StringComparison.Ordinal) ? "Safari" : "A browser";
        var system = ua.Contains("Android", StringComparison.Ordinal) ? "Android" : ua.Contains("iPhone", StringComparison.Ordinal) || ua.Contains("iPad", StringComparison.Ordinal) ? "iOS"
            : ua.Contains("Windows", StringComparison.Ordinal) ? "Windows" : ua.Contains("Mac OS", StringComparison.Ordinal) ? "macOS" : ua.Contains("Linux", StringComparison.Ordinal) ? "Linux" : null;
        return system is null ? browser : $"{browser} on {system}";
    }
}
