using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace MatOS.Core.Logging;

/// <summary>
/// Takes the secrets out of a text before it is written anywhere (the kept log, the console, the log of a job): the values of names that sound like a
/// secret (<c>password=</c>, <c>"token": "..."</c>, <c>X-Api-Key:</c>), Bearer and Basic credentials, the password in an address, a JSON web token, a private
/// key, the token of a shared link (<c>/s/&lt;token&gt;</c>), and every value MatOS ever unprotected (<see cref="LogSecrets"/>: the variables of the apps, the keys
/// of the engines). Pure apart from that list; docs/ARCHITECTURE.md "Logging".
/// <para>
/// The patterns run on text anyone can send (a path, a name), so none may take long: every run is bounded, the runs that cannot give back what they took
/// are atomic, a name is one bounded word that only counts when it is followed by <c>=</c> or <c>:</c> (whether it sounds secret is decided after the match),
/// the input is cut at <see cref="MaxInput"/>, and each pattern has a timeout: a text that still takes too long is left out instead of written unchecked.
/// </para>
/// </summary>
public static class LogRedactor
{
    /// <summary>What a secret becomes.</summary>
    public const string Mask = "***";

    /// <summary>Longer text is cut before it is checked.</summary>
    public const int MaxInput = 32_000;

    /// <summary>What a text becomes that could not be checked in time.</summary>
    public const string LeftOut = "(left out: it could not be checked for secrets in time)";

    private static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(250);

    /// <summary>The words that make a name secret (<c>MATDOCK_API_KEY</c>, <c>clientSecret</c>, <c>X-Api-Key</c>); a name is compared without case.</summary>
    private static readonly string[] SecretWords =
    [
        "password", "passwd", "pwd", "secret", "token", "apikey", "api_key", "api-key", "accesskey", "access_key", "access-key",
        "privatekey", "private_key", "private-key", "credential", "authorization", "cookie", "signature",
    ];

    // One word of a name: at most 64 letters, digits, _ . - ; atomic: the class holds neither = nor :, so a shorter word could not be followed by them either.
    private const string Name = @"(?<name>(?>[A-Za-z0-9_.-]{1,64}))";

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    // "name": "value" (JSON) and name="value".
    private static readonly Regex QuotedPair = new(Name + @"(?<sep>""?\s{0,4}[:=]\s{0,4})""(?<value>(?>(?:[^""\\]|\\.){0,1024}))""", Options, Timeout);

    // name='value' (an .env line: MatOS writes the values single-quoted).
    private static readonly Regex SingleQuotedPair = new(Name + @"(?<sep>\s{0,4}[:=]\s{0,4})'(?<value>(?>[^'\r\n]{0,1024}))'", Options, Timeout);

    // name= and name: (a header, a query string, an .env line, a command line): only the name and the sign. The value is read after it (MaskPlainPairs), so a
    // name that is not secret does not swallow its value, which may hold one that is (url=http://x?token=...).
    private static readonly Regex PlainHead = new(Name + @"\s{0,4}(?:=|:\s{0,4})", Options, Timeout);

    /// <summary>What ends the value of a plain pair besides white space: a quote, &amp; , ; or a closing bracket.</summary>
    private const string PlainValueEnds = "\"'&,;)]}";

    private const int MaxValue = 1024;

    private static readonly Regex SchemeCredential = new(@"\b(?<scheme>Bearer|Basic)\s{1,4}(?>[A-Za-z0-9._~+/=-]{6,4096})", Options, Timeout);

    // scheme://user:password@host; none of the classes holds the character that ends it, so each run is atomic.
    private static readonly Regex UrlPassword = new(@"(?<scheme>\b[a-z](?>[a-z0-9+.-]{0,20})://)(?<user>(?>[^/\s:@]{1,256})):(?>[^/\s@]{1,256})@", Options, Timeout);

    private static readonly Regex JsonWebToken = new(@"\beyJ(?>[A-Za-z0-9_-]{8,4096})\.(?>[A-Za-z0-9_-]{8,8192})\.(?>[A-Za-z0-9_-]{8,4096})", RegexOptions.CultureInvariant, Timeout);

