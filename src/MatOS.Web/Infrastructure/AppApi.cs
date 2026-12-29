using System.Text.Json;
using System.Text.Json.Serialization;
using MatOS.Core;
using MatOS.Core.Apps;
using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Logging;
using MatOS.Core.Mcp;
using MatOS.Core.Notifications;
using MatOS.Web.Support;
using MatPlatform;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The interface for apps (docs/ARCHITECTURE.md "The interface for apps"): what the app on a phone reads and does, at <see cref="Root"/>. Signed in only by the key
/// of a device (<see cref="MatDeviceSignIn"/>), never by the cookie, so no page of the web can call it. It is a third door to the services the pages use,
/// with their rules: an administrator manages, a user sees the apps they may use and their own notifications. Every refusal is JSON with a sentence
/// (<c>{"message": "…"}</c>).
/// </summary>
public static partial class AppApi
{
    public const string Root = "/api/apps/v1";

    /// <summary>What this interface can do, for an app that is newer or older than MatOS. Raised when something is added.</summary>
    public const int Level = 2;

    /// <summary>The lines of a log in one answer.</summary>
    private const int LogChunk = 20_000;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    /// <summary>The sign-in of devices with MatOS's own table, and what the endpoints need.</summary>
    public static IServiceCollection AddMatOSAppApi(this IServiceCollection services, AuthenticationBuilder authentication)
    {
        authentication.AddMatDeviceSignIn<UserDeviceStore>(options =>
        {
            options.AppName = "MatOS";
            options.Language = _ => "en"; // the pages of MatOS are in English
            options.Clients["matos-ios"] = "MatOS (iOS)";
        });
        services.AddScoped<DeviceRevocation>();
        services.AddScoped<AppHome>();
        services.AddScoped<AppIcons>();
        return services;
    }

    public static void MapMatOSAppApi(this WebApplication app)
    {
        app.MapMatDeviceSignIn();

        // Who answers here, before anybody signs in: the app tells a MatOS from another address the person typed.
        app.MapGet(Root, () => Answer(new { app = "matos", version = AppVersion.Current, level = Level })).AllowAnonymous();

        var person = app.MapGroup(Root).DisableAntiforgery()
            .RequireAuthorization(policy => policy.AddAuthenticationSchemes(MatDeviceSignIn.Scheme).RequireAuthenticatedUser());
        var admin = app.MapGroup(Root).DisableAntiforgery()
            .RequireAuthorization(policy => policy.AddAuthenticationSchemes(MatDeviceSignIn.Scheme).RequireRole(nameof(UserRole.Admin)));

        person.MapGet("/me", (HttpContext http) => Answer(new
        {
            id = http.User.GetUserId(),
            name = http.User.GetDisplayName(),
            username = http.User.GetUsername(),
            admin = http.User.IsAdmin(),
            version = AppVersion.Current,
            level = Level,
        }));

        person.MapGet("/home", async (HttpContext http, AppHome home, NotificationHub hub, JobService jobs, CancellationToken ct) =>
        {
            var userId = http.User.GetUserId()!.Value;
            var (items, docker) = await home.ItemsAsync(userId, http.User.IsAdmin(), http.Request, ct);
            return Answer(new
            {
                name = http.User.GetDisplayName(),
                admin = http.User.IsAdmin(),
                docker,
                unread = await hub.UnreadCountAsync(userId, ct),
                items,
                parts = http.User.IsAdmin() ? Parts(await jobs.CountActiveAsync(ct)) : [],
            });
        });

        MapApps(person, admin);
        MapJobs(admin);
        MapNotifications(person);
        MapBackups(admin);
        FileEndpoints.MapFiles(admin.MapGroup("/files"));
        MapBuilder(admin);
        MapTasks(admin);
        MapStore(admin);
        MapPeople(admin);

        admin.MapGet("/system", SystemAsync);

        // Anything else below the interface: a sentence, not the page of the status code.
        app.Map(Root + "/{**rest}", () => Problem(StatusCodes.Status404NotFound, "MatOS does not know this. It may be older than the app.")).AllowAnonymous().DisableAntiforgery();
    }

