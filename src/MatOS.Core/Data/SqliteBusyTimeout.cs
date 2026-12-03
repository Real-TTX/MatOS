using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace MatOS.Core.Data;

/// <summary>
/// Gives every connection to the database a busy timeout (<c>PRAGMA busy_timeout</c>), so a write waits while another connection reads instead of failing
/// with "database is locked". Jobs and requests use the database at the same time: the App Builder's answer job writes the moment it starts, while the page
/// the person was sent to is read. EF Core writes an update as <c>UPDATE ... RETURNING</c>; its commit needs the database for itself and happens after
/// the rows came back, where Microsoft.Data.Sqlite does not try again (it only repeats a step that was busy), so without the timeout a reader in that moment
/// failed the job at once.
/// </summary>
public sealed class SqliteBusyTimeout : DbConnectionInterceptor
{
    /// <summary>How long a connection waits for another to let go of the database.</summary>
    public const int Milliseconds = 10_000;

    public static readonly SqliteBusyTimeout Instance = new();

    private SqliteBusyTimeout()
    {
    }

    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData)
    {
        if (connection is SqliteConnection)
        {
            using var command = connection.CreateCommand();
            command.CommandText = Pragma;
            command.ExecuteNonQuery();
        }
    }

    public override async Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (connection is SqliteConnection)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = Pragma;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static readonly string Pragma = $"PRAGMA busy_timeout = {Milliseconds};";
}
