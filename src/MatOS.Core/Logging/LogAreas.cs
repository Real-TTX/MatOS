namespace MatOS.Core.Logging;

/// <summary>One area of the log: the part of MatOS a line comes from, in words the Logs page filters by.</summary>
public sealed record LogArea(string Id, string Name);

/// <summary>
/// Which area a logger's category belongs to (<c>MatOS.Core.Apps.AppService</c> is <c>apps</c>). Pure; the first prefix that matches wins, so the
/// more precise ones come first. docs/ARCHITECTURE.md "Logging".
/// </summary>
public static class LogAreas
{
    public const string Apps = "apps";
    public const string Audit = "audit";
    public const string Backups = "backups";
    public const string Bindings = "bindings";
    public const string Builder = "builder";
    public const string Catalog = "catalog";
    public const string Cloud = "cloud";
    public const string Database = "database";
    public const string Docker = "docker";
    public const string Engines = "engines";
    public const string Http = "http";
    public const string Jobs = "jobs";
    public const string Mail = "mail";
    public const string Mcp = "mcp";
    public const string Network = "network";
    public const string Nodes = "nodes";
    public const string Notifications = "notifications";
    public const string People = "people";
    public const string Setup = "setup";
    public const string Sources = "sources";
    public const string System = "system";
    public const string Updates = "updates";
    public const string Volumes = "volumes";
    public const string Web = "web";

    /// <summary>The category of the lines of the calls to the engines and other services (<see cref="OutboundLogHandler"/>).</summary>
    public const string HttpCategory = "MatOS.Http";

    /// <summary>The category of the lines the audit log writes beside its entries.</summary>
    public const string AuditCategory = "MatOS.Audit";

    /// <summary>The category of the requests to MatOS itself.</summary>
    public const string RequestCategory = "MatOS.Web.Requests";

    /// <summary>Every area in the order the Logs page lists them.</summary>
    public static IReadOnlyList<LogArea> All { get; } =
    [
        new(Apps, "Apps"),
        new(Engines, "Engines"),
        new(Http, "Calls to engines and services"),
        new(Jobs, "Jobs"),
        new(Backups, "Backups"),
        new(Updates, "Updates"),
        new(Volumes, "Volumes and files"),
        new(Nodes, "Nodes"),
        new(Bindings, "Bindings"),
        new(Network, "Domain, proxy and DNS"),
        new(Cloud, "Free address and tunnel"),
        new(People, "People and sign-in"),
        new(Mail, "Mail"),
        new(Notifications, "Notifications"),
        new(Builder, "App Builder"),
        new(Sources, "App sources"),
        new(Catalog, "Catalog"),
        new(Setup, "First start"),
        new(Mcp, "MCP"),
        new(Docker, "Docker"),
        new(Audit, "Audit"),
        new(Web, "Web requests"),
        new(Database, "Database"),
        new(System, "System"),
    ];

    private static readonly (string Prefix, string Area)[] Prefixes =
    [
        (HttpCategory, Http),
        (AuditCategory, Audit),
        (RequestCategory, Web),
        ("MatOS.Core.Integrations.Tunnel", Cloud),
        ("MatOS.Core.Integrations.Hosted", Cloud),
        ("MatOS.Core.Integrations.Cloud", Cloud),
        ("MatOS.Core.Integrations.Services", Cloud),
        ("MatOS.Core.Integrations.Route", Network),
        ("MatOS.Core.Integrations.Reach", Network),
        ("MatOS.Core.Integrations.Dns", Network),
        ("MatOS.Core.Integrations.Matddns", Network),
        ("MatOS.Core.Integrations.Matcad", Network),
        ("MatOS.Core.Integrations.Proxy", Network),
        ("MatOS.Core.Integrations.Frame", Network),
        ("MatOS.Core.Integrations.MatIdentity", People),
        ("MatOS.Core.Integrations.Identity", People),
        ("MatOS.Core.Integrations.PersonAccess", People),
        ("MatOS.Core.Integrations.OwnerHandover", People),
        ("MatOS.Core.Integrations.MatSmtp", Mail),
        ("MatOS.Core.Integrations.Mail", Mail),
        ("MatOS.Core.Integrations", Bindings),
        ("MatOS.Core.Apps", Apps),
        ("MatOS.Core.Engines", Engines),
        ("MatOS.Core.Jobs", Jobs),
        ("MatOS.Core.Backups", Backups),
        ("MatOS.Core.Updates", Updates),
        ("MatOS.Core.Volumes", Volumes),
        ("MatOS.Core.Nodes", Nodes),
        ("MatOS.Core.Tasks", Docker),
        ("MatOS.Core.Docker", Docker),
        ("MatOS.Core.Auth", People),
        ("MatOS.Core.Users", People),
        ("MatOS.Core.Notifications", Notifications),
        ("MatOS.Core.Builder", Builder),
        ("MatOS.Core.Sources", Sources),
        ("MatOS.Core.Catalog", Catalog),
        ("MatOS.Core.Setup", Setup),
        ("MatOS.Core.Mcp", Mcp),
        ("MatOS.Web.Mcp", Mcp),
        ("MatOS.Web.Infrastructure.Mcp", Mcp),
        ("MatOS.Web.Infrastructure.MatIdentitySignIn", People),
        ("MatOS.Web.Infrastructure.Backchannel", People),
        ("MatOS.Web.Infrastructure.Session", People),
        ("MatOS.Web.Infrastructure.UpdateEndpoints", Updates),
        ("MatOS.Web.Infrastructure.FileEndpoints", Volumes),
        ("MatOS.Web.Infrastructure.Builder", Builder),
        ("MatOS.Web.Infrastructure.DbBootstrapper", Database),
        ("MatOS.Web.Infrastructure.Docker", Docker),
        ("MatOS.Web.Pages.Setup", Setup),
        ("MatOS.Web.Pages.People", People),
        ("MatOS.Web.Pages.Account", People),
        ("MatOS.Web.Pages.Builder", Builder),
        ("MatOS.Web", Web),
        ("Microsoft.EntityFrameworkCore", Database),
        ("Microsoft.AspNetCore", Web),
        ("System.Net.Http", Http),
        ("ModelContextProtocol", Mcp),
    ];

    /// <summary>The area of a category; <see cref="System"/> when nothing matches.</summary>
    public static string Of(string? category)
    {
        if (string.IsNullOrEmpty(category))
        {
            return System;
        }

        foreach (var (prefix, area) in Prefixes)
        {
            if (category.StartsWith(prefix, StringComparison.Ordinal))
            {
                return area;
            }
        }

        return System;
    }

    /// <summary>The name of an area for the page (its id when it is unknown).</summary>
    public static string NameOf(string? id) => All.FirstOrDefault(a => a.Id == id)?.Name ?? id ?? string.Empty;

    public static bool IsKnown(string? id) => All.Any(a => a.Id == id);

    /// <summary>A category of the framework (ASP.NET Core, EF Core, the HTTP client): its lines below Warning are left out unless its area asks for them.</summary>
    public static bool IsFramework(string? category)
        => category is not null && (category.StartsWith("Microsoft.", StringComparison.Ordinal) || category.StartsWith("System.", StringComparison.Ordinal));
}
