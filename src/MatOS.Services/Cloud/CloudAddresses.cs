using System.Net;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Instances;
using MatOS.Services.Tunnel;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Cloud;

/// <summary>The answer of a change: the value, or the code of the refusal (the API's <c>{error}</c>, and the words of the portal).</summary>
public sealed record CloudResult<T>(T? Value, string? Error)
{
    public bool Ok => Error is null;

    public static CloudResult<T> Of(T value) => new(value, null);

    public static CloudResult<T> Fail(string error) => new(default, error);
}

/// <summary>A name the cloud handed out with its key: the key comes this once and is never stored.</summary>
public sealed record AddressKey(string Name, string Key, InstanceMode Mode, bool DynDns);

/// <summary>
/// The free addresses of an account (docs/SERVICES.md "Several addresses per account"): a name is held by one account and assigned to at most one of its
/// installations. Its key belongs to whoever uses it: a new holder gets a new key (assigning, using it in a MatOS, a new key for a router), so the old
/// one stops at once, and its tunnel ends.
/// </summary>
public sealed class CloudAddresses(
    ServicesDbContext db, Registrar registrar, InstanceDirectory directory, TunnelRegistry registry, ServicesOptions options, TimeProvider time,
    ILogger<CloudAddresses> logger)
{
    public int LimitOf(Account account) => account.AddressLimit ?? options.Accounts.AddressesPerAccount;

    public Task<List<Instance>> ListAsync(long accountId, CancellationToken ct) =>
        db.Instances.AsNoTracking().Where(i => i.AccountId == accountId).OrderBy(i => i.Name).ToListAsync(ct);

    public Task<List<Installation>> InstallationsAsync(long accountId, CancellationToken ct) =>
        db.Installations.AsNoTracking().Where(i => i.AccountId == accountId).OrderBy(i => i.Label).ThenBy(i => i.Id).ToListAsync(ct);

    /// <summary>
    /// A new name for the account: for a MatOS (assigned to <paramref name="installationId"/>, or to none yet) or for a router or a script
    /// (<paramref name="dynDns"/>: a DynDNS name, its key shown once). The limit of the account counts every name it holds.
    /// </summary>
    public async Task<CloudResult<AddressKey>> CreateAsync(
        Account account, string? name, bool dynDns, long? installationId, IPAddress client, CancellationToken ct)
    {
        if (account.Blocked)
        {
            return CloudResult<AddressKey>.Fail("blocked");
        }

        if (await db.Instances.CountAsync(i => i.AccountId == account.Id, ct) >= LimitOf(account))
        {
            return CloudResult<AddressKey>.Fail("address-limit");
        }

        if (installationId is { } id && (dynDns || !await db.Installations.AnyAsync(i => i.Id == id && i.AccountId == account.Id, ct)))
        {
            return CloudResult<AddressKey>.Fail("unknown-installation");
        }

        var result = await registrar.RegisterAsync(db, name, dynDns ? "dyndns" : null, client, dynDns, ct, account.Id, installationId);
        return result.Status switch
        {
            RegistrationStatus.Created => CloudResult<AddressKey>.Of(new AddressKey(
                result.Name, result.Key!, dynDns ? InstanceMode.Direct : InstanceMode.Tunnel, dynDns)),
            RegistrationStatus.Invalid => CloudResult<AddressKey>.Fail("invalid"),
            RegistrationStatus.Reserved => CloudResult<AddressKey>.Fail("reserved"),
            RegistrationStatus.Taken => CloudResult<AddressKey>.Fail("taken"),
            RegistrationStatus.Blocked => CloudResult<AddressKey>.Fail("blocked-name"),
            _ => CloudResult<AddressKey>.Fail("too-many-registrations"),
        };
    }

    /// <summary>
    /// Assigns a name of the account to one of its installations, or to none (<paramref name="installationId"/> null). Its key changes (the holder
    /// before cannot use it any more, its tunnel ends); the installation fetches the new one when it uses the name (<see cref="UseAsync"/>).
    /// </summary>
    public async Task<CloudResult<Instance>> AssignAsync(Account account, string name, long? installationId, CancellationToken ct)
    {
        var instance = await OwnAsync(account.Id, name, ct);
        if (instance is null)
        {
            return CloudResult<Instance>.Fail("unknown-address");
        }

        if (instance.Blocked)
        {
            return CloudResult<Instance>.Fail("blocked-name");
        }

        if (installationId is not null && instance.DynDnsOnly)
        {
            return CloudResult<Instance>.Fail("dyndns-only");
        }

        if (installationId is { } id && !await db.Installations.AnyAsync(i => i.Id == id && i.AccountId == account.Id, ct))
        {
            return CloudResult<Instance>.Fail("unknown-installation");
        }

        if (instance.InstallationId == installationId)
        {
            return CloudResult<Instance>.Of(instance);
        }

        instance.InstallationId = installationId;
        await RotateAsync(instance, ct);
        return CloudResult<Instance>.Of(instance);
    }

    /// <summary>A new key for a name of a router or a script (a DynDNS name), shown once; the old one stops.</summary>
    public async Task<CloudResult<AddressKey>> NewKeyAsync(Account account, string name, CancellationToken ct)
    {
        var instance = await OwnAsync(account.Id, name, ct);
        if (instance is null)
        {
            return CloudResult<AddressKey>.Fail("unknown-address");
        }

        if (instance.Blocked)
        {
            return CloudResult<AddressKey>.Fail("blocked-name");
        }

        if (!instance.DynDnsOnly)
        {
            return CloudResult<AddressKey>.Fail("not-dyndns");
        }

        var key = await RotateAsync(instance, ct);
        return CloudResult<AddressKey>.Of(new AddressKey(instance.Name, key, instance.Mode, true));
    }

    /// <summary>Gives a name of the account back (as the API's give-back): the tunnel and the records go, the name is free again.</summary>
    public async Task<CloudResult<bool>> ReleaseAsync(Account account, string name, CancellationToken ct)
    {
        var instance = await OwnAsync(account.Id, name, ct);
        if (instance is null)
        {
            return CloudResult<bool>.Fail("unknown-address");
        }

        if (instance.Blocked)
        {
            return CloudResult<bool>.Fail("blocked-name");
        }

        await registrar.ReleaseAsync(db, instance, ct);
        return CloudResult<bool>.Of(true);
    }

    /// <summary>The deletion of an account: its names are given back; a blocked one stays blocked (so it is not free for anybody), without its account.</summary>
    public async Task ReleaseAllAsync(Account account, CancellationToken ct)
    {
        foreach (var instance in await db.Instances.Where(i => i.AccountId == account.Id).ToListAsync(ct))
        {
            if (instance.Blocked)
            {
                instance.AccountId = null;
                instance.InstallationId = null;
                await RotateAsync(instance, ct);
            }
            else
            {
                await registrar.ReleaseAsync(db, instance, ct);
            }
        }
    }

    /// <summary>
    /// An installation uses a name of its account: one assigned to it, or one assigned to none (it is assigned now). A name of another installation is
    /// refused (<c>assigned-elsewhere</c>: the portal moves it). The answer carries a new key.
    /// </summary>
    public async Task<CloudResult<AddressKey>> UseAsync(Installation installation, Account account, string name, CancellationToken ct)
    {
        var instance = await OwnAsync(installation.AccountId, NameRules.Normalize(name), ct);
        if (instance is null)
        {
            return CloudResult<AddressKey>.Fail("unknown-address");
        }

        if (account.Blocked || instance.Blocked)
        {
            return CloudResult<AddressKey>.Fail("blocked");
        }

        if (instance.DynDnsOnly)
        {
            return CloudResult<AddressKey>.Fail("dyndns-only");
        }

        if (instance.InstallationId is { } other && other != installation.Id)
        {
            return CloudResult<AddressKey>.Fail("assigned-elsewhere");
        }

        instance.InstallationId = installation.Id;
        var key = await RotateAsync(instance, ct);
        return CloudResult<AddressKey>.Of(new AddressKey(instance.Name, key, instance.Mode, false));
    }

    /// <summary>
    /// A name registered before the accounts (or one of this account) joins the account of the installation and is assigned to it: the migration
    /// (docs/SERVICES.md "Names from before the accounts"). The key proves it; it stays the same, so nothing changes for the tunnel. A claim is never
    /// refused for the limit (the name exists already); the limit stops new names only.
    /// </summary>
    public async Task<CloudResult<Instance>> ClaimAsync(Installation installation, Account account, string? key, CancellationToken ct)
    {
        if (!InstanceKeys.LooksLikeKey(key))
        {
            return CloudResult<Instance>.Fail("invalid-key");
        }

        var hash = InstanceKeys.Hash(key!);
        var instance = await db.Instances.FirstOrDefaultAsync(i => i.KeyHash == hash, ct);
        if (instance is null)
        {
            return CloudResult<Instance>.Fail("invalid-key");
        }

        if (account.Blocked || instance.Blocked)
        {
            return CloudResult<Instance>.Fail("blocked");
        }

        if (instance.AccountId is { } holder && holder != account.Id)
        {
            return CloudResult<Instance>.Fail("claimed");
        }

        if (instance.DynDnsOnly)
        {
            instance.AccountId = account.Id;
        }
        else
        {
            if (instance.InstallationId is { } other && other != installation.Id)
            {
                return CloudResult<Instance>.Fail("assigned-elsewhere");
            }

            instance.AccountId = account.Id;
            instance.InstallationId = installation.Id;
        }

        instance.UpdateDate = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        logger.LogInformation("{Name} was claimed by account {Account}", instance.Name, account.Id);
        return CloudResult<Instance>.Of(instance);
    }

    /// <summary>The end of an installation (unlinked, or its account deleted): its names stay with the account, assigned to none, with new keys.</summary>
    public async Task DetachAsync(Installation installation, CancellationToken ct)
    {
        foreach (var instance in await db.Instances.Where(i => i.InstallationId == installation.Id).ToListAsync(ct))
        {
            instance.InstallationId = null;
            await RotateAsync(instance, ct);
        }
    }

    /// <summary>A new key for the name (returned, never stored); the tunnel of the old one ends.</summary>
    private async Task<string> RotateAsync(Instance instance, CancellationToken ct)
    {
        var key = InstanceKeys.Create();
        instance.KeyHash = InstanceKeys.Hash(key);
        instance.UpdateDate = time.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
        await registry.CloseAsync(instance.Name, TunnelCloseReason.Replaced);
        registry.EndStreams(instance.Name);
        await directory.RefreshAsync(instance.Name, ct);
        return key;
    }

    private Task<Instance?> OwnAsync(long accountId, string name, CancellationToken ct)
    {
        var normalized = NameRules.Normalize(name);
        return db.Instances.FirstOrDefaultAsync(i => i.AccountId == accountId && i.Name == normalized, ct);
    }
}
