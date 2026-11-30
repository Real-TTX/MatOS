using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatOS.Core.Configuration;

namespace MatOS.Core.Integrations;

/// <summary>
/// The credential of the free address for the DNS challenge of MatOS Services (docs/ARCHITECTURE.md "The free address", docs/SERVICES.md "One certificate for
/// a free address"): asked from the service once, kept protected (<see cref="SecretKey"/>) with the hash of the key of the name it was made for, and given to
/// Matcad as a provider of type <see cref="MatcadType"/> (Caddy's <c>acmedns</c> module). A new key of the name (it was used again, moved, claimed) or another
/// name asks the service for a new one. It may only set the TXT record <c>_acme-challenge.&lt;name&gt;.&lt;zone&gt;</c>, never the mode or the tunnel.
/// </summary>
public sealed class HostedCertificates(SystemConfigService config, ServicesClient services)
{
    /// <summary>The protected secret it is kept in (<see cref="SystemConfig.ProtectedSecrets"/>); it goes with the free address.</summary>
    public const string SecretKey = "hosted.acme";

    /// <summary>Matcad's provider type for it (its id is the Caddy module).</summary>
    public const string MatcadType = "acmedns";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The credentials for Matcad (<c>server_url</c>, <c>username</c>, <c>password</c>, <c>subdomain</c>), asked from the service when there is none for the
    /// name and key of now; null without a free address or when the service gives none (it says why in <paramref name="log"/>).
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>?> CredentialsAsync(Action<string> log, CancellationToken ct = default)
    {
        if ((await config.GetAsync(ct)).Hosted is not { } hosted || await config.GetHostedKeyAsync(ct) is not { } key)
        {
            return null;
        }

        var forKey = HashOf(key);
        var stored = Read(await config.GetSecretAsync(SecretKey, ct));
        if (stored is null || stored.ForKey != forKey || !string.Equals(stored.Subdomain, hosted.Name, StringComparison.Ordinal))
        {
            var issued = await services.IssueAcmeAsync(key, ct);
            if (!issued.Ok)
            {
                log($"MatOS Services gives no credential for the DNS challenge: {issued.Message}");
                return null;
            }

            var acme = issued.Value!;
            stored = new Stored(acme.ServerUrl, acme.Username, acme.Password, acme.Subdomain, forKey);
            await config.SetSecretAsync(SecretKey, JsonSerializer.Serialize(stored, Json), ct);
        }

        return ToMatcad(stored);
    }

    /// <summary>The credential in the fields of Matcad's provider type (those of Caddy's <c>acmedns</c> module).</summary>
    public static Dictionary<string, string> ToMatcad(HostedAcme acme) => ToMatcad(new Stored(acme.ServerUrl, acme.Username, acme.Password, acme.Subdomain, ""));

    /// <summary>The SHA-256 of the key of the name (hex): which key the credential was made for, without keeping the key twice.</summary>
    public static string HashOf(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static Dictionary<string, string> ToMatcad(Stored stored) => new()
    {
        ["server_url"] = stored.ServerUrl,
        ["username"] = stored.Username,
        ["password"] = stored.Password,
        ["subdomain"] = stored.Subdomain,
    };

    private static Stored? Read(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Stored>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What is kept: the credential and the hash of the key of the name it was made for.</summary>
    private sealed record Stored(string ServerUrl, string Username, string Password, string Subdomain, string ForKey);
}
