using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;

namespace MatOS.Services.Cloud;

/// <summary>
/// The secrets of the cloud, made and kept the same way: 32 random bytes in base64url, only their SHA-256 in the database (a plain hash is enough for
/// 256 bits of entropy; a stolen database opens nothing). The key of a linked installation has the prefix <c>mvi_</c> (the key of a name is
/// <c>mos_</c>, <see cref="Instances.InstanceKeys"/>), so a leaked one is recognisable in logs and by secret scanners.
/// </summary>
public static class CloudKeys
{
    public const string InstallationPrefix = "mvi_";

    private const int MaxKeyLength = 128;

    /// <summary>The letters of a user code: no vowels (no words), none that look alike (RFC 8628, 6.1).</summary>
    private const string UserCodeLetters = "BCDFGHJKLMNPQRSTVWXZ";

    public const int UserCodeLength = 8;

    /// <summary>A token of a cookie, a mail link or a device code.</summary>
    public static string Token() => Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    public static string InstallationKey() => InstallationPrefix + Token();

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    public static bool LooksLikeInstallationKey(string? key) =>
        key is not null && key.Length <= MaxKeyLength && key.StartsWith(InstallationPrefix, StringComparison.Ordinal);

    /// <summary>A token as it comes in a link or a form: bounded, base64url only (so nothing hostile is hashed at length).</summary>
    public static bool LooksLikeToken(string? token) =>
        token is { Length: >= 20 and <= 64 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>Eight letters of <see cref="UserCodeLetters"/> (20^8, about 2.6 * 10^10), shown as <c>BCDF-GHJK</c>.</summary>
    public static string UserCode()
    {
        Span<char> code = stackalloc char[UserCodeLength];
        for (var i = 0; i < code.Length; i++)
        {
            code[i] = UserCodeLetters[RandomNumberGenerator.GetInt32(UserCodeLetters.Length)];
        }

        return new string(code);
    }

    /// <summary>A user code as a person types it (lower case, a dash, spaces) in its stored form; null when it cannot be one.</summary>
    public static string? NormalizeUserCode(string? typed)
    {
        if (typed is null || typed.Length > 32)
        {
            return null;
        }

        var letters = new string(typed.Where(char.IsAsciiLetter).Select(char.ToUpperInvariant).ToArray());
        return letters.Length == UserCodeLength && letters.All(c => UserCodeLetters.Contains(c)) ? letters : null;
    }

    public static string FormatUserCode(string code) => code.Length == UserCodeLength ? $"{code[..4]}-{code[4..]}" : code;

    /// <summary>
    /// The network of an address, as the portal keeps and shows it instead of the address: an IPv4 /24, an IPv6 /48 (<c>203.0.113.0/24</c>).
    /// </summary>
    public static string NetworkOf(IPAddress address)
    {
        address = Configuration.Networks.Unmap(address);
        var bytes = address.GetAddressBytes();
        var prefix = address.AddressFamily == AddressFamily.InterNetwork ? 24 : 48;
        for (var i = prefix / 8; i < bytes.Length; i++)
        {
            bytes[i] = 0;
        }

        return $"{new IPAddress(bytes)}/{prefix}";
    }

    /// <summary>Compares two hex hashes in constant time.</summary>
    public static bool SameHash(string a, string b) =>
        CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(a), Encoding.ASCII.GetBytes(b));
}
