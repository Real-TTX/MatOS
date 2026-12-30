using System.Net;
using MatOS.Core.Security;
using MatOS.Core.Setup;
using MatOS.Services.Admin;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Cloud;

/// <summary>What became of a sign-up. The page says the same for a new and for a known address (<see cref="Sent"/>).</summary>
public enum SignUpStatus
{
    Sent,
    InvalidEmail,
    WeakPassword,
    TooMany,

    /// <summary>The service cannot send mails (no SMTP host outside Development): nobody could confirm an address.</summary>
    Closed,
}

/// <summary>The outcome of a sign-in: the account, the second step it still needs, or the words for the page.</summary>
public sealed record AccountSignIn(Account? Account, bool NeedsSecondStep, bool Unconfirmed, string? Error);

/// <summary>
/// The Mattiverse accounts (docs/SERVICES.md "Mattiverse accounts"): the sign-up with the confirmation by mail, the sign-in with its second step, the
/// sessions of the portal, a new password, a new e-mail address, and the deletion of an account and its data. As the administrators' accounts
/// (<see cref="AdminAccounts"/>): PBKDF2, a guard against guessing, a session per browser that ends on the server; and in addition only hashes of every
/// token, and the network of a sign-in instead of its address.
/// </summary>
public sealed class CloudAccounts(
    ServicesDbContext db, IPasswordHasher hasher, AccountGuard guard, MailQueue mail, IMailSender sender, ServicesOptions options, IDataProtectionProvider protection,
    CloudAddresses addresses, TimeProvider time, ILogger<CloudAccounts> logger)
{
    public static readonly TimeSpan SessionLifetime = TimeSpan.FromDays(30);

    public static readonly TimeSpan ConfirmFor = TimeSpan.FromHours(24);

    public static readonly TimeSpan ResetFor = TimeSpan.FromHours(1);

    /// <summary>How long the link of an administrator works; shorter than an unconfirmed account is kept.</summary>
    public static readonly TimeSpan InviteFor = TimeSpan.FromDays(3);

    /// <summary>How long the page of the second step waits for the code after the password was right.</summary>
    public static readonly TimeSpan SecondStepFor = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);

    // An unknown address costs one PBKDF2 like a known one, so the time of the answer tells nothing.
    private const string DummyHash = "pbkdf2$sha256$210000$AAAAAAAAAAAAAAAAAAAAAA==$AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA=";

    private IDataProtector Secrets => protection.CreateProtector("MatOS.Services.Cloud.Totp");

    private ITimeLimitedDataProtector Tickets => protection.CreateProtector("MatOS.Services.Cloud.SecondStep").ToTimeLimitedDataProtector();

    private string Base => options.PublicUrl.TrimEnd('/');

    public Task<Account?> FindAsync(long id, CancellationToken ct) => db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct);

    // ------------------------------------------------------------------ sign-up and confirmation

    /// <summary>
    /// Creates an account that waits for its confirmation and sends the link. An address that has a confirmed account gets a mail that says so (the
    /// page tells the visitor the same as for a new one); one that waits still gets the new password and a new link, so the link always confirms the
    /// password chosen last (somebody who signed up with another person's address first gains nothing).
    /// </summary>
    public async Task<SignUpStatus> SignUpAsync(string? email, string? password, IPAddress client, CancellationToken ct)
    {
        if (!await sender.CanSendAsync(ct))
        {
            return SignUpStatus.Closed;
        }

        if (AccountRules.NormalizeEmail(email) is not { } address)
        {
            return SignUpStatus.InvalidEmail;
        }

        if (AccountRules.PasswordProblem(password, address) is not null)
        {
            return SignUpStatus.WeakPassword;
        }

        var limitKey = Networks.LimitKey(client, Instances.Registrar.RegistrationPrefix);
        var now = time.GetUtcNow().UtcDateTime;
        var since = now.AddDays(-1);
        if (await db.SignUps.CountAsync(s => s.Ip == limitKey && s.CreateDate > since, ct) >= options.Accounts.SignUpsPerIpPerDay)
        {
            return SignUpStatus.TooMany;
        }

        db.SignUps.Add(new SignUp { Ip = limitKey, CreateDate = now });
        var old = now.AddDays(-2);
        await db.SignUps.Where(s => s.CreateDate < old).ExecuteDeleteAsync(ct);

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == address, ct);
        if (account is { ConfirmedAt: not null })
        {
            await db.SaveChangesAsync(ct);
            mail.Enqueue(CloudMails.Exists(address, $"{Base}/account/signin", $"{Base}/account/forgot"));
            return SignUpStatus.Sent;
        }

        if (account is null)
        {
            account = new Account { Email = address };
            db.Accounts.Add(account);
        }

        account.PasswordHash = hasher.Hash(password!);
        await db.SaveChangesAsync(ct);
        var token = await IssueAsync(account.Id, AccountTokenPurpose.Confirm, ConfirmFor, null, ct);
        mail.Enqueue(CloudMails.Confirm(address, $"{Base}/account/confirm?token={token}"));
        logger.LogInformation("Sign-up of account {Id}", account.Id);
        return SignUpStatus.Sent;
    }

    /// <summary>Opens the link of the confirmation mail: the account can be used from now on. False when the link is unknown, used or too old.</summary>
    public async Task<Account?> ConfirmAsync(string? token, CancellationToken ct)
    {
        if (await RedeemAsync(token, AccountTokenPurpose.Confirm, ct) is not { } row)
        {
            return null;
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == row.AccountId, ct);
        if (account is null)
        {
            return null;
        }

        account.ConfirmedAt ??= time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        return account;
    }

    /// <summary>Whether a link of the mail is one that can still be used (the page shows its button only then).</summary>
    public async Task<bool> IsValidTokenAsync(string? token, AccountTokenPurpose purpose, CancellationToken ct)
    {
        if (!CloudKeys.LooksLikeToken(token))
        {
            return false;
        }

        var hash = CloudKeys.Hash(token!);
        var now = time.GetUtcNow().UtcDateTime;
        return await db.AccountTokens.AnyAsync(t => t.TokenHash == hash && t.Purpose == purpose && t.UsedAt == null && t.ExpiresAt > now, ct);
    }

    /// <summary>Whether a link sets a password: that of "Forgot your password?" or an administrator's.</summary>
    public async Task<bool> IsPasswordLinkAsync(string? token, CancellationToken ct) =>
        await IsValidTokenAsync(token, AccountTokenPurpose.Reset, ct) || await IsValidTokenAsync(token, AccountTokenPurpose.Invite, ct);

    /// <summary>Sends the confirmation again (the sign-in of an account that waits offers it); quiet for an unknown address.</summary>
    public async Task ResendConfirmationAsync(string? email, CancellationToken ct)
    {
        if (AccountRules.NormalizeEmail(email) is not { } address
            || await db.Accounts.FirstOrDefaultAsync(a => a.Email == address && a.ConfirmedAt == null, ct) is not { } account)
        {
            return;
        }

        var token = await IssueAsync(account.Id, AccountTokenPurpose.Confirm, ConfirmFor, null, ct);
        mail.Enqueue(CloudMails.Confirm(address, $"{Base}/account/confirm?token={token}"));
    }

    /// <summary>
    /// An account without a password for an administrator to pass on, or a new link for one that still waits; null when the address is none or has a
    /// confirmed account (its password is the person's own). The link sets the password and confirms the account (<see cref="ResetAsync"/>).
    /// </summary>
    public async Task<(Account Account, string Link)?> InviteAsync(string? email, CancellationToken ct)
    {
        if (AccountRules.NormalizeEmail(email) is not { } address)
        {
            return null;
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == address, ct);
        if (account is { ConfirmedAt: not null })
        {
            return null;
        }

        if (account is null)
        {
            account = new Account { Email = address };
            db.Accounts.Add(account);
        }

        // A password chosen at a sign-up nobody confirmed is not kept: only the link decides.
        account.PasswordHash = "";
        await db.SaveChangesAsync(ct);
        return (account, $"{Base}/account/reset?token={await IssueAsync(account.Id, AccountTokenPurpose.Invite, InviteFor, null, ct)}");
    }

    // ------------------------------------------------------------------ sign-in

    /// <summary>Checks the password, counted by the guard before it is looked at (as the admin area's sign-in).</summary>
    public async Task<AccountSignIn> SignInAsync(string? email, string? password, IPAddress client, CancellationToken ct)
    {
        var normalized = AdminAccounts.NormalizeEmail(email);
        using var attempt = guard.Begin(normalized, client);
        if (attempt.Refused)
        {
            return new AccountSignIn(null, false, false, Refusal(attempt));
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Email == normalized, ct);
        var valid = hasher.Verify(password ?? "", account?.PasswordHash is { Length: > 0 } hash ? hash : DummyHash);
        if (account is null || !valid)
        {
            attempt.Failed();
            return new AccountSignIn(null, false, false, "The e-mail address or the password is not right.");
        }

        attempt.Succeeded();
        if (account.ConfirmedAt is null)
        {
            return new AccountSignIn(null, false, true, "Please confirm your e-mail address first: open the link of the mail we sent you.");
        }

        if (account.Blocked)
        {
            return new AccountSignIn(null, false, false, "This account is blocked. Write to the operator of the Mattiverse Cloud if you think that is a mistake.");
        }

        if (account.HasSecondStep)
        {
            return new AccountSignIn(account, true, false, null);
        }

        await SignedInAsync(account, ct);
        return new AccountSignIn(account, false, false, null);
    }

    /// <summary>The ticket of the page of the second step: the account and whether to stay signed in, protected and for five minutes.</summary>
    public string SecondStepTicket(Account account, bool remember) =>
        Tickets.Protect($"{account.Id}|{(remember ? 1 : 0)}", SecondStepFor);

    /// <summary>
    /// The code of the second step (or a recovery code) for the ticket; counted by the same guard as the password. The account, or the words of the page.
    /// </summary>
    public async Task<(Account? Account, bool Remember, string? Error)> SecondStepAsync(string? ticket, string? code, IPAddress client, CancellationToken ct)
    {
        string payload;
        try
        {
            payload = Tickets.Unprotect(ticket ?? "");
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return (null, false, "The page was open too long. Please sign in again.");
        }

        var parts = payload.Split('|');
        if (parts.Length != 2 || !long.TryParse(parts[0], out var id) || await db.Accounts.FirstOrDefaultAsync(a => a.Id == id, ct) is not { } account
            || !account.HasSecondStep || account.Blocked)
        {
            return (null, false, "Please sign in again.");
        }

        using var attempt = guard.Begin(account.Email, client);
        if (attempt.Refused)
        {
            return (null, false, Refusal(attempt));
        }

        if (!CheckSecondStep(account, code))
        {
            attempt.Failed();
            return (null, false, "The code is not right. Take the current one of your app, or a recovery code.");
        }

        attempt.Succeeded();
        await SignedInAsync(account, ct);
        return (account, parts[1] == "1", null);
    }

    /// <summary>A code of the app (each step once) or a recovery code (taken out once used); saves the account.</summary>
    private bool CheckSecondStep(Account account, string? code)
    {
        var secret = Secrets.Unprotect(account.TotpSecret!);
        if (Totp.Verify(secret, code, time.GetUtcNow(), account.TotpLastStep ?? long.MinValue) is { } step)
        {
            account.TotpLastStep = step;
            return true;
        }

        var typed = code ?? "";
        if (typed.Count(char.IsAsciiLetterOrDigit) != 12)
        {
            return false;
        }

        var hash = Totp.HashRecoveryCode(typed);
        var codes = (account.RecoveryCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();
        var match = codes.FirstOrDefault(c => CloudKeys.SameHash(c, hash));
        if (match is null)
        {
            return false;
        }

        codes.Remove(match);
        account.RecoveryCodes = string.Join(',', codes);
        return true;
    }

    private async Task SignedInAsync(Account account, CancellationToken ct)
    {
        account.LastSignIn = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ sessions

    /// <summary>A session for this browser; the token goes into the cookie, its hash into the table.</summary>
    public async Task<string> StartSessionAsync(Account account, string? userAgent, IPAddress client, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await db.AccountSessions.Where(s => s.AccountId == account.Id && s.ExpiresAt < now).ExecuteDeleteAsync(ct);
        var token = CloudKeys.Token();
        db.AccountSessions.Add(new AccountSession
        {
            TokenHash = CloudKeys.Hash(token),
            AccountId = account.Id,
            ExpiresAt = now + SessionLifetime,
            LastSeenAt = now,
            UserAgent = Cut(userAgent, 512),
            Network = CloudKeys.NetworkOf(client),
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    /// <summary>The session of a cookie with its account, or null (unknown, ended, expired, the account blocked or deleted).</summary>
    public async Task<AccountSession?> ValidateAsync(string? token, CancellationToken ct)
    {
        if (!CloudKeys.LooksLikeToken(token))
        {
            return null;
        }

        var hash = CloudKeys.Hash(token!);
        var session = await db.AccountSessions.Include(s => s.Account).FirstOrDefaultAsync(s => s.TokenHash == hash, ct);
        var now = time.GetUtcNow().UtcDateTime;
        if (session?.Account is null || session.ExpiresAt <= now || session.Account.Blocked || session.Account.ConfirmedAt is null)
        {
            return null;
        }

        if (now - session.LastSeenAt > TouchEvery)
        {
            session.LastSeenAt = now;
            session.ExpiresAt = now + SessionLifetime;
            await db.SaveChangesAsync(ct);
        }

        return session;
    }

    public async Task EndSessionAsync(string? token, CancellationToken ct)
    {
        if (CloudKeys.LooksLikeToken(token))
        {
            var hash = CloudKeys.Hash(token!);
            await db.AccountSessions.Where(s => s.TokenHash == hash).ExecuteDeleteAsync(ct);
        }
    }

    public Task<List<AccountSession>> SessionsAsync(long accountId, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        return db.AccountSessions.AsNoTracking().Where(s => s.AccountId == accountId && s.ExpiresAt > now).OrderByDescending(s => s.LastSeenAt).ToListAsync(ct);
    }

    /// <summary>Ends one session of the account (the list of the portal); false when it is not one of its own.</summary>
    public async Task<bool> EndSessionAsync(long accountId, long sessionId, CancellationToken ct) =>
        await db.AccountSessions.Where(s => s.AccountId == accountId && s.Id == sessionId).ExecuteDeleteAsync(ct) > 0;

    /// <summary>Ends every session of the account but the one of <paramref name="keepToken"/>.</summary>
    public async Task<int> EndOtherSessionsAsync(long accountId, string? keepToken, CancellationToken ct)
    {
        var keep = CloudKeys.LooksLikeToken(keepToken) ? CloudKeys.Hash(keepToken!) : "";
        return await db.AccountSessions.Where(s => s.AccountId == accountId && s.TokenHash != keep).ExecuteDeleteAsync(ct);
    }

    // ------------------------------------------------------------------ the password and the address

    /// <summary>Sends the link of a new password to a confirmed account that is not blocked; quiet otherwise (the page says the same either way).</summary>
    public async Task ForgotAsync(string? email, CancellationToken ct)
    {
        if (AccountRules.NormalizeEmail(email) is not { } address
            || await db.Accounts.FirstOrDefaultAsync(a => a.Email == address, ct) is not { ConfirmedAt: not null, Blocked: false } account)
        {
            return;
        }

        var token = await IssueAsync(account.Id, AccountTokenPurpose.Reset, ResetFor, null, ct);
        mail.Enqueue(CloudMails.Reset(address, $"{Base}/account/reset?token={token}"));
    }

    /// <summary>The new password of the link; every session ends. The words of a problem, or null when it worked.</summary>
    public async Task<string?> ResetAsync(string? token, string? password, CancellationToken ct)
    {
        if (!await IsPasswordLinkAsync(token, ct))
        {
            return "This link cannot be used any more. Ask for a new one.";
        }

        var hash = CloudKeys.Hash(token!);
        var row = await db.AccountTokens.FirstAsync(t => t.TokenHash == hash, ct);
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == row.AccountId, ct);
        if (account is null)
        {
            return "This link cannot be used any more. Ask for a new one.";
        }

        if (AccountRules.PasswordProblem(password, account.Email) is { } problem)
        {
            return problem;
        }

        row.UsedAt = time.GetUtcNow().UtcDateTime;
        account.PasswordHash = hasher.Hash(password!);
        if (row.Purpose == AccountTokenPurpose.Invite)
        {
            account.ConfirmedAt ??= row.UsedAt;
        }

        await db.SaveChangesAsync(ct);
        await EndOtherSessionsAsync(account.Id, null, ct);
        return null;
    }

    /// <summary>The current password of a signed-in account, counted by the guard (a stolen cookie cannot guess faster than the sign-in).</summary>
    public string? CheckPassword(Account account, string? password, IPAddress client)
    {
        using var attempt = guard.Begin(account.Email, client);
        if (attempt.Refused)
        {
            return Refusal(attempt);
        }

        if (!hasher.Verify(password ?? "", account.PasswordHash))
        {
            attempt.Failed();
            return "The current password is not right.";
        }

        attempt.Succeeded();
        return null;
    }

    public async Task<string?> ChangePasswordAsync(Account account, string? current, string? password, string? keepToken, IPAddress client, CancellationToken ct)
    {
        if (CheckPassword(account, current, client) is { } wrong)
        {
            return wrong;
        }

        if (AccountRules.PasswordProblem(password, account.Email) is { } problem)
        {
            return problem;
        }

        account.PasswordHash = hasher.Hash(password!);
        await db.SaveChangesAsync(ct);
        await EndOtherSessionsAsync(account.Id, keepToken, ct);
        return null;
    }

    /// <summary>Sends the link that makes <paramref name="email"/> the account's address; the old one stays until it is opened.</summary>
    public async Task<string?> ChangeEmailAsync(Account account, string? password, string? email, IPAddress client, CancellationToken ct)
    {
        if (CheckPassword(account, password, client) is { } wrong)
        {
            return wrong;
        }

        if (AccountRules.NormalizeEmail(email) is not { } address)
        {
            return "Please enter a valid e-mail address.";
        }

        if (address == account.Email)
        {
            return "This is the address of your account already.";
        }

        if (!await sender.CanSendAsync(ct))
        {
            return "The Mattiverse Cloud cannot send mails: its mail is not set up yet. Please try again later.";
        }

        // A taken address gets no mail, and the page says the same: nobody learns which addresses have an account.
        if (!await db.Accounts.AnyAsync(a => a.Email == address, ct))
        {
            var token = await IssueAsync(account.Id, AccountTokenPurpose.Email, ConfirmFor, address, ct);
            mail.Enqueue(CloudMails.Email(address, $"{Base}/account/email?token={token}"));
        }

        return null;
    }

    /// <summary>Opens the link of a new address: it is the account's from now on. Null when the link cannot be used (or the address was taken meanwhile).</summary>
    public async Task<Account?> ConfirmEmailAsync(string? token, CancellationToken ct)
    {
        if (await RedeemAsync(token, AccountTokenPurpose.Email, ct) is not { Value: { } address } row
            || await db.Accounts.FirstOrDefaultAsync(a => a.Id == row.AccountId, ct) is not { } account
            || await db.Accounts.AnyAsync(a => a.Email == address, ct))
        {
            return null;
        }

        account.Email = address;
        await db.SaveChangesAsync(ct);
        return account;
    }

    // ------------------------------------------------------------------ the second step

    /// <summary>A new secret for the page that turns the second step on, protected so it can travel in the form until the first code confirms it.</summary>
    public (string Secret, string Protected) NewSecondStep()
    {
        var secret = Totp.NewSecret();
        return (secret, Tickets.Protect(secret, TimeSpan.FromMinutes(15)));
    }

    public string? UnprotectPending(string? pending)
    {
        try
        {
            return Tickets.Unprotect(pending ?? "");
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return null;
        }
    }

    /// <summary>Turns the second step on when <paramref name="code"/> is right for the secret; returns the recovery codes (shown once), or null.</summary>
    public async Task<List<string>?> EnableSecondStepAsync(Account account, string secret, string? code, CancellationToken ct)
    {
        if (Totp.Verify(secret, code, time.GetUtcNow()) is not { } step)
        {
            return null;
        }

        var codes = Totp.NewRecoveryCodes();
        account.TotpSecret = Secrets.Protect(secret);
        account.TotpLastStep = step;
        account.RecoveryCodes = string.Join(',', codes.Select(Totp.HashRecoveryCode));
        await db.SaveChangesAsync(ct);
        return codes;
    }

    public async Task<string?> DisableSecondStepAsync(Account account, string? password, IPAddress client, CancellationToken ct)
    {
        if (CheckPassword(account, password, client) is { } wrong)
        {
            return wrong;
        }

        account.TotpSecret = null;
        account.TotpLastStep = null;
        account.RecoveryCodes = null;
        await db.SaveChangesAsync(ct);
        return null;
    }

    public int RecoveryCodesLeft(Account account) => (account.RecoveryCodes ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Length;

    public async Task SetThemeAsync(Account account, string theme, CancellationToken ct)
    {
        account.Theme = theme;
        await db.SaveChangesAsync(ct);
    }

    // ------------------------------------------------------------------ deletion

    /// <summary>Deletes the account after its password: <see cref="DeleteAsync(Account, CancellationToken)"/>.</summary>
    public async Task<string?> DeleteAsync(Account account, string? password, IPAddress client, CancellationToken ct)
    {
        if (CheckPassword(account, password, client) is { } wrong)
        {
            return wrong;
        }

        var email = account.Email;
        await DeleteAsync(account, ct);
        mail.Enqueue(CloudMails.Deleted(email));
        return null;
    }

    /// <summary>
    /// Deletes an account and its data: its names are given back (a blocked one stays blocked, without its account), its installations, sessions and
    /// tokens go, and the row keeps no address and no password (soft delete, as every table of the service).
    /// </summary>
    public async Task DeleteAsync(Account account, CancellationToken ct)
    {
        await addresses.ReleaseAllAsync(account, ct);
        await db.Installations.IgnoreQueryFilters().Where(i => i.AccountId == account.Id).ExecuteDeleteAsync(ct);
        await db.AccountSessions.IgnoreQueryFilters().Where(s => s.AccountId == account.Id).ExecuteDeleteAsync(ct);
        await db.AccountTokens.IgnoreQueryFilters().Where(t => t.AccountId == account.Id).ExecuteDeleteAsync(ct);
        await db.DeviceLinks.IgnoreQueryFilters().Where(d => d.AccountId == account.Id).ExecuteDeleteAsync(ct);

        // The rows removed above may be tracked still (the session of this very request): forgotten, so the soft delete of the account does not
        // cascade into rows that are gone.
        foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity is AccountSession or Installation or AccountToken or DeviceLink).ToList())
        {
            entry.State = EntityState.Detached;
        }

        account.Sessions.Clear();
        account.Installations.Clear();
        account.Email = $"deleted-{account.Id}";
        account.PasswordHash = "";
        account.TotpSecret = null;
        account.RecoveryCodes = null;
        account.BlockedReason = null;
        db.Accounts.Remove(account);
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Account {Id} was deleted", account.Id);
    }

    // ------------------------------------------------------------------ the links of the mails

    /// <summary>A new link of <paramref name="purpose"/>; the earlier ones of the same purpose stop working.</summary>
    private async Task<string> IssueAsync(long accountId, AccountTokenPurpose purpose, TimeSpan valid, string? value, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        await db.AccountTokens.Where(t => t.AccountId == accountId && t.Purpose == purpose && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        var token = CloudKeys.Token();
        db.AccountTokens.Add(new AccountToken
        {
            AccountId = accountId,
            Purpose = purpose,
            TokenHash = CloudKeys.Hash(token),
            ExpiresAt = now + valid,
            Value = value,
        });
        await db.SaveChangesAsync(ct);
        return token;
    }

    private async Task<AccountToken?> RedeemAsync(string? token, AccountTokenPurpose purpose, CancellationToken ct)
    {
        if (!CloudKeys.LooksLikeToken(token))
        {
            return null;
        }

        var hash = CloudKeys.Hash(token!);
        var now = time.GetUtcNow().UtcDateTime;
        var row = await db.AccountTokens.FirstOrDefaultAsync(t => t.TokenHash == hash && t.Purpose == purpose && t.UsedAt == null && t.ExpiresAt > now, ct);
        if (row is null)
        {
            return null;
        }

        row.UsedAt = now;
        await db.SaveChangesAsync(ct);
        return row;
    }

    private string Refusal(AdminAttempt attempt)
    {
        if (attempt.Until is not { } until)
        {
            return "Too many wrong passwords. Please try again in a minute.";
        }

        var minutes = Math.Max(1, (int)Math.Ceiling((until - time.GetUtcNow()).TotalMinutes));
        return $"Too many wrong tries for this address. Please try again in {(minutes == 1 ? "a minute" : $"{minutes} minutes")}.";
    }

    private static string? Cut(string? value, int length) => value is { Length: > 0 } && value.Length > length ? value[..length] : value;
}
