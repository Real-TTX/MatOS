using System.Net;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Cloud;

/// <summary>A link that was just started: what MatOS keeps (the device code) and what it shows (the user code and where to enter it).</summary>
public sealed record LinkStart(string DeviceCode, string UserCode, DateTime ExpiresAt);

/// <summary>What a poll of MatOS found: the state, and once approved the key of the new installation (this once).</summary>
public sealed record LinkPoll(string State, string? Key = null, Installation? Installation = null, string? Email = null);

/// <summary>
/// Linking a MatOS to an account without MatOS ever seeing the password (docs/SERVICES.md "Linking a MatOS"): the device flow of RFC 8628. MatOS asks
/// for a link and gets a device code (its secret) and a user code (for the person); the person opens <c>/link</c>, signs in or creates an account, sees
/// the code, the name and the network of the MatOS, and approves; MatOS polls with its device code and gets the key of its installation.
/// </summary>
public sealed class DeviceLinks(ServicesDbContext db, ServicesOptions options, TimeProvider time, ILogger<DeviceLinks> logger)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    /// <summary>How often MatOS may ask (seconds); faster is <c>slow-down</c>.</summary>
    public const int Interval = 5;

    /// <summary>Links that wait at once per network (an IPv4 /24, an IPv6 /48): more is <c>too-many-links</c>.</summary>
    public const int PendingPerNetwork = 10;

    public const int MaxLabelLength = 64;

    public async Task<CloudResult<LinkStart>> StartAsync(string? label, string? version, IPAddress client, CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var network = CloudKeys.NetworkOf(client);
        if (await db.DeviceLinks.CountAsync(d => d.Network == network && d.State == DeviceLinkState.Pending && d.ExpiresAt > now, ct) >= PendingPerNetwork)
        {
            return CloudResult<LinkStart>.Fail("too-many-links");
        }

        var deviceCode = CloudKeys.Token();
        var userCode = CloudKeys.UserCode();
        var link = new DeviceLink
        {
            DeviceCodeHash = CloudKeys.Hash(deviceCode),
            UserCodeHash = CloudKeys.Hash(userCode),
            Label = CleanLabel(label) ?? "MatOS",
            Version = Cut(version?.Trim(), 64),
            Network = network,
            ExpiresAt = now + Lifetime,
            State = DeviceLinkState.Pending,
        };
        db.DeviceLinks.Add(link);
        await db.SaveChangesAsync(ct);
        return CloudResult<LinkStart>.Of(new LinkStart(deviceCode, userCode, link.ExpiresAt));
    }

    /// <summary>The link that waits for the code a person typed or opened; null when none does (unknown, ran out, decided).</summary>
    public async Task<DeviceLink?> PendingAsync(string? userCode, CancellationToken ct)
    {
        if (CloudKeys.NormalizeUserCode(userCode) is not { } code)
        {
            return null;
        }

        var hash = CloudKeys.Hash(code);
        var now = time.GetUtcNow().UtcDateTime;
        return await db.DeviceLinks.FirstOrDefaultAsync(d => d.UserCodeHash == hash && d.State == DeviceLinkState.Pending && d.ExpiresAt > now, ct);
    }

    /// <summary>The person approves: the next poll creates the installation. Refused when the account has linked as many as it may.</summary>
    public async Task<string?> ApproveAsync(DeviceLink link, Account account, string? label, CancellationToken ct)
    {
        if (account.Blocked || account.ConfirmedAt is null)
        {
            return "blocked";
        }

        if (await db.Installations.CountAsync(i => i.AccountId == account.Id, ct) >= options.Accounts.InstallationsPerAccount)
        {
            return "installation-limit";
        }

        link.State = DeviceLinkState.Approved;
        link.AccountId = account.Id;
        link.Label = CleanLabel(label) ?? link.Label;
        await db.SaveChangesAsync(ct);
        return null;
    }

    public async Task DenyAsync(DeviceLink link, CancellationToken ct)
    {
        link.State = DeviceLinkState.Denied;
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// MatOS asks with its device code: <c>authorization-pending</c>, <c>slow-down</c>, <c>expired</c>, <c>denied</c>, or <c>linked</c> with the key of
    /// the new installation (once: the link is done after it, and a second poll is <c>expired</c>).
    /// </summary>
    public async Task<LinkPoll> PollAsync(string? deviceCode, CancellationToken ct)
    {
        if (!CloudKeys.LooksLikeToken(deviceCode))
        {
            return new LinkPoll("invalid");
        }

        var hash = CloudKeys.Hash(deviceCode!);
        var link = await db.DeviceLinks.FirstOrDefaultAsync(d => d.DeviceCodeHash == hash, ct);
        var now = time.GetUtcNow().UtcDateTime;
        if (link is null)
        {
            return new LinkPoll("invalid");
        }

        if (link.State == DeviceLinkState.Done || link.ExpiresAt <= now)
        {
            return new LinkPoll("expired");
        }

        if (link.State == DeviceLinkState.Denied)
        {
            return new LinkPoll("denied");
        }

        var tooSoon = link.PolledAt is { } last && now - last < TimeSpan.FromSeconds(Interval - 1);
        link.PolledAt = now;
        if (link.State == DeviceLinkState.Pending)
        {
            await db.SaveChangesAsync(ct);
            return new LinkPoll(tooSoon ? "slow-down" : "authorization-pending");
        }

        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == link.AccountId, ct);
        if (account is null || account.Blocked)
        {
            link.State = DeviceLinkState.Denied;
            await db.SaveChangesAsync(ct);
            return new LinkPoll("denied");
        }

        var key = CloudKeys.InstallationKey();
        var installation = new Installation
        {
            AccountId = account.Id,
            Label = link.Label,
            KeyHash = CloudKeys.Hash(key),
            Version = link.Version,
            LastSeen = now,
        };
        db.Installations.Add(installation);
        await db.SaveChangesAsync(ct);
        link.State = DeviceLinkState.Done;
        link.InstallationId = installation.Id;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("Installation {Installation} was linked to account {Account}", installation.Id, account.Id);
        return new LinkPoll("linked", key, installation, account.Email);
    }

    /// <summary>A name as a person or MatOS gives it: trimmed, without control characters, at most 64 characters; null when nothing is left.</summary>
    public static string? CleanLabel(string? label)
    {
        var text = new string((label ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
        return text.Length == 0 ? null : Cut(text, MaxLabelLength);
    }

    private static string? Cut(string? value, int length) => value is { Length: > 0 } && value.Length > length ? value[..length] : value;
}
