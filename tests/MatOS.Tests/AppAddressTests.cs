using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;

namespace MatOS.Tests;

/// <summary>Where a browser opens an app (<see cref="AppAddresses.For"/>): the route under the domain, else this host and its port; Matcad has both.</summary>
public class AppAddressTests
{
    private static InstalledApp Matcad() => new() { Slug = "matcad", CatalogId = EngineIds.Matcad, Role = AppRoles.Proxy, UiService = "matcad", UiPort = 4433, HostPort = 4433 };

    private static InstalledApp App() => new() { Slug = "matdo", CatalogId = "matdo", Role = "app", UiService = "web", UiPort = 6006, HostPort = 8105 };

    [Fact]
    public void An_app_under_a_domain_has_its_route_only()
    {
        Assert.Equal(["https://matdo.anna.my.mattiverse.de"], AppAddresses.For(App(), "anna.my.mattiverse.de", proxyActive: true, publicHost: null));
    }

    [Fact]
    public void Matcad_under_a_domain_has_its_own_route_first_and_keeps_its_port()
    {
        // Through the tunnel of a free address only the route reaches it; the port is the way in when the routes are broken.
        Assert.Equal(["https://matcad.anna.my.mattiverse.de", "http://server3:4433"],
            AppAddresses.For(Matcad(), "anna.my.mattiverse.de", proxyActive: true, publicHost: "server3"));
        Assert.True(ProxyPublisher.HasOwnRoute(Matcad()));
    }

    [Fact]
    public void Without_a_domain_every_app_and_Matcad_open_at_their_port()
    {
        Assert.Equal(["http://localhost:4433"], AppAddresses.For(Matcad(), null, proxyActive: false, publicHost: null));
        Assert.Equal(["http://localhost:4433"], AppAddresses.For(Matcad(), "anna.my.mattiverse.de", proxyActive: false, publicHost: null));
        Assert.Equal(["http://pc:8105"], AppAddresses.For(App(), null, proxyActive: false, publicHost: "pc"));
    }

    [Fact]
    public void Another_proxy_of_the_store_gets_no_route_of_its_own()
    {
        var npm = new InstalledApp { Slug = "npm", CatalogId = "nginx-proxy-manager", Role = AppRoles.Proxy, UiService = "app", UiPort = 81, HostPort = 81 };
        Assert.False(ProxyPublisher.HasOwnRoute(npm));
        Assert.Equal(["http://localhost:81"], AppAddresses.For(npm, "anna.my.mattiverse.de", proxyActive: true, publicHost: null));
    }
}
