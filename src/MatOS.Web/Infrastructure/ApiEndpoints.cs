using MatOS.Core.Jobs;
using MatOS.Core.Users;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;

namespace MatOS.Web.Infrastructure;

/// <summary>The few endpoints the pages' JavaScript uses (live job log, theme).</summary>
public static class ApiEndpoints
{
    public static void MapJobsApi(this WebApplication app)
    {
        // The live log of a job; polled by the progress views. Admins only: logs show what runs on the host.
        app.MapGet("/api/jobs/{id:long}/log", async (long id, int? offset, JobService jobs, CancellationToken ct) =>
        {
            var chunk = await jobs.ReadLogAsync(id, offset ?? 0, ct);
            return chunk is null
                ? Results.NotFound()
                : Results.Json(new
                {
                    status = chunk.Status.ToString(),
                    text = chunk.Text,
                    offset = chunk.Offset,
                    finished = chunk.Finished,
                    error = chunk.Error,
                    facts = chunk.Facts,
                });
        }).RequireAuthorization("AdminOnly");

        if (app.Environment.IsDevelopment())
        {
            // A task that only waits, for the browser checks of Cancel (tests/e2e/run.js): it writes a line every second for seconds=N (at most ten minutes)
            // and stops when it is cancelled. Development only.
            app.MapPost("/api/jobs/simulate", async (HttpContext http, IAntiforgery antiforgery, JobService jobs, int? seconds, string? title, CancellationToken ct) =>
            {
                try
                {
                    await antiforgery.ValidateRequestAsync(http);
                }
                catch (AntiforgeryValidationException)
                {
                    return Results.BadRequest();
                }

                var wait = Math.Clamp(seconds ?? 60, 1, 600);
                var name = string.IsNullOrWhiteSpace(title) ? "A task that waits (simulated)" : title.Trim();
                var id = await jobs.EnqueueAsync(MatOS.Core.Entities.JobKind.Provision, name, null, async job =>
                {
                    job.Log("Simulated (Development): this task only waits.");
                    for (var i = 1; i <= wait; i++)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(1), job.Cancellation);
                        job.Log($"Waited {i} of {wait} s.");
                    }
                }, ct);
                return Results.Json(new { job = id });
            }).RequireAuthorization("AdminOnly");
        }

        // Remembers the theme on the account (the browser applies it itself right away) and refreshes the cookie claim. The toolkit's theme button posts
        // the choice as a form (theme=system|light|dark) with the anti-forgery token of the page.
        app.MapPost("/api/theme", async (HttpContext http, IAntiforgery antiforgery, UserService users, CancellationToken ct) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }

            var theme = http.Request.Form["theme"].ToString();
            var userId = http.User.GetUserId();
            if (userId is null || theme is not ("system" or "light" or "dark"))
            {
                return Results.BadRequest();
            }

            var user = await users.SetThemeAsync(userId.Value, theme, ct);
            if (user is null)
            {
                return Results.NotFound();
            }

            await SessionCookie.RefreshAsync(http, user);
            return Results.NoContent();
        }).RequireAuthorization();

        // How the person arranged the home screen (js/os.js after every move): JSON {pages, hidden, sizes}, the anti-forgery token of the page in the header
        // RequestVerificationToken. DELETE puts the home screen back as it comes.
        app.MapPut("/api/home", async (HttpContext http, IAntiforgery antiforgery, UserService users, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery) || http.User.GetUserId() is not { } userId)
            {
                return Results.BadRequest();
            }

            if (http.Request.ContentLength is > 64 * 1024)
            {
                return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            }

            HomeLayout.Stored? stored;
            try
            {
                stored = await http.Request.ReadFromJsonAsync<HomeLayout.Stored>(ct);
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException)
            {
                return Results.BadRequest();
            }

            var layout = HomeLayout.From(stored);
            if (layout is null)
            {
                return Results.BadRequest();
            }

            return await users.SetHomeLayoutAsync(userId, layout, ct) ? Results.NoContent() : Results.NotFound();
        }).RequireAuthorization();

        app.MapDelete("/api/home", async (HttpContext http, IAntiforgery antiforgery, UserService users, CancellationToken ct) =>
        {
            if (!await ValidAsync(http, antiforgery) || http.User.GetUserId() is not { } userId)
            {
                return Results.BadRequest();
            }

            return await users.SetHomeLayoutAsync(userId, null, ct) ? Results.NoContent() : Results.NotFound();
        }).RequireAuthorization();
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
}
