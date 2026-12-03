using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Tests;

/// <summary>
/// A job writes while a request reads (the App Builder's answer job starts while the page it redirected to is read): the write waits for the reader instead of
/// failing with "database is locked". EF Core writes an update as UPDATE ... RETURNING, whose commit is not retried by Microsoft.Data.Sqlite, so the
/// connection's own busy timeout (<see cref="SqliteBusyTimeout"/>) has to wait.
/// </summary>
public class SqliteBusyTimeoutTests
{
    [Fact]
    public async Task A_write_waits_for_a_reader_instead_of_failing()
    {
        var file = Path.Combine(Path.GetTempPath(), "matos-busy-" + Guid.NewGuid().ToString("N") + ".db");
        var options = new DbContextOptionsBuilder<MatOSDbContext>().UseSqlite("Data Source=" + file).Options;
        try
        {
            await using (var setup = new MatOSDbContext(options, new SystemCurrentUserAccessor()))
            {
                await setup.Database.MigrateAsync();
                // The journal of a database of an older MatOS (a new one is written ahead, where a reader does not hold up a writer).
                await setup.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = DELETE;");
                setup.Jobs.Add(new Job { Kind = JobKind.Install, Title = "before" });
                await setup.SaveChangesAsync();
            }

            // Another connection reads in a transaction: it holds the shared lock until it ends, a moment later.
            await using var reader = new SqliteConnection("Data Source=" + file + ";Pooling=False");
            await reader.OpenAsync();
            var read = reader.BeginTransaction(deferred: true);
            await using (var select = reader.CreateCommand())
            {
                select.Transaction = read;
                select.CommandText = "SELECT count(*) FROM \"Job\"";
                Assert.Equal(1L, Convert.ToInt64(await select.ExecuteScalarAsync()));
            }

            var ends = Task.Run(async () =>
            {
                await Task.Delay(400);
                read.Commit();
                read.Dispose();
            });

            await using (var writer = new MatOSDbContext(options, new SystemCurrentUserAccessor()))
            {
                var job = await writer.Jobs.SingleAsync();
                job.Title = "after";
                await writer.SaveChangesAsync();
            }

            await ends;
            await using var check = new MatOSDbContext(options, new SystemCurrentUserAccessor());
            Assert.Equal("after", (await check.Jobs.SingleAsync()).Title);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }
}
