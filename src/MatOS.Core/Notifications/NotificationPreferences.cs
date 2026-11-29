using System.Text.Json;
using System.Text.Json.Serialization;
using MatOS.Core.Entities;

namespace MatOS.Core.Notifications;

/// <summary>The channels a notification can take: the list on the home screen, a mail through MatSMTP, a push message to the browsers of the person.</summary>
public static class NotificationChannels
{
    public const string Center = "center";
    public const string Mail = "mail";
    public const string Push = "push";

    public static readonly IReadOnlyList<string> All = [Center, Mail, Push];
}

/// <summary>What one channel takes: on or off, from which severity on, and which kinds (all when <see cref="Kinds"/> is null).</summary>
public sealed class ChannelRule
{
    public bool Enabled { get; set; } = true;

    public NotificationSeverity MinSeverity { get; set; } = NotificationSeverity.Info;

    /// <summary>The kinds the channel takes; null = all of them.</summary>
    public List<string>? Kinds { get; set; }

    /// <summary>A rule from the form of the rules: every kind the person can get ticked is "all" (null), so a kind that comes later is taken too.</summary>
    public static ChannelRule From(bool enabled, string? severity, IEnumerable<string> ticked, IReadOnlyCollection<string> visible)
    {
        var kinds = ticked.Where(visible.Contains).Distinct(StringComparer.Ordinal).ToList();
        return new ChannelRule
        {
            Enabled = enabled,
            MinSeverity = NotificationRules.ParseSeverity(severity) ?? NotificationSeverity.Info,
            Kinds = visible.All(kinds.Contains) ? null : kinds,
        };
    }

    public bool Takes(string kind, NotificationSeverity severity)
        => Enabled && severity >= MinSeverity && (kind == NotificationKinds.Test || Kinds is null || Kinds.Contains(kind, StringComparer.Ordinal));
}

/// <summary>The hours in which mail and push wait (the list still shows everything); errors may break through.</summary>
public sealed class QuietHours
{
    public bool Enabled { get; set; }

    /// <summary>Minutes after midnight, local time of this machine: 22:00 and 07:00.</summary>
    public int FromMinute { get; set; } = 22 * 60;

    public int ToMinute { get; set; } = 7 * 60;

    public bool ErrorsBreakThrough { get; set; } = true;

    /// <summary>Whether <paramref name="time"/> lies in the quiet hours (a span over midnight included; from = to is the whole day).</summary>
    public bool Covers(TimeOnly time)
    {
        if (!Enabled)
        {
            return false;
        }

        var minute = time.Hour * 60 + time.Minute;
        var from = Math.Clamp(FromMinute, 0, 24 * 60 - 1);
        var to = Math.Clamp(ToMinute, 0, 24 * 60 - 1);
        return from == to || (from < to ? minute >= from && minute < to : minute >= from || minute < to);
    }
}

/// <summary>
/// The rules of the notifications of one person (<c>User.NotificationSettings</c>): which kinds and severities go to which channel, the quiet hours and the
/// address of the mail. The defaults: everything in the list, warnings and errors by mail and push.
/// </summary>
public sealed class NotificationPreferences
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public ChannelRule Center { get; set; } = new();

    public ChannelRule Mail { get; set; } = new() { MinSeverity = NotificationSeverity.Warning };

    public ChannelRule Push { get; set; } = new() { MinSeverity = NotificationSeverity.Warning };

    public QuietHours Quiet { get; set; } = new();

    /// <summary>Where the mail goes; null = the address MatOS knows (an administrator: the one of the first start, else the user name when it is one).</summary>
    public string? Email { get; set; }

    public ChannelRule Rule(string channel) => channel switch
    {
        NotificationChannels.Mail => Mail,
        NotificationChannels.Push => Push,
        _ => Center,
    };

    /// <summary>The rules stored for a person; the defaults for none or for JSON that cannot be read.</summary>
    public static NotificationPreferences Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new NotificationPreferences();
        }

        try
        {
            var prefs = JsonSerializer.Deserialize<NotificationPreferences>(json, Json) ?? new NotificationPreferences();
            prefs.Center ??= new ChannelRule();
            prefs.Mail ??= new ChannelRule { MinSeverity = NotificationSeverity.Warning };
            prefs.Push ??= new ChannelRule { MinSeverity = NotificationSeverity.Warning };
            prefs.Quiet ??= new QuietHours();
            return prefs;
        }
        catch (JsonException)
        {
            return new NotificationPreferences();
        }
    }

    public string Serialize() => JsonSerializer.Serialize(this, Json);
}