    private static readonly Regex PrivateKey = new(@"-----BEGIN [A-Z ]{0,40}PRIVATE KEY-----[\s\S]*?(?:-----END [A-Z ]{0,40}PRIVATE KEY-----|$)", RegexOptions.CultureInvariant, Timeout);

    // The token of a shared link (/s/<uuid>): whoever has it sees the app.
    private static readonly Regex ShareLink = new(@"/s/(?>[0-9A-Fa-f-]{16,64})", RegexOptions.CultureInvariant, Timeout);

    /// <summary>The text without its secrets; the values of <see cref="LogSecrets"/> are masked as well.</summary>
    public static string Redact(string? text) => RedactOrdered(text, LogSecrets.Snapshot());

    /// <summary>The text without its secrets and without any of <paramref name="secrets"/> (values shorter than <see cref="LogSecrets.MinLength"/> are ignored; the longest first).</summary>
    public static string Redact(string? text, IReadOnlyCollection<string> secrets)
        => RedactOrdered(text, secrets.Count < 2 ? secrets : [.. secrets.OrderByDescending(s => s.Length)]);

    /// <summary>Whether a name holds a secret (<c>DB_PASSWORD</c>, <c>X-Api-Key</c>).</summary>
    public static bool IsSecretName(string name)
    {
        foreach (var word in SecretWords)
        {
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The same with <paramref name="secrets"/> already the longest first (<see cref="LogSecrets.Snapshot"/> is).</summary>
    private static string RedactOrdered(string? text, IReadOnlyCollection<string> secrets)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        var result = text.Length > MaxInput ? text[..MaxInput] + " ..." : text;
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

        try
        {
            result = PrivateKey.Replace(result, "-----PRIVATE KEY " + Mask + "-----");
            result = JsonWebToken.Replace(result, Mask);
            result = ShareLink.Replace(result, "/s/" + Mask);
            result = SchemeCredential.Replace(result, m => m.Groups["scheme"].Value + " " + Mask);
            result = UrlPassword.Replace(result, m => m.Groups["scheme"].Value + m.Groups["user"].Value + ":" + Mask + "@");
            result = QuotedPair.Replace(result, m => IsSecretName(m.Groups["name"].Value) && m.Groups["value"].Length > 0
                ? m.Groups["name"].Value + m.Groups["sep"].Value + "\"" + Mask + "\""
                : m.Value);
            result = SingleQuotedPair.Replace(result, m => IsSecretName(m.Groups["name"].Value) && m.Groups["value"].Length > 0
                ? m.Groups["name"].Value + m.Groups["sep"].Value + "'" + Mask + "'"
                : m.Value);
            return MaskPlainPairs(result);
        }
        catch (RegexMatchTimeoutException)
        {
            return LeftOut;
        }
    }

    /// <summary>The values of the plain pairs whose name is secret, masked: a value runs to white space or <see cref="PlainValueEnds"/>, at most <see cref="MaxValue"/> characters.</summary>
    private static string MaskPlainPairs(string text)
    {
        System.Text.StringBuilder? built = null;
        var copied = 0;
        var match = PlainHead.Match(text);
        while (match.Success)
        {
            var start = match.Index + match.Length;
            if (IsSecretName(match.Groups["name"].Value))
            {
                var end = start;
                while (end < text.Length && end - start < MaxValue && !char.IsWhiteSpace(text[end]) && PlainValueEnds.IndexOf(text[end]) < 0)
                {
                    end++;
                }

                if (end > start && !text.AsSpan(start, end - start).SequenceEqual(Mask))
                {
                    built ??= new System.Text.StringBuilder(text.Length);
                    built.Append(text, copied, start - copied).Append(Mask);
                    copied = end;
                    match = PlainHead.Match(text, end);
                    continue;
                }
            }

            match = match.NextMatch();
        }

        return built is null ? text : built.Append(text, copied, text.Length - copied).ToString();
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
