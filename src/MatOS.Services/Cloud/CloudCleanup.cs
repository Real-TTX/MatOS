using MatOS.Services.Configuration;
using MatOS.Services.Data;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Cloud;

/// <summary>
/// Keeps only what is needed (docs/SERVICES.md "What is stored"): every hour an account that was never confirmed goes after
/// <see cref="AccountOptions.UnconfirmedDays"/>, and ended sessions, used or old links of the mails and links of MatOS that ran out a day ago are removed
/// for real.
/// </summary>
public sealed class CloudCleanup(IServiceScopeFactory scopes, ServicesOptions options, TimeProvider time, ILogger<CloudCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), time);
        do
        {
            try
            {
                await RunAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The cleanup of the accounts failed; it runs again in an hour");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task RunAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
        var accounts = scope.ServiceProvider.GetRequiredService<CloudAccounts>();
        var now = time.GetUtcNow().UtcDateTime;
        var dayAgo = now.AddDays(-1);

        var unconfirmedBefore = now.AddDays(-options.Accounts.UnconfirmedDays);
        foreach (var account in await db.Accounts.Where(a => a.ConfirmedAt == null && a.CreateDate < unconfirmedBefore).ToListAsync(ct))
        {
            await accounts.DeleteAsync(account, ct);
        }

        await db.AccountSessions.IgnoreQueryFilters().Where(s => s.ExpiresAt < now).ExecuteDeleteAsync(ct);
        await db.AccountTokens.IgnoreQueryFilters().Where(t => t.ExpiresAt < dayAgo || (t.UsedAt != null && t.UsedAt < dayAgo)).ExecuteDeleteAsync(ct);
        await db.DeviceLinks.IgnoreQueryFilters().Where(d => d.ExpiresAt < dayAgo).ExecuteDeleteAsync(ct);
    }
}
