using MatOS.Services.Admin;

namespace MatOS.Services.Cloud;

/// <summary>
/// Where the portal of the Mattiverse Cloud answers (docs/SERVICES.md "The portal"): below <c>/account</c>, and <c>/link</c> (the short address MatOS
/// shows with its code), only on the host of the API (as the admin area; never on the zone or a name below it, which belong to the installations), with
/// the headers of a page on the internet. Everywhere else 404.
/// </summary>
public sealed class PortalArea(AdminArea admin)
{
    public const string Path = "/account";

    public const string LinkPath = "/link";

    /// <summary>The rate limit of the forms that take a password or send a mail (sign-in, sign-up, the second step, a new password), per address.</summary>
    public const string SignInPolicy = "account-sign-in";

    /// <summary>The rate limit of every other request of the portal, per address.</summary>
    public const string PagePolicy = "account";

    public static bool IsPortalPath(PathString path) =>
        path.StartsWithSegments(Path, StringComparison.OrdinalIgnoreCase) || path.StartsWithSegments(LinkPath, StringComparison.OrdinalIgnoreCase);

    public async Task GateAsync(HttpContext context, RequestDelegate next)
    {
        if (!IsPortalPath(context.Request.Path))
        {
            await next(context);
            return;
        }

        if (!admin.IsAdminHost(context.Request.Host.Host))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        // The address MatOS shows: /link?code=BCDF-GHJK opens the page of the portal that approves it.
        if (context.Request.Path.StartsWithSegments(LinkPath, StringComparison.OrdinalIgnoreCase))
        {
            var code = context.Request.Query["code"].ToString();
            context.Response.Redirect(Path + "/link" + (CloudKeys.NormalizeUserCode(code) is { } c ? "?code=" + CloudKeys.FormatUserCode(c) : ""));
            return;
        }

        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = AdminArea.ContentSecurityPolicy;
        headers.XContentTypeOptions = "nosniff";
        headers.XFrameOptions = "DENY";
        headers.CacheControl = "no-store";
        // No referrer: the links of the mails carry their token in the address.
        headers["Referrer-Policy"] = "no-referrer";
        headers["X-Robots-Tag"] = "noindex, nofollow";
        headers["Cross-Origin-Opener-Policy"] = "same-origin";
        await next(context);
    }
}
