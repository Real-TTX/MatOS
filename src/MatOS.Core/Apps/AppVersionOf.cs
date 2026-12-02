using MatOS.Core.Integrations;
using MatOS.Core.Updates;

namespace MatOS.Core.Apps;

/// <summary>The version the page of an app names (docs/ARCHITECTURE.md "The page of an app").</summary>
public static class AppVersionOf
{
    /// <summary>
    /// What the app says through the platform contract, else the tag of its image unless it is <c>latest</c>; null when neither names one. A definition
    /// without its <c>app</c> object (the JSON lacked it) counts as saying nothing.
    /// </summary>
    public static string? Of(PlatformDefinition? definition, string? image)
        => definition?.App?.Version is { Length: > 0 } said ? said : ImageReference.Parse(image)?.VersionTag;
}
