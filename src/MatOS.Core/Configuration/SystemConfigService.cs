using System.Security.Cryptography;
using System.Text.Json;
using MatOS.Core.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Configuration;

/// <summary>Typed access to <c>config/system.json</c>.</summary>
public sealed class SystemConfigService
{
    private const string DnsSecretKey = "dns";
    private const string OwnerSecretKey = "owner";

    private readonly JsonConfigStore _store;
    private readonly ISecretProtector _protector;
    private readonly ILogger<SystemConfigService> _logger;

    public SystemConfigService(JsonConfigStore store, ISecretProtector protector, ILogger<SystemConfigService>? logger = null)
    {
        _logger = logger ?? NullLogger<SystemConfigService>.Instance;
        _store = store;
        _protector = protector;
    }

    public Task<SystemConfig> GetAsync(CancellationToken ct = default)
        => _store.GetAsync<SystemConfig>(SystemConfig.FileName, ct);

    public Task UpdateAsync(Action<SystemConfig> change, CancellationToken ct = default)
        => _store.UpdateAsync(SystemConfig.FileName, change, ct);

    /// <summary>A secret of <see cref="SystemConfig.ProtectedSecrets"/> in plain text; null when none is stored or it cannot be read (the key ring was lost).</summary>
    public async Task<string?> GetSecretAsync(string key, CancellationToken ct = default)
    {
        var config = await GetAsync(ct);
        if (!config.ProtectedSecrets.TryGetValue(key, out var value) || string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(value);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            _logger.LogWarning(ex, "The protected value {Key} of the settings cannot be read any more (the key ring was lost?)", key);
            return null;
        }
    }

