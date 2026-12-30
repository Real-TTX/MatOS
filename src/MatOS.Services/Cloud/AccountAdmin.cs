using MatOS.Services.Admin;
using MatOS.Services.Data;
using MatOS.Services.Instances;
using MatOS.Services.Tunnel;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Cloud;

/// <summary>The pages of the portal that are open before the sign-in, and those that take a password or send a mail (the tight rate limit).</summary>
public static class PortalPages
{
    public static readonly IReadOnlySet<string> Anonymous = new HashSet<string>(StringComparer.Ordinal)
    {
        "SignIn", "SignUp", "Confirm", "Forgot", "Reset", "Email",
    };

    public static readonly IReadOnlySet<string> Guarded = new HashSet<string>(StringComparer.Ordinal)
    {
        "SignIn", "SignUp", "Forgot", "Reset",
    };
}

/// <summary>
/// What an administrator does to a Mattiverse account (docs/SERVICES.md "The admin area"): block and unblock it (with its names: a block of the
/// account blocks every name it holds, and unblocking gives back only those blocks), its limit of addresses, a confirmation by hand (a person whose mail
/// does not arrive), and the deletion. Each is an <see cref="AdminAction"/>.
/// </summary>
public sealed class AccountAdmin(
    ServicesDbContext db, CloudAccounts accounts, InstanceDirectory directory, TunnelRegistry registry, TimeProvider time, ILogger<AccountAdmin> logger)
{
    /// <summary>Makes the link for a new account (or one that still waits); the link, or why there is none.</summary>
    public async Task<(string? Link, string? Problem)> InviteAsync(string email, string by, CancellationToken ct)
    {
        if (await accounts.InviteAsync(email, ct) is not { } invited)
        {
            return (null, "This is no usable address, or it has a confirmed account already.");
        }

        await AuditAsync(by, AdminActions.InviteAccount, invited.Account, null, ct);
        logger.LogInformation("Account {Id} got a link to set its password from {By}", invited.Account.Id, by);
        return (invited.Link, null);
    }

    public async Task BlockAsync(Account account, string reason, string by, CancellationToken ct)
    {
        reason = reason.Trim();
        var now = time.GetUtcNow().UtcDateTime;
        account.Blocked = true;
        account.BlockedReason = reason.Length > InstanceAdmin.MaxReasonLength ? reason[..InstanceAdmin.MaxReasonLength] : reason;
        account.BlockedAt = now;
        var names = await db.Instances.Where(i => i.AccountId == account.Id && !i.Blocked).ToListAsync(ct);
        foreach (var instance in names)
        {
            instance.Blocked = true;
            instance.BlockedByAccount = true;
            instance.BlockedReason = "The account is blocked: " + account.BlockedReason;
            instance.BlockedReason = instance.BlockedReason.Length > InstanceAdmin.MaxReasonLength ? instance.BlockedReason[..InstanceAdmin.MaxReasonLength] : instance.BlockedReason;
            instance.BlockedAt = now;
        }

        await db.AccountSessions.Where(s => s.AccountId == account.Id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        foreach (var instance in names)
        {
            await directory.RefreshAsync(instance.Name, ct);
            await registry.CloseAsync(instance.Name, TunnelCloseReason.Blocked);
            registry.EndStreams(instance.Name);
        }

        await AuditAsync(by, AdminActions.BlockAccount, account, account.BlockedReason, ct);
        logger.LogWarning("Account {Id} was blocked by {By}: {Reason}", account.Id, by, account.BlockedReason);
    }

    public async Task UnblockAsync(Account account, string by, CancellationToken ct)
    {
        account.Blocked = false;
        account.BlockedReason = null;
        account.BlockedAt = null;
        var names = await db.Instances.Where(i => i.AccountId == account.Id && i.BlockedByAccount).ToListAsync(ct);
        foreach (var instance in names)
        {
            instance.Blocked = false;
            instance.BlockedByAccount = false;
            instance.BlockedReason = null;
            instance.BlockedAt = null;
        }

        await db.SaveChangesAsync(ct);
        foreach (var instance in names)
        {
            await directory.RefreshAsync(instance.Name, ct);
        }

        await AuditAsync(by, AdminActions.UnblockAccount, account, null, ct);
    }

    /// <summary>The limit of addresses of the account; null is the default of the service.</summary>
    public async Task SetLimitAsync(Account account, int? limit, string by, CancellationToken ct)
    {
        account.AddressLimit = limit;
        await db.SaveChangesAsync(ct);
        await AuditAsync(by, AdminActions.AccountLimit, account, limit?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "default", ct);
    }

    public async Task ConfirmAsync(Account account, string by, CancellationToken ct)
    {
        account.ConfirmedAt ??= time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await AuditAsync(by, AdminActions.ConfirmAccount, account, null, ct);
    }

    public async Task DeleteAsync(Account account, string by, CancellationToken ct)
    {

        var id = account.Id;
        await accounts.DeleteAsync(account, ct);
        db.AdminActions.Add(new AdminAction { UserEmail = by, Action = AdminActions.DeleteAccount, InstanceName = "", AccountId = id });
        await db.SaveChangesAsync(ct);
    }

    public Task<List<AdminAction>> HistoryAsync(long accountId, CancellationToken ct) =>
        db.AdminActions.AsNoTracking().Where(a => a.AccountId == accountId).OrderByDescending(a => a.CreateDate).ThenByDescending(a => a.Id).Take(50).ToListAsync(ct);

    private async Task AuditAsync(string by, string action, Account account, string? detail, CancellationToken ct)
    {
        db.AdminActions.Add(new AdminAction { UserEmail = by, Action = action, InstanceName = "", AccountId = account.Id, Detail = detail });
        await db.SaveChangesAsync(ct);
    }
}
