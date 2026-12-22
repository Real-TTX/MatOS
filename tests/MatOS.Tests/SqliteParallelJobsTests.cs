using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Tests;

/// <summary>
/// Jobs of both lanes write at the same time while pages read ("database is locked" with parallel jobs): a database of an older MatOS with the rollback
/// journal is switched to WAL at the start (<see cref="SqliteJournal"/>), after which many writers at once all get through, one after the other, and none
/// waits for a reader that holds its transaction open.
/// </summary>
public class SqliteParallelJobsTests
{
    private const int Jobs = 8;
    private const int Steps = 15;

    [Fact]
    public async Task An_older_database_is_switched_to_WAL_once()
    {
        await WithDatabaseAsync(async options =>
        {
            await using var db = new MatOSDbContext(options, new SystemCurrentUserAccessor());
            Assert.Equal("delete", await JournalModeAsync(db));

            Assert.Equal(SqliteJournal.Wal, await SqliteJournal.EnsureWalAsync(db.Database));
            Assert.Equal(SqliteJournal.Wal, await SqliteJournal.EnsureWalAsync(db.Database));
            Assert.Equal(SqliteJournal.Wal, await JournalModeAsync(db));
        });
    }

    [Fact]
    public async Task Parallel_jobs_write_while_a_page_reads_without_database_is_locked()
    {
        await WithDatabaseAsync(async (options, file) =>
        {
            await using (var setup = new MatOSDbContext(options, new SystemCurrentUserAccessor()))
            {
                await SqliteJournal.EnsureWalAsync(setup.Database);
            }

            // A page reads in a transaction and holds it open the whole time; with the rollback journal every commit below would wait for it until the busy timeout.
            await using var reader = new SqliteConnection("Data Source=" + file + ";Pooling=False");
            await reader.OpenAsync();
            // Deferred: it holds only the read, like a page (BEGIN IMMEDIATE would take the write lock).
            await using var read = reader.BeginTransaction(deferred: true);
            await using (var select = reader.CreateCommand())
            {
                select.Transaction = read;
                select.CommandText = "SELECT count(*) FROM \"Job\"";
                Assert.Equal(1L, Convert.ToInt64(await select.ExecuteScalarAsync()));
            }

            using var start = new SemaphoreSlim(0, Jobs);
            var jobs = Enumerable.Range(0, Jobs).Select(n => Task.Run(async () =>
            {
                await start.WaitAsync();
                await using var db = new MatOSDbContext(options, new SystemCurrentUserAccessor());
                var job = new Job { Kind = JobKind.Install, Title = "job " + n, Status = JobStatus.Running };
                db.Jobs.Add(job);
                await db.SaveChangesAsync();
                for (var step = 1; step <= Steps; step++)
                {
                    // As a job: its log written in place (ExecuteUpdate) and its row changed through the tracker (UPDATE ... RETURNING).
                    var line = $"step {step}\n";
                    await db.Jobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Log, j => j.Log + line));
                    job.Title = $"job {n} step {step}";
                    await db.SaveChangesAsync();
                }

                await db.Jobs.Where(j => j.Id == job.Id).ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, JobStatus.Succeeded));
            })).ToArray();

            start.Release(Jobs);
            var all = Task.WhenAll(jobs);
            try
            {
                // Every job ends while the reader still holds its transaction: with the rollback journal a commit would wait for it and fail after the busy timeout.
                await all.WaitAsync(TimeSpan.FromMinutes(2));
            }
            finally
            {
                await read.CommitAsync();
                await Task.WhenAny(all, Task.Delay(TimeSpan.FromSeconds(SqliteBusyTimeout.Milliseconds / 1000 + 5)));
            }

            await using var check = new MatOSDbContext(options, new SystemCurrentUserAccessor());
            var written = await check.Jobs.Where(j => j.Title != "before").ToListAsync();
            Assert.Equal(Jobs, written.Count);
            Assert.All(written, j =>
            {
                Assert.Equal(JobStatus.Succeeded, j.Status);
                Assert.EndsWith($"step {Steps}", j.Title);
                Assert.Equal(Steps, j.Log.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);
            });
        });
    }

    private static Task WithDatabaseAsync(Func<DbContextOptions<MatOSDbContext>, Task> test) => WithDatabaseAsync((options, _) => test(options));

    /// <summary>A database of an older MatOS: migrated, then with the rollback journal, one job in it.</summary>
    private static async Task WithDatabaseAsync(Func<DbContextOptions<MatOSDbContext>, string, Task> test)
    {
        var file = Path.Combine(Path.GetTempPath(), "matos-parallel-" + Guid.NewGuid().ToString("N") + ".db");
        var options = new DbContextOptionsBuilder<MatOSDbContext>().UseSqlite("Data Source=" + file).Options;
        try
        {
            await using (var setup = new MatOSDbContext(options, new SystemCurrentUserAccessor()))
            {
                await setup.Database.MigrateAsync();
                await setup.Database.ExecuteSqlRawAsync("PRAGMA journal_mode = DELETE;");
                setup.Jobs.Add(new Job { Kind = JobKind.Install, Title = "before" });
                await setup.SaveChangesAsync();
            }

            await test(options, file);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var path in new[] { file, file + "-wal", file + "-shm" })
            {
                File.Delete(path);
            }
        }
    }

    private static async Task<string> JournalModeAsync(MatOSDbContext db)
    {
        var connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode;";
            return Convert.ToString(await command.ExecuteScalarAsync())!.ToLowerInvariant();
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
