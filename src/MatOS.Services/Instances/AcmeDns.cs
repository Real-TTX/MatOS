using System.Buffers.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace MatOS.Services.Instances;

/// <summary>
/// The credential of an installation for the DNS challenge (docs/SERVICES.md "One certificate for a free address"): a user name (a UUID) and a
/// password (<c>mad_</c> + 32 random bytes, base64url) that may do one thing only, set the TXT record <c>_acme-challenge.&lt;name&gt;.&lt;zone&gt;</c>.
/// Matcad's Caddy holds it, not the installation's key: a leak of Caddy's config cannot switch the mode or open a tunnel. The service keeps the
/// SHA-256 of the password and the hash of the installation key it was made for, so a new key (the name moved to another MatOS) ends it.
/// </summary>
public static class AcmeCredentials
{
    public const string Prefix = "mad_";

    /// <summary>Longer input is no password of this service; bounding it keeps a hostile header from being hashed at length.</summary>
    private const int MaxLength = 128;

    public static string CreateUser() => Guid.NewGuid().ToString("D");

    public static string CreatePassword() => Prefix + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string password) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(password)));

    /// <summary>The user is a UUID: anything else is refused before the database is asked.</summary>
    public static bool LooksLikeUser(string? user) => Guid.TryParseExact(user, "D", out _);

    /// <summary>Compares in constant time.</summary>
    public static bool Matches(string? password, string? hash) =>
        password is { Length: > 0 and <= MaxLength } && hash is { Length: 64 } && password.StartsWith(Prefix, StringComparison.Ordinal) &&
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(password)), Encoding.ASCII.GetBytes(hash));

    /// <summary>
    /// A value Let's Encrypt asks for: the SHA-256 of the key authorization, base64url without padding, always 43 characters (RFC 8555, 8.4). Nothing
    /// else gets into the zone, so the record cannot carry anybody's text.
    /// </summary>
    public static bool IsChallengeValue(string? txt) =>
        txt is { Length: 43 } && txt.All(c => c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' or '_');
}

/// <summary>
/// The TXT values of the DNS challenge, in memory: per name the last two (acme-dns does the same; a certificate for <c>*.name</c> and <c>name</c>
/// needs two at once, and the client never deletes), each answered for an hour. A restart forgets them: Caddy then simply tries again.
/// </summary>
public sealed class AcmeChallenges(TimeProvider time)
{
    public const int Kept = 2;

    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>The TTL of the TXT record: short, so a second order soon after reads its new value.</summary>
    public const uint Ttl = 10;

    private readonly ConcurrentDictionary<string, Entry[]> _values = new(StringComparer.Ordinal);

    /// <summary>Puts <paramref name="value"/> first; the older of the two before goes.</summary>
    public void Set(string name, string value)
    {
        var now = time.GetUtcNow();
        _values.AddOrUpdate(
            name,
            _ => [new Entry(value, now)],
            (_, old) => [new Entry(value, now), .. old.Where(e => e.Value != value && now - e.At < Lifetime).Take(Kept - 1)]);
    }

    /// <summary>The values answered for <paramref name="name"/> right now, the newest first.</summary>
    public IReadOnlyList<string> Values(string name)
    {
        if (!_values.TryGetValue(name, out var entries))
        {
            return [];
        }

        var now = time.GetUtcNow();
        var live = entries.Where(e => now - e.At < Lifetime).Select(e => e.Value).ToArray();
        if (live.Length == 0)
        {
            // Only remove what is still the same expired array: a value set in between stays.
            _values.TryRemove(KeyValuePair.Create(name, entries));
        }

        return live;
    }

    /// <summary>Forgets the values of a name (its credential was removed, the name was given back).</summary>
    public void Clear(string name) => _values.TryRemove(name, out _);

    private sealed record Entry(string Value, DateTimeOffset At);
}
