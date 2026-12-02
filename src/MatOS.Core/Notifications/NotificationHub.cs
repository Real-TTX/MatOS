using MatOS.Core.Setup;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Core.Notifications;

/// <summary>What a raise came to: how many people got it, of them how many as a new one and how many in one they had.</summary>
public sealed record RaiseResult(int People, int New, int Merged, IReadOnlyList<string> Problems)
{
    public bool Ok => Problems.Count == 0;
}

/// <summary>
/// The notification hub of MatOS (docs/ARCHITECTURE.md "Notifications"): MatOS's own notifications and those the apps hand over through <c>notify</c> come here.
/// It makes a row for every person the notification reaches (their role, the audience, their rules), merges a raise of the same key into the open row
/// (<see cref="NotificationRules.Decide"/>), and queues mail and push (<see cref="NotificationQueue"/>, sent by <see cref="NotificationDelivery"/>).
/// </summary>
public sealed class NotificationHub
{
    /// <summary>The source of MatOS's own notifications.</summary>
    public const string Self = "matos";

    public const int MaxList = 200;

    /// <summary>The most rows one undo brings back (a Clear all of a long list).</summary>
    public const int MaxUndo = 1000;

    private readonly MatOSDbContext _db;
    private readonly SystemConfigService _config;
    private readonly NotificationQueue _queue;

    public NotificationHub(MatOSDbContext db, SystemConfigService config, NotificationQueue queue)
    {
        _db = db;
        _config = config;
        _queue = queue;
    }

    /// <summary>MatOS raises one of its own (always for the administrators, unless the input names its audience).</summary>
    public Task<RaiseResult> RaiseAsync(NotificationInput input, CancellationToken ct = default) => RaiseAsync(input, Self, "MatOS", ct);

    /// <summary>Raises a notification of <paramref name="source"/> (<c>matos</c> or an app's slug) for the people it reaches.</summary>
    public async Task<RaiseResult> RaiseAsync(NotificationInput input, string source, string sourceName, CancellationToken ct = default)
    {
        var problems = NotificationRules.Validate(input.Title, input.Text, input.Link, input.DedupeKey);
        var audience = NotificationAudience.Normalize(input.Audience);
        if (audience is null)
        {
            problems.Add("audience must be admins, everyone or person.");
        }
        else if (audience == NotificationAudience.Person && string.IsNullOrWhiteSpace(input.Recipient))
        {
            problems.Add("to names the person (user name or e-mail) when the audience is person.");
        }

        if (problems.Count > 0)
        {
            return new RaiseResult(0, 0, 0, problems);
        }

        var now = DateTime.UtcNow;
        var local = TimeOnly.FromDateTime(DateTime.Now);
        var key = NotificationRules.KeyOf(input.DedupeKey);
        var config = await _config.GetAsync(ct);
        var people = (await _db.Users.Where(u => u.IsActive).ToListAsync(ct))
            .Where(u => NotificationRules.InAudience(u, audience!, input.Recipient) && NotificationRules.Reaches(u.Role, input.Kind, audience!))
            .ToList();

        var made = new List<(Notification Row, IReadOnlyList<string> Channels)>();
        int fresh = 0, merged = 0;
        foreach (var person in people)
        {
            var prefs = NotificationPreferences.Parse(person.NotificationSettings);
            var channels = NotificationRules.Channels(prefs, input.Kind, input.Severity, local, AddressOf(person, prefs, config) is not null);
            if (channels.Count == 0)
            {
                continue;
            }

            var latest = await _db.Notifications.IgnoreQueryFilters()
                .Where(n => n.UserId == person.Id && n.Source == source && n.DedupeKey == key)
                .OrderByDescending(n => n.Id)
                .FirstOrDefaultAsync(ct);
            var outcome = NotificationRules.Decide(latest, input.Severity, now);
            switch (outcome)
            {
                case RaiseOutcome.Suppress:
                    continue;
                case RaiseOutcome.New:
                    var row = new Notification
                    {
                        UserId = person.Id,
                        Kind = input.Kind,
                        Severity = input.Severity,
                        Title = input.Title.Trim(),
                        Text = string.IsNullOrWhiteSpace(input.Text) ? null : input.Text.Trim(),
                        Link = NotificationRules.SafeLink(input.Link),
                        Source = source,
                        SourceName = Cut(sourceName, 100),
                        DedupeKey = key,
                        RaisedAt = now,
                        LastRaisedAt = now,
                    };
                    _db.Notifications.Add(row);
                    made.Add((row, channels));
                    fresh++;
                    break;
                default:
                    var open = latest!;
                    open.Count++;
                    open.LastRaisedAt = now;
                    open.Title = input.Title.Trim();
                    open.Text = string.IsNullOrWhiteSpace(input.Text) ? open.Text : input.Text.Trim();
                    open.Link = NotificationRules.SafeLink(input.Link) ?? open.Link;
                    if (input.Severity > open.Severity)
                    {
                        open.Severity = input.Severity;
                    }

                    if (outcome == RaiseOutcome.MergeAgain)
                    {
                        open.ReadAt = null;
                        made.Add((open, channels));
                    }

                    merged++;
                    break;
            }
        }

        await _db.SaveChangesAsync(ct);
        foreach (var (row, channels) in made)
        {
            var mail = channels.Contains(NotificationChannels.Mail);
            var push = channels.Contains(NotificationChannels.Push);
            if (mail || push)
            {
                _queue.Enqueue(new DeliveryWork(row.Id, mail, push));
            }
        }

        return new RaiseResult(fresh + merged, fresh, merged, []);
    }

