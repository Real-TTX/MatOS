namespace MatOS.Services.Cloud;

/// <summary>Where the portal goes after a sign-in: only an address of the portal itself, never another site.</summary>
public static class PortalReturn
{
    public static string Safe(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl) && returnUrl.StartsWith('/') && !returnUrl.StartsWith("//", StringComparison.Ordinal) && !returnUrl.Contains('\\')
        && new PathString(returnUrl.Split('?', '#')[0]).StartsWithSegments(PortalArea.Path, StringComparison.OrdinalIgnoreCase)
            ? returnUrl
            : PortalArea.Path;

    /// <summary><c>?returnUrl=...</c> for a link to the sign-in or the sign-up, or nothing.</summary>
    public static string Query(string? returnUrl) =>
        Safe(returnUrl) is { } safe && safe != PortalArea.Path ? "?returnUrl=" + Uri.EscapeDataString(safe) : "";
}
