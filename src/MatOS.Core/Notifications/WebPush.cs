using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Notifications;

/// <summary>How a push message went: delivered to the push service, the browser is gone (404/410: the subscription goes), or it failed this time.</summary>
public enum PushOutcome
{
    Sent,
    Gone,
    Failed,
}

/// <summary>
/// Web Push without a library (docs/ARCHITECTURE.md "Notifications"): the message encrypted for the browser (RFC 8291, <c>aes128gcm</c> of RFC 8188) and signed
/// by MatOS with VAPID (RFC 8292, ES256). The pure parts are static and tested; <see cref="WebPushSender"/> sends.
/// </summary>
public static class WebPush
{
    /// <summary>The record size of the one record a message is.</summary>
    public const int RecordSize = 4096;

    /// <summary>The largest message a push service takes (4096 bytes of the record, less its header and the tag).</summary>
    public const int MaxPayload = 3993;

    /// <summary>A new VAPID key pair: the private key (PKCS#8, base64) to keep, the public key (the uncompressed point, base64url) for the browsers.</summary>
    public static (string PrivatePkcs8, string PublicKey) NewVapidKeys()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (Convert.ToBase64String(key.ExportPkcs8PrivateKey()), NotifyTokens.Base64Url(PublicPoint(key.ExportParameters(false))));
    }

    /// <summary>The public key of a stored private key (base64url of the uncompressed point).</summary>
    public static string PublicKeyOf(string privatePkcs8)
    {
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(privatePkcs8), out _);
        return NotifyTokens.Base64Url(PublicPoint(key.ExportParameters(false)));
    }

    /// <summary>
    /// The header <c>Authorization: vapid t=&lt;JWT&gt;, k=&lt;public key&gt;</c> for a push service: the JWT names the origin of <paramref name="endpoint"/>, ends after
    /// 12 hours and names who sends (<paramref name="subject"/>: <c>mailto:</c> or an https address).
    /// </summary>
    public static string VapidHeader(string endpoint, string privatePkcs8, string subject, DateTimeOffset now)
    {
        var uri = new Uri(endpoint);
        var audience = uri.GetLeftPart(UriPartial.Authority);
        var header = NotifyTokens.Base64Url("{\"typ\":\"JWT\",\"alg\":\"ES256\"}"u8);
        var claims = NotifyTokens.Base64Url(JsonSerializer.SerializeToUtf8Bytes(new { aud = audience, exp = now.AddHours(12).ToUnixTimeSeconds(), sub = subject }));
        var signed = header + "." + claims;
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(Convert.FromBase64String(privatePkcs8), out _);
        var signature = key.SignData(Encoding.ASCII.GetBytes(signed), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return $"vapid t={signed}.{NotifyTokens.Base64Url(signature)}, k={NotifyTokens.Base64Url(PublicPoint(key.ExportParameters(false)))}";
    }

    /// <summary>
    /// The body of a push message for a browser (RFC 8291): <paramref name="payload"/> encrypted for its key <paramref name="uaPublic"/> (65 bytes) and its
    /// secret <paramref name="authSecret"/> (16 bytes), with a key pair of this message (<paramref name="serverKey"/>) and a <paramref name="salt"/> of 16 bytes.
    /// </summary>
    public static byte[] Encrypt(ReadOnlySpan<byte> payload, byte[] uaPublic, byte[] authSecret, ECDiffieHellman serverKey, byte[] salt)
    {
        if (payload.Length > MaxPayload)
        {
            throw new ArgumentException("The message is too long for a push service.", nameof(payload));
        }

        if (uaPublic.Length != 65 || uaPublic[0] != 0x04 || authSecret.Length < 16 || salt.Length != 16)
        {
            throw new ArgumentException("The keys of the browser are not usable.");
        }

        var asPublic = PublicPoint(serverKey.ExportParameters(false));
        using var browser = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = uaPublic[1..33], Y = uaPublic[33..65] },
        });
        var ecdhSecret = serverKey.DeriveRawSecretAgreement(browser.PublicKey);

        // RFC 8291 3.3/3.4: the key of the browser and this message into IKM, then RFC 8188's key and nonce from the salt.
        var prkKey = HMACSHA256.HashData(authSecret, ecdhSecret);
        var keyInfo = Concat(Encoding.ASCII.GetBytes("WebPush: info\0"), uaPublic, asPublic, [0x01]);
        var ikm = HMACSHA256.HashData(prkKey, keyInfo);
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, Concat(Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"), [0x01]))[..16];
        var nonce = HMACSHA256.HashData(prk, Concat(Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"), [0x01]))[..12];

        // One record: the message and the delimiter 0x02 of the last record, no padding.
        var plain = new byte[payload.Length + 1];
        payload.CopyTo(plain);
        plain[^1] = 0x02;
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Encrypt(nonce, plain, cipher, tag);
        }

        var head = new byte[16 + 4 + 1];
        salt.CopyTo(head, 0);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(16), RecordSize);
        head[20] = (byte)asPublic.Length;
        return Concat(head, asPublic, cipher, tag);
    }

    /// <summary>Whether the endpoint a browser gave may be called: https, a name (no address of this network, no localhost), at most 1000 characters.</summary>
    public static bool UsableEndpoint(string? endpoint)
    {
        if (endpoint is not { Length: > 0 and <= 1000 } || !Uri.TryCreate(endpoint, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        return uri.HostNameType == UriHostNameType.Dns && !uri.IsLoopback && uri.Host.Contains('.', StringComparison.Ordinal)
               && !uri.Host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) && !uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
               && string.IsNullOrEmpty(uri.UserInfo);
    }

    /// <summary>The bytes of base64url (with or without padding); null when it is not.</summary>
    public static byte[]? FromBase64Url(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var s = text.Trim().Replace('-', '+').Replace('_', '/');
        s = s.PadRight(s.Length + (4 - s.Length % 4) % 4, '=');
        try
        {
            return Convert.FromBase64String(s);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The uncompressed point 0x04 || X || Y of a P-256 key.</summary>
    public static byte[] PublicPoint(ECParameters parameters) => Concat([0x04], parameters.Q.X!, parameters.Q.Y!);

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        var at = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, at);
            at += part.Length;
        }

        return result;
    }
}

