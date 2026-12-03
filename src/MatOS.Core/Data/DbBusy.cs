using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Data;

/// <summary>
/// SQLite takes one write at a time: a write that meets another one at that moment fails with "database is locked" (error 5, busy) or 6 (locked), at once
/// when the two would wait for each other. A small change a person makes (a tap in the notification center) is simply tried again, from the start, with
/// a clean change tracker, a few times.
/// </summary>
public static class DbBusy
{
    /// <summary>How often a change is tried in all.</summary>
    public const int Tries = 4;

    /// <summary>Whether <paramref name="ex"/> is SQLite saying another write holds the database.</summary>
    public static bool IsBusy(Exception ex) => ex switch
    {
        SqliteException { SqliteErrorCode: 5 or 6 } => true,
        DbUpdateException { InnerException: { } inner } => IsBusy(inner),
        _ => false,
    };

    /// <summary>Runs <paramref name="change"/>; while the database is busy it clears the tracker of <paramref name="db"/>, waits a little and runs it again.</summary>
    public static async Task<T> RetryAsync<T>(DbContext db, Func<Task<T>> change, ILogger? log = null, CancellationToken ct = default, int tries = Tries, TimeSpan? pause = null)
    {
        var step = pause ?? TimeSpan.FromMilliseconds(60);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await change();
            }
            catch (Exception ex) when (attempt < tries && IsBusy(ex))
            {
                log?.LogDebug("The database was busy, the change is tried again ({Attempt})", attempt);
                db.ChangeTracker.Clear();
                await Task.Delay(step * attempt, ct);
            }
        }
    }
}
