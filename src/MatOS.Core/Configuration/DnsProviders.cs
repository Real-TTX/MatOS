namespace MatOS.Core.Configuration;

/// <summary>One credential field of a DNS provider (what the wizard asks for).</summary>
public sealed record DnsField(string Key, string Label, bool Secret, string MatcadKey);

/// <summary>
/// How long Caddy waits before it checks that the TXT record of the DNS challenge is out (<see cref="DelaySeconds"/>) and how long it checks
/// (<see cref="TimeoutSeconds"/>); Matcad's settings <c>acmePropagationDelaySeconds</c> and <c>acmePropagationTimeoutSeconds</c>. 0 is Caddy's default (no wait,
/// two minutes of checks).
/// </summary>
public sealed record DnsPropagation(int DelaySeconds, int TimeoutSeconds)
{
    /// <summary>Caddy's own default: what a provider whose records are out within seconds needs.</summary>
    public static readonly DnsPropagation Default = new(0, 0);

    public bool IsDefault => DelaySeconds == 0 && TimeoutSeconds == 0;

    /// <summary>At least as patient as <paramref name="other"/> (a longer wait set by hand in Matcad is never cut short).</summary>
    public bool Covers(DnsPropagation other) => DelaySeconds >= other.DelaySeconds && TimeoutSeconds >= other.TimeoutSeconds;
}

/// <summary>
/// A DNS provider that both Matcad (certificates through the DNS challenge) and Matddns (the records) support. <see cref="Propagation"/> is how long its name
/// servers take to publish a record (Matcad's settings, <see cref="DnsPropagation"/>); <see cref="Note"/> what the forms tell about it, or null.
/// </summary>
public sealed record DnsProvider(string Id, string Name, string MatcadType, string MatddnsKind, string MatddnsSettings, IReadOnlyList<DnsField> Fields)
{
    public DnsPropagation Propagation { get; init; } = DnsPropagation.Default;

    public string? Note { get; init; }
}

/// <summary>
/// The DNS providers that work in both Matcad and Matddns. The wizard asks for the account once; MatOS hands it to Matcad
/// (to issue certificates without port 80) and to Matddns (to keep the records on the home IP).
/// </summary>
public static class DnsProviders
{
    /// <summary>The highest TTL of a zone that still lets a new address arrive in time (Matddns reports the zone's TTL; above it MatOS warns).</summary>
    public const int MaxZoneTtl = 3600;

    public static readonly IReadOnlyList<DnsProvider> All =
    [
        new("cloudflare", "Cloudflare", "cloudflare", "Cloudflare", "cloudflare",
            [new DnsField("apiToken", "API token (permission Zone.DNS edit)", true, "api_token")]),
        new("hetzner", "Hetzner DNS", "hetzner", "Hetzner", "hetzner",
            [new DnsField("apiToken", "API token", true, "api_token")]),
        new("netcup", "Netcup", "netcup", "Netcup", "netcup",
            [
                new DnsField("customerNumber", "Customer number", false, "customer_number"),
                new DnsField("apiKey", "API key", true, "api_key"),
                new DnsField("apiPassword", "API password", true, "api_password"),
            ])
        {
            // Netcup's name servers publish a change only every 10 to 20 minutes (caddy-dns/netcup: propagation_delay 600s, propagation_timeout 900s); with
            // Caddy's two minutes the first certificate would never come.
            Propagation = new DnsPropagation(600, 900),
            Note = "Set the TTL of your zone to 300 seconds in Netcup's CCP (Domains, DNS): with Netcup's default of a day, a new internet address reaches the "
                + "visitors only the next day. Netcup publishes a change only every 10 to 20 minutes, so the first certificate for all apps takes up to 20 minutes.",
        },
    ];

    public static DnsProvider? Find(string? id) => All.FirstOrDefault(p => p.Id.Equals(id, StringComparison.OrdinalIgnoreCase));

    /// <summary>The credentials in the field names Matcad's <c>/providers</c> API expects.</summary>
    public static Dictionary<string, string> ToMatcad(DnsProvider provider, IReadOnlyDictionary<string, string> credentials)
        => provider.Fields.ToDictionary(f => f.MatcadKey, f => credentials.GetValueOrDefault(f.Key, string.Empty));

    /// <summary>
    /// What Matcad's propagation settings should be, or null to leave them as they are: the waits of the provider whose account Matcad uses for the certificates
    /// (<paramref name="provider"/>, null for none or the DNS challenge of MatOS Services) unless Matcad already waits at least as long; back to Caddy's default
    /// only when the settings are exactly the waits of a provider MatOS knows (MatOS set them, the account changed), never what a person set in Matcad.
    /// </summary>
    public static DnsPropagation? PropagationChange(DnsPropagation current, DnsProvider? provider)
    {
        var wanted = provider?.Propagation ?? DnsPropagation.Default;
        if (!wanted.IsDefault)
        {
            return current.Covers(wanted) ? null : new DnsPropagation(Math.Max(current.DelaySeconds, wanted.DelaySeconds), Math.Max(current.TimeoutSeconds, wanted.TimeoutSeconds));
        }

        return !current.IsDefault && All.Any(p => !p.Propagation.IsDefault && p.Propagation == current) ? DnsPropagation.Default : null;
    }
}