/// <summary>Sends push messages to the browsers of the people, with the VAPID key of MatOS (made once, kept protected in <c>system.json</c>).</summary>
public sealed class WebPushSender
{
    public const string HttpClientName = "webpush";
    public const string SecretKey = "vapid";

    private readonly SystemConfigService _config;
    private readonly IHttpClientFactory _http;

    private readonly ILogger<WebPushSender> _logger;

    public WebPushSender(SystemConfigService config, IHttpClientFactory http, ILogger<WebPushSender> logger)
    {
        _logger = logger;
        _config = config;
        _http = http;
    }

    /// <summary>The public key the browsers subscribe with (base64url).</summary>
    public async Task<string> PublicKeyAsync(CancellationToken ct) => WebPush.PublicKeyOf(await PrivateKeyAsync(ct));

    /// <summary>Sends one message (JSON: title, body, url, tag) to one browser.</summary>
    public async Task<PushOutcome> SendAsync(PushSubscription subscription, object message, CancellationToken ct)
    {
        var uaPublic = WebPush.FromBase64Url(subscription.P256dh);
        var auth = WebPush.FromBase64Url(subscription.Auth);
        if (!WebPush.UsableEndpoint(subscription.Endpoint) || uaPublic is not { Length: 65 } || auth is not { Length: >= 16 })
        {
            return PushOutcome.Gone;
        }

        var config = await _config.GetAsync(ct);
        var subject = !string.IsNullOrWhiteSpace(config.AdminEmail)
            ? "mailto:" + config.AdminEmail.Trim()
            : !string.IsNullOrWhiteSpace(config.BaseDomain) ? "https://" + Integrations.ProxyPublisher.SelfHost(config.BaseDomain) : "mailto:notifications@mattiverse.de";
        var privateKey = await PrivateKeyAsync(ct);

        byte[] body;
        using (var serverKey = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256))
        {
            body = WebPush.Encrypt(JsonSerializer.SerializeToUtf8Bytes(message), uaPublic, auth, serverKey, RandomNumberGenerator.GetBytes(16));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, subscription.Endpoint) { Content = new ByteArrayContent(body) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        request.Content.Headers.ContentEncoding.Add("aes128gcm");
        request.Headers.TryAddWithoutValidation("TTL", "86400");
        request.Headers.TryAddWithoutValidation("Urgency", "normal");
        request.Headers.TryAddWithoutValidation("Authorization", WebPush.VapidHeader(subscription.Endpoint, privateKey, subject, DateTimeOffset.UtcNow));
        try
        {
            using var client = _http.CreateClient(HttpClientName);
            client.Timeout = TimeSpan.FromSeconds(10);
            using var response = await client.SendAsync(request, ct);
            return response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone ? PushOutcome.Gone
                : response.IsSuccessStatusCode ? PushOutcome.Sent : PushOutcome.Failed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "A push message could not be delivered to the push service");
            return PushOutcome.Failed;
        }
    }

    private Task<string> PrivateKeyAsync(CancellationToken ct) => _config.GetOrCreateSecretAsync(SecretKey, () => WebPush.NewVapidKeys().PrivatePkcs8, ct);
}
