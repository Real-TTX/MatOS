using System.Collections.Concurrent;
using MatOS.Core.Entities;

namespace MatOS.Core.Notifications;

/// <summary>What a notification says before the hub sends it to people: the same for MatOS's own and for one an app hands over through <c>notify</c>.</summary>
public sealed record NotificationInput(
    string Kind,
    NotificationSeverity Severity,
    string Title,
    string? Text = null,
    string? Link = null,
    string? DedupeKey = null,
    string Audience = NotificationAudience.Admins,
    string? Recipient = null);

/// <summary>Who gets a notification: the administrators, every person, or one person (<see cref="NotificationInput.Recipient"/>: user name or e-mail).</summary>
public static class NotificationAudience
{
    public const string Admins = "admins";
    public const string Everyone = "everyone";
    public const string Person = "person";

    public static string? Normalize(string? audience) => audience?.Trim().ToLowerInvariant() switch
    {
        null or "" or "admins" or "admin" => Admins,
        "everyone" or "all" or "users" => Everyone,
        "person" or "user" => Person,
        _ => null,
    };
}

/// <summary>What a raise does with the row of a person that has the same key (<see cref="NotificationRules.Decide"/>).</summary>
public enum RaiseOutcome
{
    /// <summary>A new row (no open one, or the last was resolved, or cleared long ago).</summary>
    New,

    /// <summary>Into the open row: it counts once more and moves up, quietly.</summary>
    Merge,

    /// <summary>Into the open row, and it is unread again and goes out once more (it was read a while ago, or it is worse now).</summary>
    MergeAgain,

    /// <summary>Nothing: the person cleared it a short while ago and it is not over.</summary>
    Suppress,
}

/// <summary>
/// The rules of the notifications, pure (docs/ARCHITECTURE.md "Notifications"): the checks of the input, dedupe, who gets it, which channel takes it, the
/// quiet hours. The hub (<see cref="NotificationHub"/>) applies them.
/// </summary>
public static class NotificationRules
{
    public const int MaxTitle = 200;
    public const int MaxText = 2000;
    public const int MaxLink = 500;
    public const int MaxKey = 200;

    /// <summary>A notification that was read comes back (unread, mail and push again) when it is raised after this.</summary>
    public static readonly TimeSpan RenotifyAfter = TimeSpan.FromHours(24);

    /// <summary>A notification that was cleared and is not over stays quiet this long; a raise after it is a new one.</summary>
    public static readonly TimeSpan QuietAfterClear = TimeSpan.FromHours(24);

    /// <summary>How long a clear can be undone (the toast of the notification center offers it a few seconds; the server allows a while longer).</summary>
    public static readonly TimeSpan UndoWithin = TimeSpan.FromMinutes(10);