    /// <summary>
    /// The parts of MatOS this interface has, as the icons of the home screen have them (<see cref="Launcher"/>): the app shows the ones it knows and draws their icons
    /// itself. The settings of MatOS are only a page of the browser.
    /// </summary>
    public static IReadOnlyList<AppPart> Parts(int activeJobs)
        => Launcher.Dock(isAdmin: true).Concat(Launcher.OnScreen(isAdmin: true, activeJobs))
            .Where(a => a.Key is not (Launcher.MatOSKey or "s:apps"))
            // by its name, not by its address
            .Select(a => new AppPart(a.Key == "s:jobs" ? "activity" : a.Key[2..], a.Name, a.Count, a.Key == "s:settings" ? "/Settings" : null))
            .ToList();

    /// <param name="Id">What it is, for the app: <c>store</c>, <c>backups</c>, <c>files</c> …</param>
    /// <param name="Name">Its name, for a part the app has no word for.</param>
    /// <param name="Count">The number on its corner.</param>
    /// <param name="Page">The page of MatOS it is, when there is nothing of it here.</param>
    public sealed record AppPart(string Id, string Name, int? Count, string? Page);

    public static IResult Problem(int status, string message) => Results.Json(new { message }, Json, statusCode: status);

    private static IResult Answer(object value) => Results.Json(value, Json);

    private static IResult NoApp() => Problem(StatusCodes.Status404NotFound, "This app is not there any more.");

    /// <summary>A time of the database, said to be UTC (SQLite does not keep that).</summary>
    private static DateTime Utc(DateTime time) => DateTime.SpecifyKind(time, DateTimeKind.Utc);

    private static DateTime? Utc(DateTime? time) => time is { } t ? Utc(t) : null;

    // ------------------------------------------------------------------ apps

    private static void MapApps(RouteGroupBuilder person, RouteGroupBuilder admin)
    {
        person.MapGet("/apps/{id:long}", AppAsync);

        person.MapGet("/apps/{id:long}/icon", async (long id, string? launcher, HttpContext http, AppHome home, AppIcons icons, CancellationToken ct) =>
            await FindAsync(http, home, id, ct) is { } app && await icons.GetAsync(app, launcher, ct) is { } picture
                ? LauncherIconEndpoints.Picture(http, picture)
                : Problem(StatusCodes.Status404NotFound, "There is no picture."));

        admin.MapPost("/apps/{id:long}/{command:regex(^(start|stop|restart|update|backup)$)}", async (long id, string command, AppService apps, JobService jobs, CancellationToken ct) =>
        {
            if (await apps.GetAsync(id, ct) is not { } app)
            {
                return NoApp();
            }

            if (Refusal(app, command, await jobs.GetActiveAsync(id, ct)) is { } reason)
            {
                return Problem(StatusCodes.Status409Conflict, reason);
            }

            var jobId = command switch
            {
                "update" => await jobs.EnqueueAsync(JobKind.Update, $"Update {app.Name}", app, AppJobs.Update(app.Id, backupFirst: true), ct),
                "backup" => await jobs.EnqueueAsync(JobKind.Backup, $"Back up {app.Name}", app, AppJobs.Backup(app.Id, BackupKind.Manual, stopContainers: false, note: null), ct),
                _ => await jobs.EnqueueAsync(McpRules.LifecycleKind(command)!.Value, $"{char.ToUpperInvariant(command[0])}{command[1..]} {app.Name}", app, AppJobs.Lifecycle(app.Id, command), ct),
            };
            return Answer(new { job = jobId });
        });
    }

    /// <summary>
    /// Why a command is not run now, or null; pure. An engine is not stopped from the phone: without MatDock or the proxy the phone may not reach MatOS again to
    /// start it.
    /// </summary>
    public static string? Refusal(InstalledApp app, string command, Job? active)
        => app.Lifecycle != AppLifecycle.Installed ? $"{app.Name} is not ready for this ({app.Lifecycle.ToString().ToLowerInvariant()})."
            : command == "stop" && app.IsCore ? $"{app.Name} is a part of MatOS. Stop it in the browser."
            : active is not null ? $"MatOS is still busy with {app.Name}: {active.Title}."
            : null;

