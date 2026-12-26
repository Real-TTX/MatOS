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

    [Theory]
    // One name of this computer: the page, the sign-in and the app.
    [InlineData("127.0.0.1", "http://127.0.0.1:2300", "127.0.0.1")]
    [InlineData("localhost", "http://localhost:2300", "localhost")]
    // The browser came by the other name: MatIdentity knows the app only at its own (redirect_uri), and the answer of the sign-in would not find its cookie.
    [InlineData("127.0.0.1", "http://localhost:2300", "localhost")]
    [InlineData("localhost", "http://127.0.0.1:2300", "127.0.0.1")]
    [InlineData("[::1]", "http://127.0.0.1:2300", "127.0.0.1")]
    // An app without the one sign-in, or no MatIdentity: where the person is.
    [InlineData("127.0.0.1", null, "127.0.0.1")]
    [InlineData("localhost", "", "localhost")]
    // Another device never gets a name that only this computer knows, and this computer keeps its name when the sign-in is under a domain.
    [InlineData("192.168.1.20", "http://127.0.0.1:2300", "192.168.1.20")]
    [InlineData("nas.local", "http://localhost:2300", "nas.local")]
    [InlineData("127.0.0.1", "https://matidentity.example.org", "127.0.0.1")]
    public void Without_an_address_in_the_settings_an_app_opens_at_the_name_its_sign_in_has(string browser, string? signIn, string host)
        => Assert.Equal(host, AppAddresses.OpenHost(null, browser, signIn));

    [Fact]
    public void The_address_of_the_settings_wins_over_every_name()
    {
        Assert.Equal("nas.local", AppAddresses.OpenHost(" nas.local ", "127.0.0.1", "http://localhost:2300"));
        Assert.Equal("nas.local", AppAddresses.OpenHost("nas.local", "192.168.1.20", null));
    }

    [Theory]
    [InlineData("localhost", true)]
    [InlineData("LocalHost", true)]
    [InlineData("matos.localhost", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("[::1]", true)]
    [InlineData("::1", true)]
    [InlineData("nas.local", false)]
    [InlineData("192.168.1.20", false)]
    [InlineData("mylocalhost", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_this_computer_knows_its_loopback_names(string? host, bool local)
        => Assert.Equal(local, AppAddresses.IsThisMachine(host));

    [Fact]
    public void Another_proxy_of_the_store_gets_no_route_of_its_own()
    {
        var npm = new InstalledApp { Slug = "npm", CatalogId = "nginx-proxy-manager", Role = AppRoles.Proxy, UiService = "app", UiPort = 81, HostPort = 81 };
        Assert.False(ProxyPublisher.HasOwnRoute(npm));
        Assert.Equal(["http://localhost:81"], AppAddresses.For(npm, "anna.my.mattiverse.de", proxyActive: true, publicHost: null));
    }
}
