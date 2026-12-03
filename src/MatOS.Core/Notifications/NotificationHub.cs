using MatOS.Core.Catalog;
using MatOS.Core.Setup;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Core.Notifications;

/// <summary>What a clear took away: its rows, and the token that undoes it (null when nothing was cleared).</summary>
public sealed record ClearResult(IReadOnlyList<long> Ids, string? Undo)
{
    public int Count => Ids.Count;
}

/// <summary>
/// The answer of a change in the notification center (<c>/api/notifications/…</c>): how many rows it changed, the unread count after it, and for a clear the token
/// that undoes it.
/// </summary>
public sealed record CenterAnswer(int Changed, int Unread, string? Undo = null);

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
    /// Marks notifications of the person as read: one (<paramref name="id"/>), those of one source (<paramref name="source"/>, a group of the notification center),
    /// those named (<paramref name="ids"/>, the rows a page shows), or all; the number changed.
    /// </summary>
    public async Task<int> MarkReadAsync(long userId, long? id, CancellationToken ct = default, string? source = null, IReadOnlyCollection<long>? ids = null)
    {
        var rows = await Mine(userId, id, source, ids).Where(n => n.ReadAt == null).ToListAsync(ct);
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
    /// Clears notifications of the person, as <see cref="MarkReadAsync"/> chooses them (a soft delete, so a key that is not over stays quiet a while). Every row
    /// of one clear gets the same <see cref="Notification.ClearedAt"/>; that time is the undo (<see cref="NotificationRules.UndoToken"/>, <see cref="RestoreAsync"/>),
    /// so an undo needs no list of ids, however many were cleared. Read stays as it was: an undo brings back what was unread.
    /// </summary>
    public async Task<ClearResult> ClearAsync(long userId, long? id, CancellationToken ct = default, string? source = null, IReadOnlyCollection<long>? ids = null)
    {
        var rows = await Mine(userId, id, source, ids).ToListAsync(ct);
        if (rows.Count == 0)
        {
            return new ClearResult([], null);
        }

        var now = DateTime.UtcNow;
        foreach (var row in rows)
        {
            row.ClearedAt = now;
        }

        _db.Notifications.RemoveRange(rows);
        await _db.SaveChangesAsync(ct);
        return new ClearResult(rows.Select(r => r.Id).ToList(), NotificationRules.UndoToken(now));
    }

    /// <summary>
    /// The undo of a clear: the rows of the person that the clear of <paramref name="undo"/> took away come back as they were (read or unread), while the clear
    /// is less than <see cref="NotificationRules.UndoWithin"/> ago; the number restored. Never a row of another person, whatever the token says.
    /// </summary>
    public async Task<int> RestoreAsync(long userId, string? undo, CancellationToken ct = default)
    {
        if (NotificationRules.UndoTime(undo) is not { } at || DateTime.UtcNow - at > NotificationRules.UndoWithin)
        {
            return 0;
        }

        var rows = await _db.Notifications.IgnoreQueryFilters()
            .Where(n => n.UserId == userId && n.UpdateState == UpdateState.Deleted && n.ClearedAt == at)
            .ToListAsync(ct);
        foreach (var row in rows)
        {
            row.ClearedAt = null;
            row.UpdateState = UpdateState.Updated;
        }

        await _db.SaveChangesAsync(ct);
        return rows.Count;
    }

    /// <summary>
    /// The icon of each source of <paramref name="rows"/> (the notification center groups by it): MatOS's planet, an installed app's icon of the catalog; a source
    /// without one is not in the map (the center draws its initials).
    /// </summary>
    public async Task<Dictionary<string, string>> IconsAsync(CatalogService catalog, IEnumerable<Notification> rows, CancellationToken ct = default)
    {
        var sources = rows.Select(n => n.Source).Distinct().ToList();
        var icons = new Dictionary<string, string>(StringComparer.Ordinal);
        if (sources.Remove(Self))
        {
            icons[Self] = "/img/logo.svg";
        }

        if (sources.Count > 0)
        {
            var apps = await _db.InstalledApps.AsNoTracking().Where(a => sources.Contains(a.Slug)).Select(a => new { a.Slug, a.CatalogId }).ToListAsync(ct);
            foreach (var a in apps)
            {
                if (NotificationRules.IconUrl(catalog.IconOf(a.CatalogId)) is { } url)
                {
                    icons[a.Slug] = url;
                }
            }
        }

        return icons;
    }

    /// <summary>The rows of a person that are not cleared: one, those of a source, those named, or all.</summary>
    private IQueryable<Notification> Mine(long userId, long? id, string? source, IReadOnlyCollection<long>? ids)
    {
        var rows = _db.Notifications.Where(n => n.UserId == userId && (id == null || n.Id == id) && (source == null || n.Source == source));
        if (ids is not null)
        {
            var named = ids.Distinct().Take(MaxList).ToList();
            rows = rows.Where(n => named.Contains(n.Id));
        }

        return rows;
    }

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
