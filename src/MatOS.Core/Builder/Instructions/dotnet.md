# .NET 10 with Razor Pages

Structure (one project is enough for a built app):

```
Dockerfile
.dockerignore            bin/ obj/ *.db
icon.svg
README.md
src/App/App.csproj      Sdk "Microsoft.NET.Sdk.Web", <TargetFramework>net10.0</TargetFramework>, <Nullable>enable</Nullable>, <ImplicitUsings>enable</ImplicitUsings>
src/App/Program.cs
src/App/Data/AppDb.cs   the DbContext; the entities in Data/*.cs, one per file
src/App/Pages/_ViewImports.cshtml, _ViewStart.cshtml, Shared/_Layout.cshtml, Index.cshtml(.cs) ...
src/App/wwwroot/css/app.css, js/app.js, icon.svg (the same icon)
```

Name the project after the app without spaces (`RecipeBox`), and the namespace the same. File-scoped namespaces. In `_ViewImports.cshtml`:
`@using <Namespace>`, `@namespace <Namespace>.Pages`, `@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers`.

- **Data**: EF Core with SQLite (`Microsoft.EntityFrameworkCore.Sqlite` version `10.0.11`), the database file `app.db` in the data folder
  (`DATA_PATH`, default `/data`: `Data Source=/data/app.db`). The first version creates the schema with `db.Database.EnsureCreated()` at the
  start. When a later version changes the model, it adds the new tables and columns at the start with plain SQL that looks first
  (`PRAGMA table_info(<Table>)`, `CREATE TABLE IF NOT EXISTS`), so the person's data stays: never drop or recreate a table that holds data.
  Tables are named in the singular (`modelBuilder.Entity<Recipe>().ToTable("Recipe")`); every table has `Id` (long) as its key.
- **Pages**: a page model per page (`OnGetAsync`, `OnPostAsync`), `[BindProperty]` input, validation with data annotations and `ModelState`,
  the tag helpers (`asp-for`, `asp-validation-for`, `asp-page`, `asp-route-id`). After a POST that worked, redirect (`RedirectToPage`) and
  show a short message on the next page through `[TempData]`. Anti-forgery stays on (Razor Pages adds it to every form).
- **Program.cs**, in this order: the services (`AddRazorPages`, `AddDbContext`, `AddAntiforgery(o => o.SuppressXFrameOptionsHeader = true)`),
  the forwarded headers; then `app.UseForwardedHeaders()`, the security headers (a small middleware, see "Security"), `UseStaticFiles()`,
  `UseRouting()`, authentication and authorization if the app signs people in, `MapRazorPages()`, `MapGet("/healthz", () => "ok")`; then
  create or bring up to date the database in a scope, and `app.Run()`.
- Behind the reverse proxy of MatOS: `builder.Services.Configure<ForwardedHeadersOptions>(o => { o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto | ForwardedHeaders.XForwardedHost; o.KnownIPNetworks.Clear(); o.KnownProxies.Clear(); });`
  (the app is reached only through the proxy on Docker's network). No `UseHttpsRedirection`, no HSTS: the proxy speaks https, inside it is http.
- The keys of ASP.NET's data protection (cookies, anti-forgery) live in the data folder, so a restart does not end every session:
  `builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataPath, "keys")));`.
- Dates: store UTC (`DateTime.UtcNow`), show them in the browser's time zone only where it matters.

Dockerfile (replace `App` with the project's name):

```
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY src/App/App.csproj src/App/
RUN dotnet restore src/App/App.csproj
COPY src/ src/
RUN dotnet publish src/App/App.csproj -c Release -o /app -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
RUN mkdir -p /data && touch /data/.keep && chown -R app:app /data
ENV ASPNETCORE_HTTP_PORTS=8080 ASPNETCORE_ENVIRONMENT=Production DATA_PATH=/data
VOLUME ["/data"]
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "App.dll"]
```

The aspnet image has no curl: do not add a HEALTHCHECK. Never use a preview or nightly image, and never a warning as an error.
{{MATUI_DOTNET}}
