using System.Globalization;
using System.Security.Claims;
using MatOS.Services.Data;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace MatOS.Services.Cloud;

/// <summary>
/// The sign-in of the portal: a cookie of its own (another name and path than the admin area's), holding the token of an <see cref="AccountSession"/>
/// that is checked on every request. The account's id is a claim of its own, never the name identifier: the audit columns of the database name
/// administrators only.
/// </summary>
public static class PortalAuth
{
    public const string Scheme = "MatOS.Services.Account";

    public const string Policy = "Account";

    public const string AccountIdClaim = "msv:account";
    public const string TokenClaim = "msv:account-token";
    public const string ThemeClaim = "msv:theme";

    public static void AddPortalAuth(this IServiceCollection services)
    {
        services.AddAuthentication().AddCookie(Scheme, o =>
        {
            o.Cookie.Name = "matos-services.account";
            o.Cookie.Path = PortalArea.Path;
            o.Cookie.HttpOnly = true;
            // Lax, not Strict: a person who opens the link MatOS shows (another site) arrives signed in. Every form carries the antiforgery token.
            o.Cookie.SameSite = SameSiteMode.Lax;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.LoginPath = PortalArea.Path + "/signin";
            o.LogoutPath = PortalArea.Path + "/signout";
            o.AccessDeniedPath = PortalArea.Path + "/signin";
            o.ReturnUrlParameter = "returnUrl";
            o.ExpireTimeSpan = CloudAccounts.SessionLifetime;
            o.SlidingExpiration = true;
            o.Events.OnValidatePrincipal = ValidateAsync;
            o.Events.OnRedirectToLogin = context =>
            {
                if (context.Request.Path.StartsWithSegments(PortalArea.Path + "/api", StringComparison.OrdinalIgnoreCase))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                }

                context.Response.Redirect(context.RedirectUri);
                return Task.CompletedTask;
            };
        });

        services.AddAuthorizationBuilder().AddPolicy(Policy, p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser().RequireClaim(AccountIdClaim));
    }

    public static ClaimsPrincipal Principal(Account account, string token) => new(new ClaimsIdentity(
    [
        new Claim(AccountIdClaim, account.Id.ToString(CultureInfo.InvariantCulture)),
        // The antiforgery token is bound to "sub" (without one, to every claim: a new theme or address would void the tokens of the open pages).
        new Claim("sub", "account:" + account.Id.ToString(CultureInfo.InvariantCulture)),
        new Claim(ClaimTypes.Name, account.Email),
        new Claim(TokenClaim, token),
        new Claim(ThemeClaim, account.Theme),
    ], Scheme));

    public static Task SignInAsync(HttpContext http, Account account, string token, bool remember) =>
        http.SignInAsync(Scheme, Principal(account, token), new AuthenticationProperties { IsPersistent = remember });

    public static long? AccountId(this ClaimsPrincipal principal) =>
        long.TryParse(principal.FindFirstValue(AccountIdClaim), CultureInfo.InvariantCulture, out var id) ? id : null;

    public static string? AccountToken(this ClaimsPrincipal principal) => principal.FindFirstValue(TokenClaim);

    public static string AccountTheme(this ClaimsPrincipal principal) => principal.FindFirstValue(ThemeClaim) ?? "system";

    /// <summary>The theme button of the portal posts <c>theme=system|light|dark</c> with the token of the page.</summary>
    public static void MapPortalApi(this WebApplication app) =>
        app.MapPost(PortalArea.Path + "/api/theme", async (HttpContext http, IAntiforgery antiforgery, CloudAccounts accounts, CancellationToken ct) =>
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
            if (http.User.AccountId() is not { } id || theme is not ("system" or "light" or "dark") || await accounts.FindAsync(id, ct) is not { } account)
            {
                return Results.BadRequest();
            }

            await accounts.SetThemeAsync(account, theme, ct);
            var current = await http.AuthenticateAsync(Scheme);
            await http.SignInAsync(Scheme, Principal(account, http.User.AccountToken() ?? ""),
                new AuthenticationProperties { IsPersistent = current.Properties?.IsPersistent ?? false });
            return Results.NoContent();
        }).RequireAuthorization(Policy).RequireRateLimiting(PortalArea.PagePolicy).DisableAntiforgery();

    private static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var accounts = context.HttpContext.RequestServices.GetRequiredService<CloudAccounts>();
        var session = await accounts.ValidateAsync(context.Principal?.AccountToken(), context.HttpContext.RequestAborted);
        if (session?.Account is not { } account)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(Scheme);
            return;
        }

        if (context.Principal!.Identity?.Name != account.Email || context.Principal.AccountTheme() != account.Theme)
        {
            context.ReplacePrincipal(Principal(account, context.Principal.AccountToken()!));
            context.ShouldRenew = true;
        }
    }
}
