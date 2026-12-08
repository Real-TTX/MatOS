using System.Security.Cryptography;
using System.Text;
using MatOS.Core.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Integrations;

/// <summary>
/// What the test of a DNS account found: <see cref="Ok"/>, <see cref="Refused"/> (the provider said no; <see cref="Message"/> why) or <see cref="Untested"/>.
/// <see cref="Wrong"/>: the refusal clearly says the credentials are wrong (not a provider that is away for a moment, which Matcad reports as a refusal too).
/// </summary>
public sealed record DnsAccountResult(string State, string Message, bool Wrong = false)
{
    public const string Ok = "ok";
    public const string Refused = "refused";

    /// <summary>The provider has no test without a certificate (Matcad tests Netcup and Cloudflare).</summary>
    public const string Untested = "untested";
}

/// <summary>
/// Tests the account of a DNS provider before MatOS hands it on (docs/ARCHITECTURE.md "Domain and DNS"): Matcad's <c>POST /providers/test</c> logs in at the
/// provider without touching a record (Netcup's login, Cloudflare's token check), so a wrong password shows on the form, not twenty minutes later as a
/// certificate that never comes. Only when Matcad is installed and answers; the same account is asked at most once in two minutes, a refusal at most once in
/// 30 seconds (the provider may only have been away for a moment).
/// </summary>
public sealed class DnsAccountCheck
{
    /// <summary>How long an answer is kept: an accepted account (or a provider without a test).</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromMinutes(2);

    /// <summary>How long a refusal is kept: short, so a provider that was away for a moment is asked again soon.</summary>
    public static readonly TimeSpan KeepRefusal = TimeSpan.FromSeconds(30);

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

        if (Cached(provider, credentials) is { } cached)
        {
            return cached;
        }

        try
        {
            if (!await _matcad.IsInstalledAsync(ct) || await _matcad.GetStatusAsync(ct) is null)
            {
                return null;
            }

            var (ok, message, reason) = await _matcad.TestProviderAsync(provider.MatcadType, DnsProviders.ToMatcad(provider, credentials), ct);
            var result = Read(provider, ok, message, reason);
            _cache.Set(CacheKey(provider, credentials), result, KeepFor(result));
            _logger.LogInformation("Matcad tested the account of {Provider}: {State}", provider.Name, result.State);
            return result;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "Matcad could not test the account of {Provider}", provider.Name);
            return null;
        }
    }

    /// <summary>
    /// The answer kept for this account, without asking Matcad (null when there is none): what the test of the first start shows while a field is being typed in,
    /// so a half-typed password is never a login at the provider.
    /// </summary>
    public DnsAccountResult? Cached(DnsProvider provider, IReadOnlyDictionary<string, string> credentials)
        => _cache.TryGetValue(CacheKey(provider, credentials), out DnsAccountResult? cached) ? cached : null;

    /// <summary>How long an answer is kept (<see cref="Keep"/>, a refusal <see cref="KeepRefusal"/>).</summary>
    public static TimeSpan KeepFor(DnsAccountResult result) => result.State == DnsAccountResult.Refused ? KeepRefusal : Keep;

    /// <summary>
    /// Matcad's answer in MatOS's words: true is taken, false refused with Matcad's reason, null untested. Whether a refusal says the account is wrong comes from
    /// Matcad's <paramref name="reason"/> (<c>credentials</c> or <c>unreachable</c>); an older Matcad without it is read from its words (<see cref="SaysWrong"/>).
    /// </summary>
    public static DnsAccountResult Read(DnsProvider provider, bool? ok, string? message, string? reason = null) => ok switch
    {
        true => new DnsAccountResult(DnsAccountResult.Ok, $"{provider.Name} accepted the account."),
        false => new DnsAccountResult(DnsAccountResult.Refused, string.IsNullOrWhiteSpace(message) ? $"{provider.Name} did not accept the account." : message.Trim(),
            reason?.Trim().ToLowerInvariant() switch
            {
                "credentials" => true,
                "unreachable" => false,
                _ => SaysWrong(message),
            }),
        _ => new DnsAccountResult(DnsAccountResult.Untested, $"{provider.Name} cannot be tested beforehand: the first certificate shows whether the account works."),
    };

    /// <summary>
    /// Whether Matcad's reason clearly says the credentials are wrong (<c>netcup rejected the credentials: …</c>, <c>Cloudflare rejected the token.</c>, a missing
    /// field) rather than that the provider could not be asked (<c>Could not reach the netcup API: …</c>, a timeout, maintenance, too many requests). What is not
    /// clear is no proof that the account is wrong.
    /// </summary>
    public static bool SaysWrong(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return false;
        }

        var text = message.ToLowerInvariant();
        string[] away = ["could not reach", "cannot reach", "not reachable", "unreachable", "timed out", "timeout", "unavailable", "maintenance", "try again",
            "too many", "rate limit", "temporar", "connection", "server error", "overloaded"];
        if (away.Any(text.Contains))
        {
            return false;
        }

        string[] wrong = ["rejected", "invalid", "wrong", "incorrect", "missing", "denied", "unauthori", "not valid", "login failed", "authentication failed",
            "token is"];
        return wrong.Any(text.Contains);
    }

    /// <summary>
    /// What Settings, General says after saving an account the provider refused (it is saved all the same), or null: only a refusal of the provider is said; one
    /// that does not clearly say the account is wrong is said as "could not confirm".
    /// </summary>
    public static string? Refusal(DnsProvider provider, DnsAccountResult? result) => result switch
    {
        { State: DnsAccountResult.Refused, Wrong: true } => $"{provider.Name} did not accept the account: {result.Message.TrimEnd('.')}. Check the fields and save again.",
        { State: DnsAccountResult.Refused } => $"{provider.Name} could not confirm the account: {result.Message.TrimEnd('.')}. If it was only away for a moment, nothing needs to be done.",
        _ => null,
    };

    /// <summary>The key of the cache: a hash of the provider and the account, so no secret is kept as a key.</summary>
    private static string CacheKey(DnsProvider provider, IReadOnlyDictionary<string, string> credentials)
    {
        var text = provider.Id + "\n" + string.Join("\n", provider.Fields.Select(f => credentials.GetValueOrDefault(f.Key)?.Trim() ?? string.Empty));
        return "matos:dns-account:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
