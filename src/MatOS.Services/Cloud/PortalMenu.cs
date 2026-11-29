using MatOS.Services.Admin;

namespace MatOS.Services.Cloud;

/// <summary>The menu of the portal (the layout _Portal draws it; the account and the sign-out are at its foot).</summary>
public static class PortalMenu
{
    public static readonly IReadOnlyList<AdminMenuItem> Items =
    [
        new("My MatOS", "/account", "server"),
        new("Addresses", "/account/addresses", "globe"),
        new("Account", "/account/settings", "user"),
    ];

    /// <summary>The entry a path belongs to: the longest one it starts with (the page of an installation marks My MatOS).</summary>
    public static string ActiveHref(string path)
    {
        path = path.TrimEnd('/').ToLowerInvariant();
        if (path.StartsWith("/account/address", StringComparison.Ordinal))
        {
            return "/account/addresses";
        }

        if (path.StartsWith("/account/settings", StringComparison.Ordinal) || path.StartsWith("/account/secondstep", StringComparison.Ordinal))
        {
            return "/account/settings";
        }

        return "/account";
    }
}