    /// <summary>The token that undoes a clear: the time of the clear (every row of one clear has it), as its ticks. It names no row; the hub restores only the person's own.</summary>
    public static string UndoToken(DateTime clearedAtUtc) => clearedAtUtc.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The time of the clear a token names (UTC), null for something else.</summary>
    public static DateTime? UndoTime(string? token)
        => long.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks) && ticks > 0 && ticks <= DateTime.MaxValue.Ticks
            ? new DateTime(ticks, DateTimeKind.Utc)
            : null;

    /// <summary>How many notifications one app may hand over in a minute.</summary>
    public const int PerAppPerMinute = 30;

    /// <summary>The severity of a word (<c>info</c>, <c>success</c>, <c>warning</c>/<c>warn</c>, <c>error</c>/<c>danger</c>), null for another; none is info.</summary>
    public static NotificationSeverity? ParseSeverity(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        null or "" or "info" => NotificationSeverity.Info,
        "success" or "ok" => NotificationSeverity.Success,
        "warning" or "warn" => NotificationSeverity.Warning,
        "error" or "danger" or "critical" => NotificationSeverity.Error,
        _ => null,
    };

    public static string WordOf(NotificationSeverity severity) => severity switch
    {
        NotificationSeverity.Success => "success",
        NotificationSeverity.Warning => "warning",
        NotificationSeverity.Error => "error",
        _ => "info",
    };

    /// <summary>The problems of what an app hands over (empty when there are none), in words for the app's developer.</summary>
    public static List<string> Validate(string? title, string? text, string? link, string? key)
    {
        var problems = new List<string>();
        if (string.IsNullOrWhiteSpace(title))
        {
            problems.Add("title is required.");
        }
        else if (title.Trim().Length > MaxTitle)
        {
            problems.Add($"title is longer than {MaxTitle} characters.");
        }

        if (text?.Length > MaxText)
        {
            problems.Add($"text is longer than {MaxText} characters.");
        }

        if (!string.IsNullOrWhiteSpace(link) && SafeLink(link) is null)
        {
            problems.Add("link must be an http(s) address or a path that starts with /.");
        }

        if (key?.Length > MaxKey)
        {
            problems.Add($"key is longer than {MaxKey} characters.");
        }

        if (key is not null && key.Any(char.IsControl))
        {
            problems.Add("key must not contain control characters.");
        }

        return problems;
    }

    /// <summary>A link the list may open: an absolute http(s) address, or a path of MatOS (<c>/Backups</c>, never <c>//host</c>); else null.</summary>
    public static string? SafeLink(string? link)
    {
        var value = link?.Trim();
        if (string.IsNullOrEmpty(value) || value.Length > MaxLink || value.Any(char.IsControl))
        {
            return null;
        }

        if (value.StartsWith('/'))
        {
            return value.StartsWith("//", StringComparison.Ordinal) || value.StartsWith("/\\", StringComparison.Ordinal) ? null : value;
        }

        return Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.Host.Length > 0 && string.IsNullOrEmpty(uri.UserInfo)
            ? uri.ToString()
            : null;
    }

    /// <summary>The key of a raise: the one given, else one of its own (it is never merged).</summary>
    public static string KeyOf(string? key) => string.IsNullOrWhiteSpace(key) ? "n:" + Guid.NewGuid().ToString("N") : key.Trim();

    /// <summary>
    /// What a raise does with the latest row of the person with the same source and key (<paramref name="latest"/>, cleared ones included; null when there is none).
    /// </summary>
    public static RaiseOutcome Decide(Notification? latest, NotificationSeverity severity, DateTime now)
    {
        if (latest is null || latest.ResolvedAt is not null)
        {
            return RaiseOutcome.New;
        }

        if (latest.ClearedAt is { } cleared)
        {
            return now - cleared < QuietAfterClear && severity <= latest.Severity ? RaiseOutcome.Suppress : RaiseOutcome.New;
        }

        if (severity > latest.Severity || (latest.ReadAt is { } read && now - read >= RenotifyAfter))
        {
            return RaiseOutcome.MergeAgain;
        }

        return RaiseOutcome.Merge;
    }

    /// <summary>Whether a person gets a notification at all: an administrator gets everything meant for them; a user never a kind only for administrators.</summary>
    public static bool Reaches(UserRole role, string kind, string audience)
    {
        if (role == UserRole.Admin)
        {
            return true;
        }

        return role == UserRole.User && !NotificationKinds.IsAdminOnly(kind) && audience is NotificationAudience.Everyone or NotificationAudience.Person;
    }

    /// <summary>Whether the audience names a person among all people: the administrators, everybody, or the one person.</summary>
    public static bool InAudience(User user, string audience, string? recipient) => audience switch
    {
        NotificationAudience.Admins => user.Role == UserRole.Admin,
        NotificationAudience.Everyone => true,
        NotificationAudience.Person => recipient is { Length: > 0 } && string.Equals(user.Username, recipient.Trim(), StringComparison.OrdinalIgnoreCase),
        _ => false,
    };

    /// <summary>
    /// The channels that take a notification for a person now: the list when its rule takes it (else the person does not get it at all), mail and push by
    /// their rules, unless it is quiet (errors break through when the person says so). Mail needs an address.
    /// </summary>
    public static IReadOnlyList<string> Channels(NotificationPreferences prefs, string kind, NotificationSeverity severity, TimeOnly localTime, bool hasAddress)
    {
        if (!prefs.Center.Takes(kind, severity))
        {
            return [];
        }

        var channels = new List<string> { NotificationChannels.Center };
        var quiet = prefs.Quiet.Covers(localTime) && !(prefs.Quiet.ErrorsBreakThrough && severity == NotificationSeverity.Error);
        if (quiet)
        {
            return channels;
        }

        if (hasAddress && prefs.Mail.Takes(kind, severity))
        {
            channels.Add(NotificationChannels.Mail);
        }

        if (prefs.Push.Takes(kind, severity))
        {
            channels.Add(NotificationChannels.Push);
        }

        return channels;
    }

    // ---- the notification center (the page and the panel of the bell): its groups, the time in words, the icons

    /// <summary>The rows by their source (MatOS or an app), the group of the newest first; the order of the list is kept inside a group.</summary>
    public static IReadOnlyList<IGrouping<string, Notification>> ByGroup(IEnumerable<Notification> rows)
        => rows.GroupBy(n => n.Source, StringComparer.Ordinal).ToList();

    /// <summary>A group as a request names it (<c>matos</c> or an app's slug); null for all of them.</summary>
    public static string? GroupOf(string? source)
        => string.IsNullOrWhiteSpace(source) || source.Trim().Length > 100 ? null : source.Trim();

    /// <summary>The address of an icon of the catalog (a file below <c>/img/apps/</c>, a path or an absolute address, as the tag helper app-icon has it); null for none.</summary>
    public static string? IconUrl(string? icon)
        => string.IsNullOrWhiteSpace(icon) ? null
            : icon.StartsWith("http", StringComparison.OrdinalIgnoreCase) || icon.StartsWith('/') ? icon : "/img/apps/" + icon;

    /// <summary>
    /// When it was raised, in words like a phone: "now", "5 min", "3 h" today, "Yesterday", the weekday within a week, else the date (by the clock of this machine).
    /// </summary>
    public static string Ago(DateTime utc, DateTime nowUtc)
    {
        var span = nowUtc - utc;
        if (span < TimeSpan.FromMinutes(1))
        {
            return "now";
        }

        if (span < TimeSpan.FromHours(1))
        {
            return $"{(int)span.TotalMinutes} min";
        }

        var local = utc.ToLocalTime();
        var today = nowUtc.ToLocalTime().Date;
        if (local.Date == today)
        {
            return $"{(int)span.TotalHours} h";
        }

        if (local.Date == today.AddDays(-1))
        {
            return "Yesterday";
        }

        return local.Date > today.AddDays(-7)
            ? local.ToString("dddd", System.Globalization.CultureInfo.InvariantCulture)
            : local.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }
}

/// <summary>How many notifications each app handed over in the current minute (<see cref="NotificationRules.PerAppPerMinute"/>); a singleton.</summary>
public sealed class NotifyRateLimit
{
    private readonly ConcurrentDictionary<long, (long Minute, int Count)> _counts = new();

    /// <summary>True when the app may hand over one more now (and counts it).</summary>
    public bool Allow(long appId, DateTime now, int limit = NotificationRules.PerAppPerMinute)
    {
        var minute = now.Ticks / TimeSpan.TicksPerMinute;
        var next = _counts.AddOrUpdate(appId, _ => (minute, 1), (_, old) => old.Minute == minute ? (minute, old.Count + 1) : (minute, 1));
        return next.Count <= limit;
    }
}
