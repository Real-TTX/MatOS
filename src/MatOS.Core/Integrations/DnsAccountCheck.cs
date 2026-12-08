using System.Security.Cryptography;
using System.Text;
using MatOS.Core.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Integrations;

/// <summary>What the test of a DNS account found: <see cref="Ok"/>, <see cref="Refused"/> (the provider said no; <see cref="Message"/> why) or <see cref="Untested"/>.</summary>
public sealed record DnsAccountResult(string State, string Message)
{
    public const string Ok = "ok";
    public const string Refused = "refused";

    /// <summary>The provider has no test without a certificate (Matcad tests Netcup and Cloudflare).</summary>
    public const string Untested = "untested";
}

/// <summary>
/// Tests the account of a DNS provider before MatOS hands it on (docs/ARCHITECTURE.md "Domain and DNS"): Matcad's <c>POST /providers/test</c> logs in at the
/// provider without touching a record (Netcup's login, Cloudflare's token check), so a wrong password shows on the form, not twenty minutes later as a
/// certificate that never comes. Only when Matcad is installed and answers; the same account is asked at most once in two minutes (the test of the first start
/// runs after every change).
/// </summary>
public sealed class DnsAccountCheck
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(2);

    private readonly MatcadClient _matcad;
    private readonly IMemoryCache _cache;
    private readonly ILogger<DnsAccountCheck> _logger;

    public DnsAccountCheck(MatcadClient matcad, IMemoryCache cache, ILogger<DnsAccountCheck> logger)
    {
        _matcad = matcad;
        _cache = cache;
        _logger = logger;
    }

    /// <summary>
    /// The test of <paramref name="credentials"/> (by <see cref="DnsField.Key"/>), or null when it cannot be made: a field is empty (the form says which), Matcad is
    /// not installed or does not answer, or an older Matcad has no test.
    /// </summary>
    public async Task<DnsAccountResult?> CheckAsync(DnsProvider provider, IReadOnlyDictionary<string, string> credentials, CancellationToken ct = default)
    {
        if (provider.Fields.Any(f => string.IsNullOrWhiteSpace(credentials.GetValueOrDefault(f.Key))))
        {
            return null;
        }

        var key = CacheKey(provider, credentials);
        if (_cache.TryGetValue(key, out DnsAccountResult? cached) && cached is not null)
        {
            return cached;
        }

        try
        {
            if (!await _matcad.IsInstalledAsync(ct) || await _matcad.GetStatusAsync(ct) is null)
            {
                return null;
            }

            var (ok, message) = await _matcad.TestProviderAsync(provider.MatcadType, DnsProviders.ToMatcad(provider, credentials), ct);
            var result = Read(provider, ok, message);
            _cache.Set(key, result, Keep);
            _logger.LogInformation("Matcad tested the account of {Provider}: {State}", provider.Name, result.State);
            return result;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "Matcad could not test the account of {Provider}", provider.Name);
            return null;
        }
    }

    /// <summary>Matcad's answer in MatOS's words: true is taken, false refused with Matcad's reason, null untested.</summary>
    public static DnsAccountResult Read(DnsProvider provider, bool? ok, string? message) => ok switch
    {
        true => new DnsAccountResult(DnsAccountResult.Ok, $"{provider.Name} accepted the account."),
        false => new DnsAccountResult(DnsAccountResult.Refused, string.IsNullOrWhiteSpace(message) ? $"{provider.Name} did not accept the account." : message.Trim()),
        _ => new DnsAccountResult(DnsAccountResult.Untested, $"{provider.Name} cannot be tested beforehand: the first certificate shows whether the account works."),
    };

    /// <summary>What Settings, General says after saving an account the provider refused (it is saved all the same), or null: only a refusal of the provider is said.</summary>
    public static string? Refusal(DnsProvider provider, DnsAccountResult? result)
        => result is { State: DnsAccountResult.Refused } ? $"{provider.Name} did not accept the account: {result.Message.TrimEnd('.')}. Check the fields and save again." : null;

    /// <summary>The key of the cache: a hash of the provider and the account, so no secret is kept as a key.</summary>
    private static string CacheKey(DnsProvider provider, IReadOnlyDictionary<string, string> credentials)
    {
        var text = provider.Id + "\n" + string.Join("\n", provider.Fields.Select(f => credentials.GetValueOrDefault(f.Key)?.Trim() ?? string.Empty));
        return "matos:dns-account:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
