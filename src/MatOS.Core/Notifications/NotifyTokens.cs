using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;

namespace MatOS.Core.Notifications;

/// <summary>
/// The tokens of <c>notify</c> (docs/ARCHITECTURE.md "Notifications"): one per app, <c>mon_&lt;app id&gt;_&lt;HMAC&gt;</c>, the HMAC-SHA256 of the app and the time
/// it was bound (<see cref="InstalledApp.NotifySince"/>) under a key MatOS makes once (protected in <c>system.json</c>). Nothing of the token is stored:
/// MatOS works it out again for the app's variables and to check a call, a new binding is a new token, and the token of an app that no longer consumes
/// <c>notify</c> (or is removed) stops working.
/// </summary>
public sealed class NotifyTokens
{
    public const string Prefix = "mon_";
    public const string SecretKey = "notify";

    private readonly SystemConfigService _config;

    public NotifyTokens(SystemConfigService config)
    {
        _config = config;
    }

    /// <summary>The token of the app; null when it does not consume <c>notify</c>.</summary>
    public async Task<string?> TokenOfAsync(InstalledApp app, CancellationToken ct)
        => app.NotifySince is { } since && app.Id > 0 ? Make(await KeyAsync(ct), app.Id, since) : null;

    /// <summary>The token of an app bound at <paramref name="since"/> under <paramref name="key"/>.</summary>
    public static string Make(byte[] key, long appId, DateTime since)
    {
        var id = appId.ToString(CultureInfo.InvariantCulture);
        var mac = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes($"notify:{id}:{since.Ticks.ToString(CultureInfo.InvariantCulture)}"));
        return $"{Prefix}{id}_{Base64Url(mac)}";
    }

    /// <summary>The app id a token names (it still has to be checked with <see cref="Matches"/>); null for something that is no token.</summary>
    public static long? AppIdOf(string? token)
    {
        if (token is not { Length: > 10 and < 120 } || !token.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = token.AsSpan(Prefix.Length);
        var cut = rest.IndexOf('_');
        return cut > 0 && long.TryParse(rest[..cut], NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0 ? id : null;
    }

    /// <summary>Whether <paramref name="token"/> is the token of the app as it is bound now (a comparison in constant time).</summary>
    public static bool Matches(byte[] key, InstalledApp app, string token)
        => app.NotifySince is { } since && app.Lifecycle == AppLifecycle.Installed
           && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Make(key, app.Id, since)), Encoding.ASCII.GetBytes(token));

    /// <summary>The key of the tokens: made once (32 random bytes).</summary>
    public async Task<byte[]> KeyAsync(CancellationToken ct)
        => Convert.FromBase64String(await _config.GetOrCreateSecretAsync(SecretKey, () => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)), ct));

    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
