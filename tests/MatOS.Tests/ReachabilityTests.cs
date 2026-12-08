using MatOS.Core.Integrations;

namespace MatOS.Tests;

/// <summary>The route of the free address while its direct way is not offered (<c>MatOS__ServicesDirectAvailable</c>, off until my.mattiverse.de is delegated).</summary>
public class ReachabilityTests
{
    private static ServicesResult<PortCheck> Open()
        => ServicesResult<PortCheck>.Of(new PortCheck("93.184.216.34", null, DateTime.UtcNow,
            [new PortState(80, PortState.Open, null, "caddy"), new PortState(443, PortState.Open, null, "caddy")]));

    [Fact]
    public void The_free_address_stays_in_the_tunnel_until_direct_is_available()
    {
        // Open ports with Matcad behind them: direct only once it is offered; a direct one goes back to the tunnel.
        Assert.Equal(DomainRoute.Tunnel, Reachability.RouteFor(Open(), DomainRoute.Tunnel, directAvailable: false));
        Assert.Equal(DomainRoute.Tunnel, Reachability.RouteFor(Open(), DomainRoute.Direct, directAvailable: false));
        Assert.Equal(DomainRoute.Direct, Reachability.RouteFor(Open(), DomainRoute.Tunnel, directAvailable: true));

        // A service that cannot be asked changes nothing, as before.
        var unreachable = new ServicesResult<PortCheck>(null, true, null, ServicesClient.UnreachableMessage);
        Assert.Equal(DomainRoute.Direct, Reachability.RouteFor(unreachable, DomainRoute.Direct, directAvailable: false));

        // An own domain keeps its direct way.
        Assert.Equal(DomainRoute.Direct, Reachability.DomainRouteFor(Open(), DomainRoute.Tunnel, DomainRoute.Auto, tunnelPossible: true));
    }

    private static PortCheck Check(string? ipv4, string? v4, string? v6, string? web = "caddy")
        => new(ipv4, "2001:db8::7", DateTime.UtcNow, [new PortState(80, v4, v6, web), new PortState(443, v4, v6, web)]);

    [Fact]
    public void Open_only_over_IPv6_is_not_open_for_every_visitor()
    {
        // DS-Lite: the service saw an IPv4 address, the ports answer only over IPv6. Visitors with IPv4 only would not reach the apps: not open, the tunnel.
        var dsLite = Check("93.184.216.34", "closed", PortState.Open);
        Assert.False(Reachability.WebOpen(dsLite));
        Assert.True(Reachability.OnlyIpv6(dsLite));
        Assert.Equal(DomainRoute.Tunnel, Reachability.DomainRouteFor(ServicesResult<PortCheck>.Of(dsLite), DomainRoute.Direct, DomainRoute.Auto, tunnelPossible: true));
        Assert.Equal(ReachCheck.Home, Reachability.StatusFor(ServicesResult<PortCheck>.Of(dsLite), DomainRoute.Direct));

        // Open over IPv4: open, whatever IPv6 says.
        Assert.True(Reachability.WebOpen(Check("93.184.216.34", PortState.Open, "closed")));
        Assert.False(Reachability.OnlyIpv6(Check("93.184.216.34", PortState.Open, PortState.Open)));

        // A connection without IPv4 at all (the service saw none): IPv6 is the way in.
        Assert.True(Reachability.WebOpen(Check(null, null, PortState.Open)));
        Assert.False(Reachability.OnlyIpv6(Check(null, null, PortState.Open)));

        // Closed on both, or something else than Caddy answers: neither.
        Assert.False(Reachability.OnlyIpv6(Check("93.184.216.34", "closed", "closed")));
        Assert.False(Reachability.OnlyIpv6(Check("93.184.216.34", "closed", PortState.Open, "nginx")));
    }

    [Fact]
    public void The_page_says_what_helps_behind_CGNAT_and_what_a_certificate_per_app_needs()
    {
        static MatOS.Web.Support.ReachView View(bool dns, bool cloud, bool direct, bool perApp = false, bool v6 = false)
            => new("domain", ReachCheck.Home, "s", DateTime.UtcNow, false, "nas.local", true, dns, DomainRoute.Direct, null, v6, cloud, direct, perApp);

        Assert.Contains("Mattiverse account", View(dns: true, cloud: false, direct: false).CgnatWay);
        Assert.Contains("choose MatOS takes care of it", View(dns: true, cloud: true, direct: true).CgnatWay);
        Assert.Contains("account of your DNS provider", View(dns: false, cloud: true, direct: false).CgnatWay);
        Assert.Contains("by itself at the next check", View(dns: true, cloud: true, direct: false).CgnatWay);

        // The certificates work without the ports only as one wildcard certificate through the DNS account.
        Assert.True(View(dns: true, cloud: false, direct: false).CertificatesWithoutPorts);
        Assert.False(View(dns: true, cloud: false, direct: false, perApp: true).CertificatesWithoutPorts);
        Assert.False(View(dns: false, cloud: false, direct: false).CertificatesWithoutPorts);
    }
}