    /// <summary>Stores a secret protected (null removes it).</summary>
    public Task SetSecretAsync(string key, string? value, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            if (string.IsNullOrEmpty(value))
            {
                c.ProtectedSecrets.Remove(key);
            }
            else
            {
                c.ProtectedSecrets[key] = _protector.Protect(value);
            }
        }, ct);

    /// <summary>
    /// A secret that is made once and kept (the key of the notify tokens, the VAPID key): the stored one, else <paramref name="make"/>'s, stored now. Two callers at
    /// the same time keep the first one written.
    /// </summary>
    public async Task<string> GetOrCreateSecretAsync(string key, Func<string> make, CancellationToken ct = default)
    {
        if (await GetSecretAsync(key, ct) is { } known)
        {
            return known;
        }

        var made = make();
        await UpdateAsync(c =>
        {
            var readable = false;
            if (c.ProtectedSecrets.TryGetValue(key, out var stored) && !string.IsNullOrEmpty(stored))
            {
                try
                {
                    _protector.Unprotect(stored);
                    readable = true;
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException)
                {
                    _logger.LogWarning(ex, "The protected value {Key} of the settings cannot be read any more: it is made again", key);
                    readable = false;
                }
            }

            if (!readable)
            {
                c.ProtectedSecrets[key] = _protector.Protect(made);
            }
        }, ct);
        return await GetSecretAsync(key, ct) ?? made;
    }

    /// <summary>The credentials of the DNS account, keyed by <see cref="DnsField.Key"/>; empty when none are stored.</summary>
    public async Task<Dictionary<string, string>> GetDnsCredentialsAsync(CancellationToken ct = default)
    {
        var config = await GetAsync(ct);
        if (!config.ProtectedSecrets.TryGetValue(DnsSecretKey, out var protectedJson) || string.IsNullOrEmpty(protectedJson))
        {
            return new Dictionary<string, string>();
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(_protector.Unprotect(protectedJson)) ?? new Dictionary<string, string>();
        }
        catch (CryptographicException ex)
        {
            // The key ring was lost: the credentials cannot be read any more and have to be entered again.
            _logger.LogWarning(ex, "The credentials of the DNS account cannot be read any more (the key ring was lost?): they have to be entered again");
            return new Dictionary<string, string>();
        }
    }

    /// <summary>The secret of MatOS's client in MatIdentity, or null.</summary>
    public async Task<string?> GetIdentitySecretAsync(CancellationToken ct = default)
    {
        var config = await GetAsync(ct);
        return config.ProtectedSecrets.TryGetValue("matidentity", out var value) ? _protector.UnprotectNullable(value) : null;
    }

    /// <summary>Stores how MatOS signs in through MatIdentity (null: not at all) and, when given, the secret of its client.</summary>
    public Task SetIdentityAsync(IdentitySignIn? identity, string? secret, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            c.Identity = identity;
            if (identity is null)
            {
                c.ProtectedSecrets.Remove("matidentity");
            }
            else if (!string.IsNullOrEmpty(secret))
            {
                c.ProtectedSecrets["matidentity"] = _protector.Protect(secret);
            }
        }, ct);

    /// <summary>The password of the person who set up MatOS while it waits for MatIdentity (<see cref="SystemConfig.Owner"/>); null without one.</summary>
    public async Task<string?> GetOwnerPasswordAsync(CancellationToken ct = default)
    {
        var config = await GetAsync(ct);
        if (config.Owner is null || !config.ProtectedSecrets.TryGetValue(OwnerSecretKey, out var value) || string.IsNullOrEmpty(value))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(value);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "The kept password of the owner cannot be read any more (the key ring was lost?)");
            return null;
        }
    }

    /// <summary>Keeps the person who set up MatOS and their password (protected) until MatIdentity has them; null forgets both.</summary>
    public Task SetOwnerAsync(Setup.PendingOwner? owner, string? password, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            c.Owner = owner;
            if (owner is null || string.IsNullOrEmpty(password))
            {
                c.ProtectedSecrets.Remove(OwnerSecretKey);
            }
            else
            {
                c.ProtectedSecrets[OwnerSecretKey] = _protector.Protect(password);
            }
        }, ct);

    /// <summary>The key of the free address at the address service; null without one (or when the key ring was lost).</summary>
    public async Task<string?> GetHostedKeyAsync(CancellationToken ct = default)
    {
        var hosted = (await GetAsync(ct)).Hosted;
        if (hosted is null || string.IsNullOrEmpty(hosted.Key))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(hosted.Key);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "The key of the free address cannot be read any more (the key ring was lost?)");
            return null;
        }
    }

    /// <summary>Stores the free address with its key (protected here); null forgets it.</summary>
    public Task SetHostedAsync(HostedAddress? hosted, string? key, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            if (hosted is not null && !string.IsNullOrEmpty(key))
            {
                hosted.Key = _protector.Protect(key);
            }

            if (hosted is null)
            {
                // The credential of the DNS challenge belonged to that name.
                c.ProtectedSecrets.Remove(Integrations.HostedCertificates.SecretKey);
            }

            c.Hosted = hosted;
        }, ct);

    /// <summary>The key of the link to the Mattiverse account; null while not linked (or when the key ring was lost).</summary>
    public async Task<string?> GetCloudKeyAsync(CancellationToken ct = default)
    {
        var cloud = (await GetAsync(ct)).Cloud;
        if (cloud is null || string.IsNullOrEmpty(cloud.Key))
        {
            return null;
        }

        try
        {
            return _protector.Unprotect(cloud.Key);
        }
        catch (CryptographicException ex)
        {
            _logger.LogWarning(ex, "The key of the link to the Mattiverse account cannot be read any more (the key ring was lost?)");
            return null;
        }
    }

    /// <summary>Stores the link to the Mattiverse account with its key (protected here); null forgets it.</summary>
    public Task SetCloudAsync(CloudLink? cloud, string? key, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            if (cloud is not null && !string.IsNullOrEmpty(key))
            {
                cloud.Key = _protector.Protect(key);
            }

            c.Cloud = cloud;
        }, ct);

    /// <summary>The key the cloud checks the ports with: the free address's, else the link's (an own domain without a tunnel name); null without either.</summary>
    public async Task<string?> GetServicesKeyAsync(CancellationToken ct = default) => await GetHostedKeyAsync(ct) ?? await GetCloudKeyAsync(ct);

    /// <summary>Changes the mode of the free address (the address service was told already).</summary>
    public Task SetHostedModeAsync(string mode, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            if (c.Hosted is not null)
            {
                c.Hosted.Mode = mode;
            }
        }, ct);

    /// <summary>Saves where the DNS records point (<see cref="DnsIp"/>): the address of the internet connection, or one fixed address.</summary>
    public Task SetDnsIpAsync(DnsIp ip, CancellationToken ct = default)
        => UpdateAsync(c =>
        {
            // The answer as it was given ("No": dynamic, "I'm not sure": unsure), so the forms show it again; both mean the same.
            c.Dns.IpMode = ip.IsFixed ? DnsIp.Fixed : ip.Answer;
            c.Dns.FixedIp = ip.IsFixed ? ip.FixedIp : null;
        }, ct);

    /// <summary>
    /// The account as it would be saved (<see cref="SetDnsAsync"/>): what was posted, the stored value where a field was left empty. The stored values belong to the
    /// provider that is set now; a different provider starts from nothing (its "apiToken" is another token). Used to test an account before it is saved.
    /// </summary>
    public async Task<Dictionary<string, string>> DnsCredentialsWithAsync(string? provider, IReadOnlyDictionary<string, string?> credentials, CancellationToken ct = default)
    {
        var known = DnsProviders.Find(provider);
        var sameProvider = string.Equals((await GetAsync(ct)).Dns.Provider, known?.Id, StringComparison.OrdinalIgnoreCase);
        var merged = known is null || !sameProvider ? new Dictionary<string, string>() : await GetDnsCredentialsAsync(ct);
        if (known is not null)
        {
            foreach (var field in known.Fields)
            {
                if (credentials.TryGetValue(field.Key, out var value) && !string.IsNullOrWhiteSpace(value))
                {
                    merged[field.Key] = value.Trim();
                }
            }
        }

        return merged;
    }

    /// <summary>
    /// Saves the DNS account. A credential that is left empty keeps the stored value (the form never shows secrets), and <c>none</c> removes
    /// the credentials.
    /// </summary>
    public async Task SetDnsAsync(string provider, string? zone, IReadOnlyDictionary<string, string?> credentials, CancellationToken ct = default)
    {
        var known = DnsProviders.Find(provider);
        var merged = await DnsCredentialsWithAsync(provider, credentials, ct);

        await UpdateAsync(c =>
        {
            c.Dns.Provider = known?.Id ?? "none";
            c.Dns.Zone = string.IsNullOrWhiteSpace(zone) ? null : zone.Trim().ToLowerInvariant();
            if (known is null || merged.Count == 0)
            {
                c.ProtectedSecrets.Remove(DnsSecretKey);
            }
            else
            {
                c.ProtectedSecrets[DnsSecretKey] = _protector.Protect(JsonSerializer.Serialize(merged));
            }
        }, ct);
    }
}