    private static async Task<InstalledApp?> FindAsync(HttpContext http, AppHome home, long id, CancellationToken ct)
        => (await home.VisibleAsync(http.User.GetUserId(), http.User.IsAdmin(), ct)).FirstOrDefault(a => a.Id == id);

    private static async Task<IResult> AppAsync(long id, HttpContext http, AppHome home, AppIcons icons, AppService apps, CatalogService catalog, SystemConfigService config, RuntimeReader docker, JobService jobs, AppUrls urls, CancellationToken ct)
    {
        if (await FindAsync(http, home, id, ct) is not { } app)
        {
            return NoApp();
        }

        var isAdmin = http.User.IsAdmin();
        var status = AppStatus.Of(app, await apps.GetRuntimeAsync(app.Slug, ct));
        var entry = catalog.Get(app.CatalogId);
        var active = isAdmin ? await jobs.GetActiveAsync(app.Id, ct) : null;
        var updates = (await config.GetAsync(ct)).Updates;
        var update = isAdmin ? updates.Apps.GetValueOrDefault(Core.Updates.AppUpdatePolicy.Key(app.Id)) : null;
        var opens = app.Lifecycle == AppLifecycle.Installed && app.UiService is not null;
        return Answer(new
        {
            id = app.Id,
            slug = app.Slug,
            name = app.Name,
            tagline = entry?.Tagline,
            icon = icons.UrlOf(app),
            state = status.Css,
            status = status.Text,
            message = isAdmin ? app.StatusMessage : null,
            url = opens ? await urls.OpenUrlAsync(app, http.Request, ct, await apps.StartPathAsync(app, ct)) : null,
            engine = app.IsCore,
            node = isAdmin ? app.NodeAddress : null,
            installedAt = Utc(app.CreateDate),
            updatedAt = Utc(app.LastUpdatedAt),
            backedUpAt = isAdmin ? Utc(app.LastBackupAt) : null,
            updates = isAdmin && Core.Updates.AppUpdateRules.Waiting(updates, [app.Id]).Count > 0 ? update?.Items.Select(i => i.Text).ToList() : null,
            job = active is null ? null : JobView(active),
            commands = isAdmin ? new[] { "start", "stop", "restart", "update", "backup" }.Where(c => Refusal(app, c, active) is null).ToList() : [],
            containers = isAdmin
                ? (await docker.ListAppContainersAsync(app.Slug, app.NodeId, ct)).Select(c => new { name = c.Name, service = c.Service, image = c.Image, running = c.IsRunning, status = c.Status }).ToList()
                : null,
        });
    }

    // ------------------------------------------------------------------ jobs

    private static void MapJobs(RouteGroupBuilder admin)
    {
        admin.MapGet("/jobs", async (MatOSDbContext db, int? limit, CancellationToken ct) =>
        {
            // Without the log, which can be long.
            var jobs = await db.Jobs.AsNoTracking().OrderByDescending(j => j.Id).Take(McpRules.Limit(limit, 30, 100))
                .Select(j => new Job { Id = j.Id, Title = j.Title, Kind = j.Kind, Status = j.Status, AppId = j.AppId, AppSlug = j.AppSlug, CreateDate = j.CreateDate, StartedAt = j.StartedAt, FinishedAt = j.FinishedAt, Error = j.Error })
                .ToListAsync(ct);
            return Answer(new { jobs = jobs.Select(JobView) });
        });

        admin.MapGet("/jobs/{id:long}", async (long id, int? offset, JobService jobs, CancellationToken ct) =>
        {
            if (await jobs.GetAsync(id, ct) is not { } job)
            {
                return Problem(StatusCodes.Status404NotFound, "This task is not there any more.");
            }

            var from = Math.Max(0, offset ?? 0);
            var chunk = await jobs.ReadLogAsync(id, from, ct);
            var text = chunk?.Text ?? string.Empty;
            var more = text.Length > LogChunk;
            text = more ? text[..LogChunk] : text;
            return Answer(new { job = JobView(job), log = text, next = from + text.Length, finished = (chunk?.Finished ?? true) && !more });
        });
    }

