using MatOS.Core;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Updates;
using Microsoft.AspNetCore.Antiforgery;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The update screen (docs/ARCHITECTURE.md "The update screen"): <c>GET /api/updates/screen</c> tells every signed-in page whether MatOS or this computer
/// updates right now (js/update-screen.js locks the screen while it does) and how the last update ended. Its version is the version of the MatOS that answers,
/// so a page waiting for a restart knows the new one. In Development, <c>POST /api/updates/screen/simulate</c> runs an update that installs nothing, for the
/// browser checks.
/// </summary>
public static class UpdateEndpoints
{
    public const string ScreenPath = "/api/updates/screen";

    public static void MapUpdateApi(this WebApplication app)
    {
        app.MapGet(ScreenPath, async (HttpContext http, UpdateScreenService screen, CancellationToken ct) =>
        {
            var view = await screen.GetAsync(ct);
            // The page of what happened (the log, Settings) is an administrator's: a person sees the words only.
            var admin = http.User.IsAdmin();
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new
            {
                version = AppVersion.Current,
                active = view.Active,
                kind = view.Kind,
                title = view.Title,
                step = view.Step,
                percent = view.Percent,
                steps = view.Steps.Select(s => new { id = s.Id, label = s.Label, state = s.State }),
                note = view.Note,
                ended = view.Ended is { } e
                    ? new { kind = e.Kind, success = e.Success, title = e.Title, message = e.Message, link = admin ? e.Link : null }
                    : null,
            });
        }).RequireAuthorization();

        // Restart this computer… from the menu of MatOS (js/os.js; Settings, Updates posts its own form): the rules of Core/Updates/HostRestart.cs, form field
        // seen=<ids> once the person saw the tasks that wait or run (asked again when one started since). The answer: started (the update screen takes over), ask
        // (with the tasks and their ids), refused, failed.
        app.MapPost("/api/host/restart", async (HttpContext http, IAntiforgery antiforgery, HostRestartService restart, CancellationToken ct) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }

