using MatOS.Core.Integrations;
using Microsoft.AspNetCore.Antiforgery;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The sign-in with the Mattiverse account (docs/SERVICES.md "Linking a MatOS"): the card of Settings, Address and of the first start starts it, shows the
/// code and asks until the person confirmed it in the browser (<c>js/cloud-link.js</c>). Administrators only; the POST carries the page's antiforgery token.
/// </summary>
public static class CloudEndpoints
{
    public const string LinkPath = "/api/cloud/link";

    public static void MapCloudApi(this WebApplication app)
    {
        // POST -> {state: pending, userCode, verificationUri, verificationUriComplete, expiresAt} (or linked, error with message).
        app.MapPost(LinkPath, async (HttpContext http, IAntiforgery antiforgery, CloudLinkService cloud, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }

            return Results.Json(await cloud.StartAsync(ct));
        }).RequireAuthorization("AdminOnly");

        // GET -> the state as above; asks the cloud at most every few seconds; linked once the person confirmed.
        app.MapGet(LinkPath, async (HttpContext http, CloudLinkService cloud, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(await cloud.PollAsync(ct));
        }).RequireAuthorization("AdminOnly");

        // DELETE: stop waiting (the person closed the card).
        app.MapDelete(LinkPath, async (HttpContext http, IAntiforgery antiforgery, CloudLinkService cloud) =>
        {
            try
            {
                await antiforgery.ValidateRequestAsync(http);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest();
            }

            cloud.Cancel();
            return Results.NoContent();
        }).RequireAuthorization("AdminOnly");
    }
}