    private static object JobView(Job job) => new
    {
        id = job.Id,
        title = job.Title,
        kind = job.Kind,
        status = JobService.WasCancelled(job) ? "cancelled" : job.Status.ToString().ToLowerInvariant(),
        app = job.AppId,
        slug = job.AppSlug,
        queuedAt = Utc(job.CreateDate),
        startedAt = Utc(job.StartedAt),
        finishedAt = Utc(job.FinishedAt),
        error = job.Error,
    };

    // ------------------------------------------------------------------ notifications

    private static void MapNotifications(RouteGroupBuilder person)
    {
        person.MapGet("/notifications", async (HttpContext http, NotificationHub hub, int? limit, CancellationToken ct) =>
        {
            var userId = http.User.GetUserId()!.Value;
            var rows = await hub.ListAsync(userId, limit: McpRules.Limit(limit, 50, NotificationEndpoints.MaxPanel), ct: ct);
            return Answer(new
            {
                unread = await hub.UnreadCountAsync(userId, ct),
                items = rows.Select(n => new
                {
                    id = n.Id,
                    severity = NotificationRules.WordOf(n.Severity),
                    title = n.Title,
                    text = n.Text,
                    link = n.Link,
                    slug = n.Source,
                    source = n.SourceName,
                    count = n.Count,
                    at = Utc(n.LastRaisedAt),
                    read = n.ReadAt is not null,
                    resolved = n.ResolvedAt is not null,
                }),
            });
        });

        person.MapPost("/notifications/read", async (HttpContext http, NotificationHub hub, long? id, CancellationToken ct)
            => await ChangedAsync(http, hub, await hub.MarkReadAsync(http.User.GetUserId()!.Value, id, ct), null, ct));

        person.MapPost("/notifications/clear", async (HttpContext http, NotificationHub hub, AuditLog audit, long? id, CancellationToken ct) =>
        {
            var cleared = await hub.ClearAsync(http.User.GetUserId()!.Value, id, ct);
            if (id is null && cleared.Count > 0)
            {
                audit.Record("notifications.clear", "all", $"{cleared.Count} cleared");
            }

            return await ChangedAsync(http, hub, cleared.Count, cleared.Undo, ct);
        });

        person.MapPost("/notifications/restore", async (HttpContext http, NotificationHub hub, string? undo, CancellationToken ct)
            => await ChangedAsync(http, hub, await hub.RestoreAsync(http.User.GetUserId()!.Value, undo, ct), null, ct));
    }

    private static async Task<IResult> ChangedAsync(HttpContext http, NotificationHub hub, int changed, string? undo, CancellationToken ct)
        => Answer(new { changed, undo, unread = await hub.UnreadCountAsync(http.User.GetUserId()!.Value, ct) });

    // ------------------------------------------------------------------ the computer

    private static async Task<IResult> SystemAsync(SystemConfigService config, RuntimeReader docker, JobService jobs, BackupHub hub, BackupService backups, CancellationToken ct)
    {
        var updates = (await config.GetAsync(ct)).Updates;
        var engine = await docker.GetEngineInfoAsync(ct);
        var host = engine.Available ? await docker.GetHostAsync(ct) : null;
        DateTime? backup;
        try
        {
            backup = await hub.LastSucceededAtAsync(ct);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            backup = await backups.LastSucceededAtAsync(ct);
        }

        return Answer(new
        {
            version = AppVersion.Current,
            // The reading of MatDock counts only the ones that run.
            docker = new { available = engine.Available, version = engine.Version, running = engine.ContainersRunning, total = engine.Load is null ? engine.ContainersTotal : (int?)null },
            host,
            jobs = await jobs.CountActiveAsync(ct),
            backupAt = Utc(backup),
            updates = new
            {
                matos = updates.Check is { Available: true } && updates.Pending is null,
                apps = updates.AppsWaiting,
                computer = updates.Host.Pending,
                security = updates.Host.Security,
                restart = updates.Host.RebootRequired,
                checkedAt = Utc(updates.AppsCheckedAt),
            },
        });
    }
}
