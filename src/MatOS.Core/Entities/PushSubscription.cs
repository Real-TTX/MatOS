namespace MatOS.Core.Entities;

/// <summary>
/// One browser of a person that receives the notifications as push messages (Web Push, RFC 8030/8291/8292; docs/ARCHITECTURE.md "Notifications"): the
/// address of its push service and the keys the messages are encrypted for. A push service that answers 404 or 410 has forgotten it: the row goes.
/// </summary>
public class PushSubscription : AuditableEntity
{
    /// <summary>Opaque key of the row (UUID), used by the pages; never the endpoint.</summary>
    public string Token { get; set; } = string.Empty;

    public long UserId { get; set; }

    public User? User { get; set; }

    /// <summary>The push service's address for this browser (https).</summary>
    public string Endpoint { get; set; } = string.Empty;

    /// <summary>The browser's public key (P-256, base64url) and its authentication secret (base64url).</summary>
    public string P256dh { get; set; } = string.Empty;

    public string Auth { get; set; } = string.Empty;

    /// <summary>What browser it is, so the person can tell them apart.</summary>
    public string? Device { get; set; }

    public DateTime? LastSentAt { get; set; }

    /// <summary>Sends in a row that failed; the row goes after a few.</summary>
    public int Failures { get; set; }
}
