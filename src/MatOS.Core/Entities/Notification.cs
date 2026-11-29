namespace MatOS.Core.Entities;

/// <summary>
/// A notification of one person (docs/ARCHITECTURE.md "Notifications"): MatOS or an app raised it, and the hub made one row for every person it goes to, so
/// read and cleared are of that person. A raise with the same <see cref="Source"/> and <see cref="DedupeKey"/> merges into the open row (<see cref="Count"/>)
/// instead of making a new one. Clearing is a soft delete; the row stays, so a raise of a cleared key that was not resolved stays quiet a while.
/// </summary>
public class Notification : AuditableEntity
{
    public long UserId { get; set; }

    public User? User { get; set; }

    /// <summary>What it is about (<c>backup.failed</c>, <c>app.down</c>, <c>app</c> for one an app raised): the rules of the person go by it.</summary>
    public string Kind { get; set; } = string.Empty;

    public NotificationSeverity Severity { get; set; } = NotificationSeverity.Info;

    public string Title { get; set; } = string.Empty;

    public string? Text { get; set; }

    /// <summary>Where a click leads: a path of MatOS or an http(s) address (an app's page).</summary>
    public string? Link { get; set; }

    /// <summary>Who raised it: <c>matos</c>, or the slug of the app.</summary>
    public string Source { get; set; } = string.Empty;

    /// <summary>The name of the source as the list shows it (<c>MatOS</c>, the name of the app).</summary>
    public string SourceName { get; set; } = string.Empty;

    /// <summary>The key that makes a raise of the same thing one notification (<c>app.down:matsplit</c>); a new key when none was given.</summary>
    public string DedupeKey { get; set; } = string.Empty;

    /// <summary>How often it was raised since it was made.</summary>
    public int Count { get; set; } = 1;

    public DateTime RaisedAt { get; set; }

    /// <summary>The last time it was raised (the list is ordered by it).</summary>
    public DateTime LastRaisedAt { get; set; }

    public DateTime? ReadAt { get; set; }

    /// <summary>When the source said it is over (the app is up again): the list shows it as resolved, and the next raise of the key is a new one.</summary>
    public DateTime? ResolvedAt { get; set; }

    /// <summary>When the person cleared it (with the soft delete).</summary>
    public DateTime? ClearedAt { get; set; }

    /// <summary>When it went out by mail, and by push (null: not, or not yet).</summary>
    public DateTime? MailedAt { get; set; }

    public DateTime? PushedAt { get; set; }
}