            var seen = http.Request.HasFormContentType && http.Request.Form.TryGetValue("seen", out var value) ? HostRestartRules.ParseSeen(value.ToString()) : null;
            // node=<id> restarts that node instead (it never locks the update screen); without it, this computer.
            long? node = http.Request.HasFormContentType && http.Request.Form.TryGetValue("node", out var named)
                         && long.TryParse(named.ToString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var id) && id > 0
                ? id : null;
            var answer = await restart.RestartAsync(seen, ct, node);
            return Results.Json(new
            {
                outcome = answer.Outcome switch
                {
                    HostRestartOutcome.Started => "started",
                    HostRestartOutcome.AskFirst => "ask",
                    HostRestartOutcome.Refused => "refused",
                    _ => "failed",
                },
                message = answer.Message,
                jobs = answer.Jobs.Select(j => j.Words),
                seen = HostRestartRules.SeenValue(answer.Jobs),
            });
        }).RequireAuthorization("AdminOnly");

        if (app.Environment.IsDevelopment())
        {
            // A simulated update for the browser checks (tests/e2e/run.js, MATOS_E2E_ONLY=updates): a job with the title and the log lines of the real one,
            // which installs nothing. kind=matos|host, fail=1 ends it failed, delay the milliseconds between two lines.
            app.MapPost(ScreenPath + "/simulate", async (HttpContext http, IAntiforgery antiforgery, JobService jobs, UpdateScreenCache screen, string? kind, int? fail, int? delay,
                CancellationToken ct) =>
            {
                try
                {
                    await antiforgery.ValidateRequestAsync(http);
                }
                catch (AntiforgeryValidationException)
                {
                    return Results.BadRequest();
                }

                var pause = TimeSpan.FromMilliseconds(Math.Clamp(delay ?? 700, 50, 5000));
                var failed = fail == 1;
                var id = kind switch
                {
                    UpdateScreenKind.Host => await jobs.EnqueueAsync(JobKind.Update, HostUpdateService.InstallJobTitle, null, SimulateHost(pause, failed), ct),
                    "apps" => await jobs.EnqueueAsync(JobKind.Update, AppUpdateService.UpdateJobTitle, null, SimulateApps(pause, failed), ct),
                    "all" => await jobs.EnqueueAsync(JobKind.Update, UpdateAll.JobTitle, null, SimulateAll(pause, failed), ct),
                    _ => await jobs.EnqueueAsync(JobKind.Update, AutoUpdate.SelfJobTitle, null, SimulateSelf(pause, failed), ct),
                };
                screen.Invalidate();
                return Results.Json(new { job = id });
            }).RequireAuthorization("AdminOnly");
        }
    }

    private static Func<JobContext, Task> SimulateSelf(TimeSpan pause, bool fail) => async ctx =>
    {
        var ct = ctx.Cancellation;
        ctx.Log("Simulated (Development): nothing is downloaded or installed.");
        ctx.Log($"{SelfUpdateService.DownloadLine} ghcr.io/real-ttx/matos:latest ...");
        string[] layers = ["3f4ca61aafcd", "8a1e25ce7c4f", "c2b9f0e4b1aa", "77d0a3e9f2c1", "1e9b04cd55a0"];
        foreach (var layer in layers)
        {
            ctx.Log($"{layer}: Pulling fs layer");
        }

        foreach (var layer in layers)
        {
            await Task.Delay(pause, ct);
            ctx.Log($"{layer}: Download complete");
            ctx.Log($"{layer}: Pull complete");
        }

        if (fail)
        {
            throw new InvalidOperationException("Simulated: ghcr.io/real-ttx/matos:latest could not be downloaded.");
        }

        ctx.Log($"{SelfUpdateService.KeptLine} ghcr.io/real-ttx/matos:previous.");
        ctx.Log($"{SelfUpdateService.NewVersionLine} {AppVersion.Current}.");
        await Task.Delay(pause, ct);
        ctx.Log($"{SelfUpdateService.DatabaseCopiedLine} /data/self-update/simulated.db.");
        await Task.Delay(pause, ct);
        ctx.Log($"{SelfUpdateService.DataArchivedLine} /data/self-update/simulated.tar.gz.");
        await Task.Delay(pause, ct);
        ctx.Log($"Simulated: MatOS does not restart. {SelfUpdateService.UpToDateLine}.");
    };

    /// <summary>An update of three apps with the lines of the real one (the count, <c>--- name</c> per app): Settings, Updates follows it; nothing is touched or kept.</summary>
    private static Func<JobContext, Task> SimulateApps(TimeSpan pause, bool fail) => async ctx =>
    {
        var ct = ctx.Cancellation;
        string[] apps = ["Simulated engine", "Simulated app", "Another simulated app"];
        ctx.Log("Simulated (Development): no app is updated.");
        ctx.Log($"{AppUpdateService.CountLine} {apps.Length}.");
        foreach (var app in apps)
        {
            ctx.Log(AppUpdateService.AppMark + app);
            ctx.Log("Backing up before the update ...");
            await Task.Delay(pause, ct);
            ctx.Log("MatDock downloads the images and starts the new definition.");
            await Task.Delay(pause, ct);
            ctx.Log($"{app} is up to date.");
        }

        if (fail)
        {
            throw new InvalidOperationException("Not updated: Another simulated app.");
        }
    };

    /// <summary>
    /// *Update all* with its parts (the apps, a node, this computer, MatOS) as the real one logs them, but neither the screen lock's lines (no download of MatOS,
    /// no upgrade on the host) nor any change: Settings, Updates follows it from part to part.
    /// </summary>
    private static Func<JobContext, Task> SimulateAll(TimeSpan pause, bool fail) => async ctx =>
    {
        await SimulateApps(pause, fail: false)(ctx);
        ctx.Log(AutoUpdate.NodeSection("Simulated node"));
        ctx.Log("Simulated (Development): nothing is installed on the node.");
        await Task.Delay(Part(pause), ctx.Cancellation);
        ctx.Log("Simulated node: up to date (simulated).");
        ctx.Log(AutoUpdate.HostSection);
        ctx.Log("Simulated (Development): nothing is installed on this computer.");
        await Task.Delay(Part(pause), ctx.Cancellation);
        ctx.Log("This computer: up to date (simulated).");
        ctx.Log(AutoUpdate.SelfSection);
        ctx.Log("Simulated (Development): MatOS does not restart.");
        await Task.Delay(Part(pause), ctx.Cancellation);
        if (fail)
        {
            throw new InvalidOperationException("Simulated: Not updated: MatOS.");
        }

        ctx.Log(AutoUpdate.Summary(3, [], false, "This computer was updated."));
    };

    /// <summary>A part of the simulated Update all lasts longer than one look of the page (it reads itself every three seconds).</summary>
    private static TimeSpan Part(TimeSpan pause) => TimeSpan.FromTicks(Math.Max(pause.Ticks * 3, TimeSpan.FromSeconds(4).Ticks));

    private static Func<JobContext, Task> SimulateHost(TimeSpan pause, bool fail) => async ctx =>
    {
        var ct = ctx.Cancellation;
        string[] packages = ["docker-ce", "docker-ce-cli", "libssl3", "openssl"];
        ctx.Log("Simulated (Development): nothing is installed on this computer.");
        foreach (var line in new[] { "Hit:1 http://deb.debian.org/debian trixie InRelease", "Get:2 http://security.debian.org/debian-security trixie-security InRelease [43.4 kB]",
                     "Reading package lists...", "Building dependency tree...", "Reading state information...", "Calculating upgrade...",
                     "The following packages will be upgraded:", "  " + string.Join(' ', packages),
                     $"{packages.Length} upgraded, 0 newly installed, 0 to remove and 0 not upgraded.", "Need to get 52.1 MB of archives." })
        {
            ctx.Log(line);
        }

        await Task.Delay(pause, ct);
        for (var i = 0; i < packages.Length; i++)
        {
            ctx.Log($"Get:{i + 1} https://download.docker.com/linux/debian trixie/stable amd64 {packages[i]} amd64 [13.0 MB]");
            await Task.Delay(pause, ct);
        }

        ctx.Log("Fetched 52.1 MB in 3s (17.4 MB/s)");
        foreach (var package in packages)
        {
            ctx.Log($"Preparing to unpack .../{package}.deb ...");
            ctx.Log($"Unpacking {package}:amd64 (2.0) over (1.0) ...");
            await Task.Delay(pause, ct);
        }

        if (fail)
        {
            throw new InvalidOperationException("Simulated: installing the updates failed (apt-get ended with 100).");
        }

        foreach (var package in packages)
        {
            ctx.Log($"Setting up {package}:amd64 (2.0) ...");
            await Task.Delay(pause, ct);
        }

        ctx.Log("Processing triggers for man-db (2.13.0-1) ...");
        await Task.Delay(pause, ct);
        ctx.Log("This computer: up to date (simulated).");
    };
}
