using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace MatOS.Core.Logging;

/// <summary>
/// Takes the secrets out of a text before it is written anywhere (the kept log, the console, the log of a job): the values of names that sound like a
/// secret (<c>password=</c>, <c>"token": "..."</c>, <c>X-Api-Key:</c>), Bearer and Basic credentials, the password in an address, a JSON web token, a private
/// key, and every value MatOS ever unprotected (<see cref="LogSecrets"/>: the variables of the apps, the keys of the engines). Pure apart from that list;
/// docs/ARCHITECTURE.md "Logging".
/// </summary>
public static partial class LogRedactor
{
    /// <summary>What a secret becomes.</summary>
    public const string Mask = "***";

    /// <summary>A name that holds a secret: a password, a token, a key, a credential, a cookie (any prefix and suffix: <c>MATDOCK_API_KEY</c>, <c>clientSecret</c>).</summary>
    private const string SecretName = @"[A-Za-z0-9_.-]*(?:password|passwd|pwd|secret|token|api[_-]?key|apikey|access[_-]?key|private[_-]?key|credential|authorization|cookie|signature)[A-Za-z0-9_.-]*";

    // "name": "value" (JSON) and name="value".
    [GeneratedRegex("(?<head>\"?" + SecretName + "\"?\\s*[:=]\\s*)\"(?<value>(?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex QuotedPair();

    // name='value' (an .env line: MatOS writes the values single-quoted).
    [GeneratedRegex(@"(?<head>\b" + SecretName + @"\s*[:=]\s*)'(?<value>[^'\r\n]*)'", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SingleQuotedPair();

    // name=value, name: value (a header, a query string, an .env line, a command line). The value ends at a space, a quote, & , ; or a closing bracket.
    [GeneratedRegex("(?<head>\\b" + SecretName + "\\s*(?:=|:\\s*))(?<value>[^\\s\"'&,;)\\]}]+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PlainPair();

    [GeneratedRegex(@"\b(?<scheme>Bearer|Basic)\s+[A-Za-z0-9._~+/=-]{6,}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SchemeCredential();

    // scheme://user:password@host
    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]*://)(?<user>[^/\s:@]+):(?<password>[^/\s@]+)@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlPassword();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex JsonWebToken();

    [GeneratedRegex(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]*PRIVATE KEY-----|$)", RegexOptions.CultureInvariant)]
    private static partial Regex PrivateKey();

    /// <summary>The text without its secrets; the values of <see cref="LogSecrets"/> are masked as well.</summary>
    public static string Redact(string? text) => RedactOrdered(text, LogSecrets.Snapshot());

    /// <summary>The text without its secrets and without any of <paramref name="secrets"/> (values shorter than <see cref="LogSecrets.MinLength"/> are ignored; the longest first).</summary>
    public static string Redact(string? text, IReadOnlyCollection<string> secrets)
        => RedactOrdered(text, secrets.Count < 2 ? secrets : [.. secrets.OrderByDescending(s => s.Length)]);

    /// <summary>The same with <paramref name="secrets"/> already the longest first (<see cref="LogSecrets.Snapshot"/> is).</summary>
    private static string RedactOrdered(string? text, IReadOnlyCollection<string> secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = text;
        if (secrets.Count > 0)
        {
            foreach (var secret in secrets)
            {
                if (secret.Length >= LogSecrets.MinLength && result.Contains(secret, StringComparison.Ordinal))
                {
                    result = result.Replace(secret, Mask, StringComparison.Ordinal);
                }
            }
        }

        result = PrivateKey().Replace(result, "-----PRIVATE KEY " + Mask + "-----");
        result = JsonWebToken().Replace(result, Mask);
        result = SchemeCredential().Replace(result, m => m.Groups["scheme"].Value + " " + Mask);
        result = UrlPassword().Replace(result, m => m.Groups["scheme"].Value + m.Groups["user"].Value + ":" + Mask + "@");
        result = QuotedPair().Replace(result, m => m.Groups["value"].Length == 0 ? m.Value : m.Groups["head"].Value + "\"" + Mask + "\"");
        result = SingleQuotedPair().Replace(result, m => m.Groups["value"].Length == 0 ? m.Value : m.Groups["head"].Value + "'" + Mask + "'");
        result = PlainPair().Replace(result, m => m.Groups["value"].Value == Mask ? m.Value : m.Groups["head"].Value + Mask);
        return result;
    }

    /// <summary>An address without its query and its password: what a log line of a call says of it (<c>/api/v1/stacks/x</c>, never <c>?token=</c>).</summary>
    public static string PathOf(Uri? uri)
    {
        if (uri is null)
        {
            return string.Empty;
        }

        return uri.IsAbsoluteUri ? uri.AbsolutePath : uri.OriginalString.Split('?', 2)[0];
    }
}

/// <summary>
/// The values MatOS unprotected while it runs (every secret on the volume passes <see cref="Security.ISecretProtector.Unprotect"/>): the log masks them
/// wherever they show up, also where no name says that they are secret (a command line, an error of an engine). Kept in memory only, at most
/// <see cref="Capacity"/> values.
/// </summary>
public static class LogSecrets
{
    /// <summary>Shorter values are not masked: a short value (<c>true</c>, <c>8080</c>) would mask ordinary words and numbers.</summary>
    public const int MinLength = 8;

    public const int Capacity = 4096;

    private static readonly ConcurrentDictionary<string, byte> Values = new(StringComparer.Ordinal);
    private static volatile string[] _snapshot = [];

    /// <summary>Remembers a secret (ignored when it is short or the list is full).</summary>
    public static void Remember(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length < MinLength || Values.Count >= Capacity)
        {
            return;
        }

        if (Values.TryAdd(value, 0))
        {
            // The longest first: a secret that contains another is masked whole.
            _snapshot = [.. Values.Keys.OrderByDescending(v => v.Length)];
        }
    }

    public static IReadOnlyCollection<string> Snapshot() => _snapshot;

    /// <summary>Forgets every value (the tests).</summary>
    public static void Clear()
    {
        Values.Clear();
        _snapshot = [];
    }
}
