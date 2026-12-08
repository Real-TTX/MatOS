using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Support;

/// <summary>
/// What the pages show of the reachability (<c>_Reach</c>, <c>GET /api/reach</c>): one status in plain words, and for an own domain that is reached only at home
/// the way to change that (the ports on the router). The route (direct or the tunnel) is a detail: only <c>Details</c> of Settings, Address names it.
/// </summary>
public sealed record ReachView(
    string Kind,
    string Status,
    string Sentence,
    DateTime? CheckedAt,
    bool Checking,
    string? Lan,
    bool Forwarding,
    bool DnsAccount,
    string Route,
    string? TunnelName,
    bool OnlyIpv6 = false,
    bool CloudLinked = false,
    bool PolicyDirect = false,
    bool CertificatePerApp = false)
{
    public const string Free = "free";
    public const string Domain = "domain";
    public const string Home = "home";

    /// <summary>The sentence while the first check has not been made.</summary>
    public const string Pending = "MatOS checks whether your apps can be reached from the internet ...";

    public static async Task<ReachView> BuildAsync(SystemConfig config, MatOSDbContext db, CancellationToken ct)
    {
        var kind = config.UsesHostedAddress ? Free : string.IsNullOrWhiteSpace(config.BaseDomain) ? Home : Domain;
        var checking = await db.Jobs.AsNoTracking().AnyAsync(j => j.Title == AppJobs.CheckReachTitle && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running), ct);
        var status = config.Reach?.Status ?? ReachCheck.Unknown;
        var route = config.UsesHostedAddress
            ? (config.Hosted!.IsDirect ? DomainRoute.Direct : DomainRoute.Tunnel)
            : config.UsesDomainTunnel ? DomainRoute.Tunnel : DomainRoute.Direct;
        return new ReachView(
            kind,
            status,
            config.Reach is null ? Pending : Reachability.Sentence(status),
            config.Reach?.CheckedAt,
            checking,
            config.PublicHost,
            kind == Domain && config.Reach?.Status == ReachCheck.Home,
            config.Dns.IsConfigured,
            route,
            config.Hosted?.Address,
            config.Reach?.OnlyIpv6 == true,
            config.Cloud is not null,
            DomainRoute.NormalizePolicy(config.RoutePolicy) == DomainRoute.Direct,
            config.Dns.IsConfigured && config.Certificates == MatOS.Core.Setup.CertificateMode.PerApp);
    }

    /// <summary>
    /// The certificates work without forwarding: one wildcard certificate through the DNS account (the DNS challenge). One certificate per app (or none
    /// without a DNS account) needs the ports 80 or 443 from outside too.
    /// </summary>
    public bool CertificatesWithoutPorts => DnsAccount && !CertificatePerApp;

    /// <summary>
    /// What to do when forwarding cannot help (CGNAT, DS-Lite: no IPv4 address of your own), in one sentence: the tunnel of MatOS Services works behind it.
    /// </summary>
    public string CgnatWay => (DnsAccount, CloudLinked, PolicyDirect) switch
    {
        (false, false, _) => "The tunnel of MatOS Services works behind it: it needs the account of your DNS provider (Settings, General) and your Mattiverse account (Settings, Address). Or ask your provider for a public IPv4 address.",
        (false, true, _) => "The tunnel of MatOS Services works behind it: it needs the account of your DNS provider (Settings, General). Or ask your provider for a public IPv4 address.",
        (true, false, _) => "The tunnel of MatOS Services works behind it: sign in with your Mattiverse account in Settings, Address, and MatOS uses the tunnel by itself. Or ask your provider for a public IPv4 address.",
        (true, true, true) => "The tunnel of MatOS Services works behind it: choose MatOS takes care of it in Settings, Address. Or ask your provider for a public IPv4 address.",
        _ => "The tunnel of MatOS Services works behind it, and MatOS switches to it by itself at the next check.",
    };

    /// <summary>The tone of the status: success from anywhere, warning at home, info otherwise.</summary>
    public string Tone => Status switch
    {
        ReachCheck.Anywhere when CheckedAt is not null => "success",
        ReachCheck.Home => "warning",
        _ => "info",
    };

    /// <summary>The route in words, for the details of Settings, Address.</summary>
    public string RouteText => Route == DomainRoute.Tunnel
        ? $"Through the tunnel of MatOS Services{(TunnelName is null ? string.Empty : $" ({TunnelName})")}: works without router settings."
        : "Directly: your router forwards the ports 80 and 443 to this computer.";
}
