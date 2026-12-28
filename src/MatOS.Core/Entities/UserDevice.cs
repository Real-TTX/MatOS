namespace MatOS.Core.Entities;

/// <summary>
/// A device a person signed in to MatOS (the app on a phone; docs/ARCHITECTURE.md "The interface for apps"): allowed in the browser, kept until the person
/// disconnects it or their account ends. Of its key only the SHA-256 is kept (<see cref="KeyHash"/>). It acts with the role its person has at each request.
/// </summary>
public class UserDevice : AuditableEntity
{
    public long UserId { get; set; }

    public User? User { get; set; }

    /// <summary>The SHA-256 of the key, lowercase hex.</summary>
    public string KeyHash { get; set; } = string.Empty;

    /// <summary>What the program calls itself (<c>matos-ios</c>).</summary>
    public string Client { get; set; } = string.Empty;

    /// <summary>What the person sees in the list ("iPhone of Anna").</summary>
    public string DeviceName { get; set; } = string.Empty;

    public DateTime? LastUsedAt { get; set; }

    /// <summary>The address the last request came from.</summary>
    public string? LastUsedFrom { get; set; }
}
