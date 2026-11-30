# Sign-in with MatIdentity (identity.oidc)

The app signs people in through **MatIdentity**, the single sign-on of the family: the person has one account for all apps of this server.
MatOS registers the app at MatIdentity and gives it four variables:

| Variable | What |
|---|---|
| `MATIDENTITY_AUTHORITY` | the issuer, the public address of MatIdentity (may end with `/`; compare without it) |
| `MATIDENTITY_INTERNAL_URL` | the same server on Docker's network: the app's own server calls go there (same paths) |
| `MATIDENTITY_CLIENT_ID`, `MATIDENTITY_CLIENT_SECRET` | the app's client |

OpenID Connect, authorization code with PKCE, scopes `openid profile email`. The paths are fixed: the callback **`/signin-oidc`**, after the
sign-out **`/signout-callback-oidc`**. The app offers **`GET /signin`**, which starts the sign-in and comes back to `/` (MatOS opens the app
there, so the person lands in it signed in), and a sign-out (a POST) that ends the app's session and MatIdentity's.

- **Every page needs a signed-in person**, except `/healthz`, `/signin` and the static files.
- **Without `MATIDENTITY_AUTHORITY`** (MatIdentity not connected) the app shows one page that says the sign-in is not set up yet and
  refuses everything else. It never runs open.
- The person is known by the claim `sub` (keep a `Person` row per `sub` with the name and the e-mail of the claims, made at the first
  sign-in). Never match an existing record by e-mail alone. Show the name in the menu or the top bar with the sign-out next to it.
- A claim `role` (several possible) names the person's roles in this app; `admin` may do what only an administrator should, if the app
  has such things. Without roles everyone signed in may do everything.
- The app sits behind the proxy: honour `X-Forwarded-Proto`, so the callback address is https and the cookie is `Secure`.

In .NET (`Microsoft.AspNetCore.Authentication.OpenIdConnect` version `10.0.11`):

```csharp
var authority = builder.Configuration["MATIDENTITY_AUTHORITY"]?.TrimEnd('/');
var internalUrl = builder.Configuration["MATIDENTITY_INTERNAL_URL"]?.TrimEnd('/');
if (!string.IsNullOrEmpty(authority))
{
    builder.Services.AddAuthentication(o => { o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme; o.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme; })
        .AddCookie(o => { o.Cookie.Name = "app.session"; o.Cookie.SameSite = SameSiteMode.Lax; o.ExpireTimeSpan = TimeSpan.FromDays(14); o.SlidingExpiration = true; })
        .AddOpenIdConnect(o =>
        {
            o.Authority = authority;
            o.ClientId = builder.Configuration["MATIDENTITY_CLIENT_ID"];
            o.ClientSecret = builder.Configuration["MATIDENTITY_CLIENT_SECRET"];
            o.ResponseType = "code";
            o.UsePkce = true;
            o.Scope.Clear(); o.Scope.Add("openid"); o.Scope.Add("profile"); o.Scope.Add("email");
            o.CallbackPath = "/signin-oidc";
            o.SignedOutCallbackPath = "/signout-callback-oidc";
            o.MapInboundClaims = false;
            o.GetClaimsFromUserInfoEndpoint = true;
            o.SaveTokens = true;   // the id token is the hint of the sign-out
            o.TokenValidationParameters.NameClaimType = "name";
            o.TokenValidationParameters.RoleClaimType = "role";
            o.TokenValidationParameters.ValidIssuers = [authority, authority + "/"];
            if (!string.IsNullOrEmpty(internalUrl))
            {
                o.BackchannelHttpHandler = new InternalAuthorityHandler(authority, internalUrl);
            }
        });
    builder.Services.AddAuthorization(o => o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
}

/// <summary>The server's own calls to MatIdentity (discovery, keys, token, user info) go to its address on Docker's network.</summary>
sealed class InternalAuthorityHandler(string publicBase, string internalBase) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var url = request.RequestUri!.ToString();
        if (url.StartsWith(publicBase, StringComparison.OrdinalIgnoreCase))
        {
            request.RequestUri = new Uri(internalBase + url[publicBase.Length..]);
        }

        return base.SendAsync(request, cancellationToken);
    }
}
```

`/signin`: `app.MapGet("/signin", () => Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [OpenIdConnectDefaults.AuthenticationScheme])).AllowAnonymous();`.
The sign-out: a POST page or endpoint that returns `Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme])`.
Mark `/healthz` and the page "not set up" `AllowAnonymous`. Without the authority, a small middleware sends every request but `/healthz`
and static files to that page.

Choose the `dotnet` stack for an app with the sign-in unless the person asked for Node. In Node use `openid-client` version `6.1.7` the same way (discovery against the internal address with the public issuer, PKCE, a signed
cookie of the session kept in SQLite).
