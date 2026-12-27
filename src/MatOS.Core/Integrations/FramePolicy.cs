namespace MatOS.Core.Integrations;

/// <summary>
/// The browser's rule for showing a page in a frame, from its headers: <c>Content-Security-Policy: frame-ancestors</c> wins over <c>X-Frame-Options</c>
/// (the engines name MatOS in <c>frame-ancestors</c> when MatOS gave them its addresses, <see cref="FrameLink"/>).
/// </summary>
public static class FramePolicy
{
    /// <summary>
    /// An app that works only over HTTPS (<see cref="Catalog.CatalogUi.Https"/>) needs a secure page around it as well: the browser counts a frame as a secure
    /// context only when every page around it is one, so in MatOS opened over plain HTTP (other than <c>localhost</c>) its encryption would not work. Null when the
    /// frame is fine, else why the app opens in a new tab.
    /// </summary>
    public static string? SecurePageMissing(bool appNeedsHttps, string pageOrigin)
    {
        if (!appNeedsHttps || !Uri.TryCreate(pageOrigin, UriKind.Absolute, out var page) || page.Scheme == Uri.UriSchemeHttps)
        {
            return null;
        }

        var host = page.Host.Trim('[', ']');
        var local = host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || (System.Net.IPAddress.TryParse(host, out var ip) && System.Net.IPAddress.IsLoopback(ip));
        return local ? null : "The app works only on a secure page, and MatOS is opened over plain HTTP here: it opens in a new tab.";
    }

    /// <summary>
    /// An app that signs people in through MatIdentity (<paramref name="signIn"/>, its public address) cannot do it in a frame of another site: the browser keeps
    /// the cookies of the sign-in from it (<c>localhost</c> and <c>127.0.0.1</c> are two sites, so are a name of this machine and its IP address). Null when both
    /// are one site, else why the app opens in a new tab.
    /// </summary>
    public static string? SignInElsewhere(string? signIn, string pageOrigin)
    {
        if (!Uri.TryCreate(signIn, UriKind.Absolute, out var there) || !Uri.TryCreate(pageOrigin, UriKind.Absolute, out var page) || SameSite(there, page))
        {
            return null;
        }

        var (at, signInAt) = page.Scheme != there.Scheme
            ? ($"{page.Scheme}://{page.Host}", $"{there.Scheme}://{there.Host}")
            : (page.Host, there.Host);
        return $"You opened MatOS at {at} and the sign-in is at {signInAt}. The browser keeps the two apart, so the app opens in a new tab.";
    }

    /// <summary>
    /// Whether the browser counts two addresses as one site. <c>http</c> and <c>https</c> are two; an IP address or a name without a dot is a site of its own; two
    /// names whose last two labels differ are two sites. Two names under one ending like <c>co.uk</c> pass as one here (no list of the public suffixes): the frame
    /// is tried then.
    /// </summary>
    private static bool SameSite(Uri one, Uri other)
    {
        if (one.Scheme != other.Scheme)
        {
            return false;
        }

        if (one.Host.Equals(other.Host, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return IsName(one) && IsName(other) && EndOf(one).Equals(EndOf(other), StringComparison.OrdinalIgnoreCase);

        static bool IsName(Uri uri) => uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.', StringComparison.Ordinal);
        static string EndOf(Uri uri) => string.Join('.', uri.Host.Split('.').TakeLast(2));
    }

    /// <summary>
    /// Whether the page at <paramref name="pageOrigin"/> may frame an app whose answer carries these headers, and why not. <paramref name="appOrigin"/> is the
    /// app's own origin (for <c>'self'</c> and <c>SAMEORIGIN</c>).
    /// </summary>
    public static (bool Allowed, string? Reason) Decide(IEnumerable<string>? xFrameOptions, IEnumerable<string>? contentSecurityPolicies, string pageOrigin, string? appOrigin)
    {
        var page = FrameLink.OriginOf(pageOrigin) ?? pageOrigin;
        var directives = (contentSecurityPolicies ?? [])
            .Select(policy => policy.Split(';').Select(d => d.Trim()).FirstOrDefault(d => d.StartsWith("frame-ancestors", StringComparison.OrdinalIgnoreCase)))
            .OfType<string>()
            .ToList();
        if (directives.Count > 0)
        {
            // Every policy that names frame-ancestors has to allow the page.
            foreach (var directive in directives)
            {
                var sources = directive.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).ToList();
                var allowed = sources.Any(s => s == "*"
                    || (s.Equals("'self'", StringComparison.OrdinalIgnoreCase) && string.Equals(appOrigin, page, StringComparison.OrdinalIgnoreCase))
                    || string.Equals(FrameLink.OriginOf(s), page, StringComparison.OrdinalIgnoreCase));
                if (!allowed)
                {
                    var others = sources.Where(s => !s.Equals("'self'", StringComparison.OrdinalIgnoreCase) && !s.Equals("'none'", StringComparison.OrdinalIgnoreCase)).ToList();
                    return (false, others.Count == 0
                        ? $"The app forbids being embedded (Content-Security-Policy: {directive})."
                        : $"The app may be embedded only by {string.Join(", ", others)}, not by {page} (Content-Security-Policy: frame-ancestors).");
                }
            }

            return (true, null);
        }

        if (xFrameOptions is not null)
        {
            var value = string.Join(',', xFrameOptions).Trim();
            var allowed = value.Equals("ALLOWALL", StringComparison.OrdinalIgnoreCase)
                || (value.Equals("SAMEORIGIN", StringComparison.OrdinalIgnoreCase) && string.Equals(appOrigin, page, StringComparison.OrdinalIgnoreCase));
            if (!allowed)
            {
                return (false, $"The app forbids being embedded (X-Frame-Options: {value}).");
            }
        }

        return (true, null);
    }
}
