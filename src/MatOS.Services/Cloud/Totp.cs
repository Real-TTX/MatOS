using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using QRCoder;

namespace MatOS.Services.Cloud;

/// <summary>
/// The second step of a Mattiverse account: a time-based one-time password (RFC 6238: HMAC-SHA1, 6 digits, 30 seconds), the kind every authenticator
/// app knows, and recovery codes for a lost phone. A code is taken one step before and after the current one (a clock a little off), and a step that
/// signed in once is not taken again (<see cref="Verify"/> returns it).
/// </summary>
public static class Totp
{
    public const int Digits = 6;

    public const int StepSeconds = 30;

    public const int RecoveryCodeCount = 10;

    private const string Base32Letters = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>A new secret of 20 bytes (160 bits, as RFC 4226 recommends), in Base32 as the apps want it.</summary>
    public static string NewSecret() => Base32(RandomNumberGenerator.GetBytes(20));

    /// <summary>The address an authenticator app reads from the QR code.</summary>
    public static string Uri(string secret, string email, string issuer = "Mattiverse Cloud") =>
        $"otpauth://totp/{System.Uri.EscapeDataString(issuer)}:{System.Uri.EscapeDataString(email)}?secret={secret}&issuer={System.Uri.EscapeDataString(issuer)}&digits={Digits}&period={StepSeconds}";

    /// <summary>The code of a step (the tests and <see cref="Verify"/>).</summary>
    public static string Code(string secret, long step)
    {
        Span<byte> counter = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(counter, step);
        var hash = HMACSHA1.HashData(FromBase32(secret), counter);
        var offset = hash[^1] & 0x0f;
        var value = (BinaryPrimitives.ReadInt32BigEndian(hash.AsSpan(offset)) & 0x7fffffff) % 1_000_000;
        return value.ToString("D6", System.Globalization.CultureInfo.InvariantCulture);
    }

    public static long StepOf(DateTimeOffset time) => time.ToUnixTimeSeconds() / StepSeconds;

    /// <summary>
    /// The step <paramref name="code"/> belongs to (the current one, or one before or after), or null when it is none of them or not later than
    /// <paramref name="lastStep"/> (a code is used once).
    /// </summary>
    public static long? Verify(string secret, string? code, DateTimeOffset now, long lastStep = long.MinValue)
    {
        var typed = new string((code ?? "").Where(char.IsAsciiDigit).ToArray());
        if (typed.Length != Digits)
        {
            return null;
        }

        var current = StepOf(now);
        for (var step = current - 1; step <= current + 1; step++)
        {
            if (step > lastStep && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Code(secret, step)), Encoding.ASCII.GetBytes(typed)))
            {
                return step;
            }
        }

        return null;
    }

    /// <summary>Ten recovery codes (<c>abcd-efgh-jkmn</c>), shown once; the account keeps their hashes.</summary>
    public static List<string> NewRecoveryCodes()
    {
        const string letters = "abcdefghjkmnpqrstuvwxyz23456789";
        var codes = new List<string>();
        for (var n = 0; n < RecoveryCodeCount; n++)
        {
            var chars = new char[12];
            for (var i = 0; i < chars.Length; i++)
            {
                chars[i] = letters[RandomNumberGenerator.GetInt32(letters.Length)];
            }

            codes.Add($"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}");
        }

        return codes;
    }

    /// <summary>A recovery code as it is kept: lower case, without dashes and spaces, hashed.</summary>
    public static string HashRecoveryCode(string code) =>
        CloudKeys.Hash(new string(code.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray()));

    /// <summary>
    /// The QR code of <paramref name="text"/> as the path of an SVG (one square per dark module, on a grid of <paramref name="size"/> modules with
    /// its quiet zone): drawn by the page with a class of its own, no inline style.
    /// </summary>
    public static (string Path, int Size) QrPath(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.M);
        var matrix = data.ModuleMatrix;
        var path = new StringBuilder();
        for (var y = 0; y < matrix.Count; y++)
        {
            for (var x = 0; x < matrix[y].Length; x++)
            {
                if (matrix[y][x])
                {
                    path.Append(System.Globalization.CultureInfo.InvariantCulture, $"M{x} {y}h1v1h-1z");
                }
            }
        }

        return (path.ToString(), matrix.Count);
    }

    private static string Base32(ReadOnlySpan<byte> bytes)
    {
        var text = new StringBuilder();
        int buffer = 0, bits = 0;
        foreach (var b in bytes)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Base32Letters[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }

        if (bits > 0)
        {
            text.Append(Base32Letters[(buffer << (5 - bits)) & 31]);
        }

        return text.ToString();
    }

    private static byte[] FromBase32(string text)
    {
        var bytes = new List<byte>();
        int buffer = 0, bits = 0;
        foreach (var c in text.ToUpperInvariant())
        {
            var value = Base32Letters.IndexOf(c);
            if (value < 0)
            {
                continue;
            }

            buffer = (buffer << 5) | value;
            bits += 5;
            if (bits >= 8)
            {
                bytes.Add((byte)((buffer >> (bits - 8)) & 0xff));
                bits -= 8;
            }
        }

        return [.. bytes];
    }
}
