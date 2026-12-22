using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace MatOS.Core.Data;

/// <summary>
/// Puts the database into write-ahead logging (<c>PRAGMA journal_mode = WAL</c>) at every start. EF Core creates a new database that way, but a database of
/// an older MatOS, one copied over by the rename or restored from a copy keeps the rollback journal: there a job's commit waits for every page that reads,
/// and the jobs of both lanes, the requests and the watchers together ran past the busy timeout ("database is locked"). With WAL a reader never holds up a
/// writer; writes still go one at a time and wait for each other through <see cref="SqliteBusyTimeout"/>. The mode is kept in the file, so this changes
/// a database once.
/// </summary>
public static class SqliteJournal
{
    public const string Wal = "wal";

    /// <summary>Switches the database to WAL when it is not; returns the journal mode it has afterwards (null when it is no SQLite database).</summary>
    public static async Task<string?> EnsureWalAsync(DatabaseFacade database, CancellationToken ct = default)
    {
        if (!database.IsSqlite())
        {
            return null;
        }

        var connection = database.GetDbConnection();
        await database.OpenConnectionAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode = WAL;";
            return Convert.ToString(await command.ExecuteScalarAsync(ct))?.ToLowerInvariant();
        }
        finally
        {
            await database.CloseConnectionAsync();
        }
    }
}
