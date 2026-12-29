using System.Globalization;
using System.Text;

namespace MatOS.Core.Logging;

/// <summary>
/// The rules of the general entry of the audit log (the web layer writes one for a change a person made through a page or the API when no service wrote
/// its own): which requests count, what they are called and how they ended. Pure. docs/ARCHITECTURE.md "Logging".
/// </summary>
public static class AuditRules
{
    /// <summary>Changes that are not actions worth an entry: a person's own look and arrangement, push in a browser, the bell, what an app reports.</summary>
    private static readonly string[] Ignored =
    [
        "/api/theme",
        "/api/home",
        "/api/push/",
        "/api/notifications",
        "/api/apps/v1/notifications",
        "/api/notify",
        "/api/setup/test",
        "/api/setup/progress",
        "/notifications",
        "/mcp",
        "/signout-backchannel",
        "/account/login",
        "/account/external",
        // A status page re-executed for a 404 or an error: the request it answers gets the entry, under its own path.
        "/statuscode",
        "/error",
    ];

    /// <summary>The values of the query an entry names (never a secret: a volume, a path, an id).</summary>
    private static readonly string[] Named = ["id", "slug", "app", "volume", "path", "handler", "tab", "node"];

    /// <summary>Whether a request gets a general entry: a change (not GET, HEAD or OPTIONS) by a person who is signed in (or of the first start), not ignored.</summary>
    public static bool ShouldRecord(string method, string path, bool signedIn, IReadOnlyDictionary<string, string?>? query = null)
    {
        if (HttpMethods(method) is false)
        {
            return false;
        }

        var lower = path.ToLowerInvariant();
        if (Ignored.Any(p => lower == p.TrimEnd('/') || lower.StartsWith(p.EndsWith('/') ? p : p + "/", StringComparison.Ordinal)))
        {
            return false;
        }

        // An upload comes in parts: its first part stands for it.
        if (lower is "/api/files/upload" or "/api/apps/v1/files/upload" && query is not null && query.TryGetValue("offset", out var offset) && offset is not (null or "" or "0"))
        {
            return false;
        }

        return signedIn || lower.StartsWith("/setup", StringComparison.Ordinal);
    }

    private static bool HttpMethods(string method)
        => !(string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) || string.Equals(method, "OPTIONS", StringComparison.OrdinalIgnoreCase));

    /// <summary>What a general entry names: the page or address and its handler (<c>/Settings/System: Save</c>).</summary>
    public static string TargetOf(string method, string path, string? handler)
    {
        var target = string.IsNullOrEmpty(path) ? "/" : path;
        if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
        {
            target = method.ToUpperInvariant() + " " + target;
        }

        return string.IsNullOrEmpty(handler) ? target : target + ": " + handler;
    }

    /// <summary>The values of the query a general entry names, as <c>id=3 volume=data</c> (null when there are none).</summary>
    public static string? DetailOf(IReadOnlyDictionary<string, string?> query)
    {
        var text = new StringBuilder();
        foreach (var name in Named)
        {
            if (name != "handler" && query.TryGetValue(name, out var value) && !string.IsNullOrEmpty(value))
            {
                text.Append(text.Length == 0 ? string.Empty : " ").Append(name).Append('=').Append(value.Length > 120 ? value[..120] : value);
            }
        }

        return text.Length == 0 ? null : text.ToString();
    }

    /// <summary>How a request ended by its status: refused (401, 403), failed (400 and up), else done.</summary>
    public static AuditOutcome OutcomeOf(int status) => status switch
    {
        401 or 403 => AuditOutcome.Denied,
        >= 400 => AuditOutcome.Failed,
        _ => AuditOutcome.Succeeded,
    };

    /// <summary>The way a request came, by its path: the MCP endpoint, the API, else a page.</summary>
    public static string ViaOf(string path)
    {
        var lower = path.ToLowerInvariant();
        if (lower == "/mcp" || lower.StartsWith("/mcp/", StringComparison.Ordinal))
        {
            return AuditVia.Mcp;
        }

        return lower.StartsWith("/api/", StringComparison.Ordinal) ? AuditVia.Api : AuditVia.Web;
    }

    /// <summary>The words of the status for the detail of a general entry.</summary>
    public static string StatusText(int status) => "HTTP " + status.ToString(CultureInfo.InvariantCulture);
}
