using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Users;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// Removes a migration lock left behind by a stopped process, applies EF Core migrations, puts the database into WAL (<see cref="SqliteJournal"/>) and seeds the first administrator on an empty database
/// (headless setups only).
/// </summary>
public static class DbBootstrapper
{
    public static async Task InitializeAsync(IServiceProvider services, ILogger logger)
    {
        using var scope = services.CreateScope();
        var provider = scope.ServiceProvider;

        var db = provider.GetRequiredService<MatOSDbContext>();
        if (await MigrationLock.ReleaseStaleAsync(db.Database))
        {
            logger.LogWarning("Removed a migration lock left behind by a process that was stopped while it migrated the database.");
        }

        await db.Database.MigrateAsync();

        // Jobs, requests and watchers use the database at the same time: in WAL a reader never holds up a write (an older database had the rollback journal).
        var journal = await SqliteJournal.EnsureWalAsync(db.Database);
        if (journal is not null && journal != SqliteJournal.Wal)
        {
            logger.LogWarning("The database could not be switched to write-ahead logging; its journal mode is {JournalMode}.", journal);
        }

        var users = provider.GetRequiredService<UserService>();
        var options = provider.GetRequiredService<IOptions<MatOSOptions>>().Value;
        var environment = provider.GetRequiredService<IHostEnvironment>();

        // Seed the initial administrator only on a fresh database AND only when explicitly enabled
        // (headless/automated deployments). Otherwise the first-run setup page creates the admin.
        if (options.Admin.Seed && await users.CountAsync() == 0)
        {
            var admin = options.Admin;
            await users.CreateAsync(admin.Username, admin.DisplayName, admin.Password, UserRole.Admin, mustChangePassword: true);
            logger.LogWarning(
                "Seeded initial administrator '{Username}'. The initial password must be changed on first login.",
                admin.Username);
        }

        // Local/dev only (never in Production): a ready-to-use test account so testing never touches
        // the real admin. Automatic, no configuration flag needed. It is the test account of every Mat app.
        if (environment.IsDevelopment() && !await users.UsernameExistsAsync(TestAccount.Username))
        {
            var test = await users.CreateAsync(TestAccount.Username, "Admin", TestAccount.Password, UserRole.Admin, mustChangePassword: false);

            // The checks in the browser (tests/e2e) click on the home screen: the tour would stand in their way. /?tour=1 shows it to them anyway.
            await users.MarkTourSeenAsync(test.Id);
            logger.LogWarning("Seeded local test account '{Username}' / '{Password}' (Development only).", TestAccount.Username, TestAccount.Password);
        }
    }

    /// <summary>The test account of the development stack – the same in every Mat app.</summary>
    internal static class TestAccount
    {
        public const string Username = "admin@example.com";
        public const string Password = "Start12345";
    }
}