    /// <summary>The source says it is over (the app runs again): the open rows of the key are resolved, so the next raise is a new one. The number of rows.</summary>
    public async Task<int> ResolveAsync(string source, string key, CancellationToken ct = default)
    {
        var rows = await _db.Notifications.IgnoreQueryFilters()
            .Where(n => n.Source == source && n.DedupeKey == key && n.ResolvedAt == null)
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            row.ResolvedAt = DateTime.UtcNow;
        }

        await _db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>The open keys of a source that start with <paramref name="prefix"/> (for the watcher: what it raised and may resolve).</summary>
    public Task<List<string>> OpenKeysAsync(string source, string prefix, CancellationToken ct = default)
        => _db.Notifications.IgnoreQueryFilters()
            .Where(n => n.Source == source && n.ResolvedAt == null && n.DedupeKey.StartsWith(prefix))
            .Select(n => n.DedupeKey)
            .Distinct()
            .ToListAsync(ct);

    /// <summary>The notifications of a person, the newest first.</summary>
    public Task<List<Notification>> ListAsync(long userId, bool unreadOnly = false, int limit = MaxList, CancellationToken ct = default)
        => _db.Notifications.AsNoTracking()
            .Where(n => n.UserId == userId && (!unreadOnly || n.ReadAt == null))
            .OrderByDescending(n => n.LastRaisedAt).ThenByDescending(n => n.Id)
            .Take(Math.Clamp(limit, 1, MaxList))
            .ToListAsync(ct);

    public Task<int> UnreadCountAsync(long userId, CancellationToken ct = default)
        => _db.Notifications.CountAsync(n => n.UserId == userId && n.ReadAt == null, ct);

    /// <summary>
    /// Marks one (<paramref name="id"/>), those of one source (<paramref name="source"/>, a group of the notification center) or all notifications of the person
    /// as read; the number changed.
    /// </summary>
    public async Task<int> MarkReadAsync(long userId, long? id, CancellationToken ct = default, string? source = null)
    {
        var rows = await Mine(userId, id, source).Where(n => n.ReadAt == null).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var row in rows)
        {
            row.ReadAt = now;
        }

        await _db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>Marks one notification of the person as unread again (a swipe to the right in the notification center); whether it changed.</summary>
    public async Task<bool> MarkUnreadAsync(long userId, long id, CancellationToken ct = default)
    {
        var row = await _db.Notifications.FirstOrDefaultAsync(n => n.UserId == userId && n.Id == id && n.ReadAt != null, ct);
        if (row is null)
        {
            return false;
        }

        row.ReadAt = null;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>
    /// Clears one, those of one source (a group) or all notifications of the person (a soft delete, so a key that is not over stays quiet a while); the ids
    /// cleared, so the notification center can offer to undo it (<see cref="RestoreAsync"/>). Read stays as it was: an undo brings back what was unread.
    /// </summary>
    public async Task<List<long>> ClearAsync(long userId, long? id, CancellationToken ct = default, string? source = null)
    {
        var rows = await Mine(userId, id, source).ToListAsync(ct);
        var now = DateTime.UtcNow;
        foreach (var row in rows)
        {
            row.ClearedAt = now;
        }

        _db.Notifications.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return rows.Select(r => r.Id).ToList();
    }

    /// <summary>
    /// The undo of a clear: the rows of the person among <paramref name="ids"/> that were cleared in the last <see cref="NotificationRules.UndoWithin"/> come back
    /// as they were (read or unread); the number restored. Older ones stay cleared (the undo of the center is a toast of a few seconds).
    /// </summary>
    public async Task<int> RestoreAsync(long userId, IReadOnlyCollection<long> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0)
        {
            return 0;
        }

        var since = DateTime.UtcNow - NotificationRules.UndoWithin;
        var wanted = ids.Distinct().Take(MaxUndo).ToList();
        var rows = await _db.Notifications.IgnoreQueryFilters()
            .Where(n => n.UserId == userId && wanted.Contains(n.Id) && n.UpdateState == UpdateState.Deleted && n.ClearedAt != null && n.ClearedAt >= since)
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            row.ClearedAt = null;
            row.UpdateState = UpdateState.Updated;
        }

        await _db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>The rows of a person that are not cleared: one, those of a source, or all.</summary>
    private IQueryable<Notification> Mine(long userId, long? id, string? source)
        => _db.Notifications.Where(n => n.UserId == userId && (id == null || n.Id == id) && (source == null || n.Source == source));

    /// <summary>
    /// Where the mail of a person goes: the address of their rules, else (an administrator) the one of the first start, else their user name when it is an
    /// address; null when there is none.
    /// </summary>
    public static string? AddressOf(User person, NotificationPreferences prefs, SystemConfig config)
    {
        if (MatOSMail.AccountLike(prefs.Email))
        {
            return prefs.Email!.Trim();
        }

        if (person.Role == UserRole.Admin && MatOSMail.AccountLike(config.AdminEmail))
        {
            return config.AdminEmail!.Trim();
        }

        return MatOSMail.AccountLike(person.Username) ? AccountRules.NormalizeEmail(person.Username) ?? person.Username.Trim() : null;
    }

    private static string Cut(string value, int max) => value.Length <= max ? value : value[..max];
}
