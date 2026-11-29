using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Integrations;
using MatOS.Core.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>
/// The free name of the first start (<see cref="HostedAddressService.ReserveAsync"/>): the test reserves it before the person confirms the way, without making it
/// the address of the apps; another name of the same unfinished first start gives the first one back. Against an address service in memory.
/// </summary>
public class HostedAddressTests
{
    [Fact]
    public async Task ReserveAsync_does_not_change_the_base_domain_or_the_DNS_account()
    {
        var (service, config, services) = Create();
        await config.SetDnsAsync("cloudflare", null, new Dictionary<string, string?> { ["apiToken"] = "token" });
        await config.UpdateAsync(c => c.BaseDomain = "example.com");

        var reserved = await service.ReserveAsync("Anna");

        Assert.True(reserved.Ok);
        var stored = await config.GetAsync();
        Assert.Equal("anna", stored.Hosted!.Name);
        Assert.Equal("example.com", stored.BaseDomain);
        Assert.Equal("cloudflare", stored.Dns.Provider);
        Assert.False(stored.UsesHostedAddress);
        Assert.Equal("anna-key", await config.GetHostedKeyAsync());
        Assert.Equal(["POST /api/v1/installation/addresses"], services.Requests);
        Assert.Equal("Bearer mvi_cloud", services.Authorizations[0]);
    }

    [Fact]
    public async Task The_same_name_again_is_not_registered_twice()
    {
        var (service, _, services) = Create();

        await service.ReserveAsync("anna");
        var again = await service.ReserveAsync("anna");

        Assert.True(again.Ok);
        Assert.Equal("anna", again.Value!.Name);
        Assert.Single(services.Requests);
    }

    [Fact]
    public async Task A_second_name_in_an_unfinished_first_start_gives_the_first_back()
    {
        var (service, config, services) = Create();

        await service.ReserveAsync("anna");
        var bob = await service.ReserveAsync("bob");

        Assert.True(bob.Ok);
        Assert.Equal("bob", (await config.GetAsync()).Hosted!.Name);
        Assert.Equal(["POST /api/v1/installation/addresses", "DELETE /api/v1/instance", "POST /api/v1/installation/addresses"], services.Requests);
        Assert.Equal("Bearer anna-key", services.Authorizations[1]);
        Assert.Equal("bob-key", await config.GetHostedKeyAsync());
    }

    [Fact]
    public async Task After_the_first_start_a_second_name_is_refused()
    {
        var (service, config, services) = Create();
        await service.ReserveAsync("anna");
        await config.UpdateAsync(c => c.WizardCompleted = true);

        var bob = await service.ReserveAsync("bob");

        Assert.False(bob.Ok);
        Assert.Equal("exists", bob.Error);
        Assert.Equal("anna", (await config.GetAsync()).Hosted!.Name);
        Assert.DoesNotContain("DELETE /api/v1/instance", services.Requests);
    }

    [Fact]
    public async Task RegisterAsync_still_makes_the_name_the_address_of_the_apps()
    {
        var (service, config, _) = Create();
        await config.SetDnsAsync("cloudflare", null, new Dictionary<string, string?> { ["apiToken"] = "token" });

        var registered = await service.RegisterAsync("anna");

        Assert.True(registered.Ok);
        var stored = await config.GetAsync();
        Assert.Equal("anna.my.mattiverse.de", stored.BaseDomain);
        Assert.True(stored.UsesHostedAddress);
        Assert.Equal("none", stored.Dns.Provider);
        Assert.Equal("exists", (await service.RegisterAsync("bob")).Error);
    }

    [Fact]
    public async Task Without_a_mattiverse_account_no_name_is_asked_for()
    {
        var (service, config, services) = Create(linked: false);
        var result = await service.ReserveAsync("anna");
        Assert.False(result.Ok);
        Assert.Equal("account", result.Error);
        Assert.Contains("Mattiverse account", result.Message, StringComparison.Ordinal);
        Assert.Empty(services.Requests);
        Assert.Null((await config.GetAsync()).Hosted);
    }

    [Fact]
    public async Task Linking_stores_the_key_and_claims_the_address_of_before()
    {
        var (_, config, services) = Create(linked: false);
        await config.SetHostedAsync(new HostedAddress { Name = "old", Mode = HostedAddress.Tunnel, RegisteredAt = DateTime.UtcNow }, "mos_old");
        var state = new CloudLinkState();
        var client = new ServicesClient(new Factory(services), Options.Create(new MatOSOptions { ServicesUrl = "https://services.test/" }));
        var cloud = new CloudLinkService(config, client, state, NullLogger<CloudLinkService>.Instance);

        var start = await cloud.StartAsync();
        Assert.Equal("pending", start.State);
        Assert.Equal("BCDF-GHJK", start.UserCode);
        Assert.Equal("https://services.test/link?code=BCDF-GHJK", start.VerificationUriComplete);
        Assert.Equal("pending", (await cloud.PollAsync()).State);

        services.Approved = true;
        state.Pending!.PolledAt = DateTime.UtcNow.AddMinutes(-1);
        var linked = await cloud.PollAsync();
        Assert.Equal("linked", linked.State);
        Assert.Equal("anna@example.com", linked.Email);
        var stored = (await config.GetAsync()).Cloud!;
        Assert.Equal("Home", stored.Label);
        Assert.NotEqual("mvi_cloud", stored.Key);
        Assert.Equal("mvi_cloud", await config.GetCloudKeyAsync());
        Assert.Contains("POST /api/v1/installation/claim", services.Requests);
        Assert.Equal("{\"key\":\"mos_old\"}", services.Bodies[services.Requests.IndexOf("POST /api/v1/installation/claim")]);
        Assert.Equal("mos_old", await config.GetServicesKeyAsync());
        Assert.Null(state.Pending);
    }

    [Fact]
    public async Task A_key_the_cloud_refuses_ends_the_link()
    {
        var (_, config, services) = Create();
        services.RefuseInstallation = true;
        var cloud = new CloudLinkService(config, new ServicesClient(new Factory(services), Options.Create(new MatOSOptions { ServicesUrl = "https://services.test/" })),
            new CloudLinkState(), NullLogger<CloudLinkService>.Instance);
        Assert.Null(await cloud.RefreshAsync());
        Assert.Null((await config.GetAsync()).Cloud);
        Assert.Null(await config.GetServicesKeyAsync());
    }

    [Fact]
    public async Task An_invalid_name_is_answered_without_asking()
    {
        var (service, _, services) = Create();
        var result = await service.ReserveAsync("a_b");
        Assert.Equal("invalid", result.Error);
        Assert.Empty(services.Requests);
    }

    // ------------------------------------------------------------------ the parts

    /// <param name="linked">This MatOS is linked to a Mattiverse account (a name comes from the account).</param>
    private static (HostedAddressService Service, SystemConfigService Config, FakeServices Services) Create(bool linked = true)
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        var config = new SystemConfigService(new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance),
            new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
        if (linked)
        {
            config.SetCloudAsync(new CloudLink { Email = "anna@example.com", Label = "Home", InstallationId = 1, LinkedAt = DateTime.UtcNow }, "mvi_cloud").GetAwaiter().GetResult();
        }

        var options = Options.Create(new MatOSOptions { ServicesUrl = "https://services.test/" });
        var fake = new FakeServices();
        var services = new ServicesClient(new Factory(fake), options);
        var matddns = new MatddnsClient(new NoEngine(), new Factory(fake));
        var tunnel = new TunnelClient(config, options, null!, NullLogger<TunnelClient>.Instance);
        return (new HostedAddressService(config, services, matddns, tunnel, NullLogger<HostedAddressService>.Instance, options), config, fake);
    }

    /// <summary>The address service: a registration answers with the name and a key of its own, giving a name back answers with nothing.</summary>
    private sealed class FakeServices : HttpMessageHandler
    {
        public List<string> Requests { get; } = new();

        public List<string?> Authorizations { get; } = new();

        public List<string?> Bodies { get; } = new();

        /// <summary>The person approved the link: the next poll gets the key.</summary>
        public bool Approved { get; set; }

        /// <summary>The cloud does not know the key of the installation (401).</summary>
        public bool RefuseInstallation { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method.Method} {request.RequestUri!.AbsolutePath}");
            Authorizations.Add(request.Headers.Authorization?.ToString());
            Bodies.Add(request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken));
            var body = "{}";
            var path = request.RequestUri.AbsolutePath;
            if (path == "/api/v1/link")
            {
                body = new JsonObject
                {
                    ["deviceCode"] = "device-code-of-the-test", ["userCode"] = "BCDF-GHJK", ["verificationUri"] = "https://services.test/link",
                    ["verificationUriComplete"] = "https://services.test/link?code=BCDF-GHJK", ["expiresIn"] = 900, ["interval"] = 5,
                }.ToJsonString();
            }
            else if (path == "/api/v1/link/token")
            {
                if (!Approved)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("{\"error\":\"authorization-pending\"}", Encoding.UTF8, "application/json") };
                }

                body = new JsonObject { ["key"] = "mvi_cloud", ["email"] = "anna@example.com", ["installation"] = new JsonObject { ["id"] = 7, ["label"] = "Home" } }.ToJsonString();
            }
            else if (path == "/api/v1/installation" && RefuseInstallation)
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized);
            }

            if (request.Method == HttpMethod.Post && request.RequestUri.AbsolutePath == "/api/v1/installation/addresses")
            {
                var name = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!["name"]!.GetValue<string>();
                body = new JsonObject { ["name"] = name, ["zone"] = "my.mattiverse.de", ["key"] = name + "-key", ["mode"] = "tunnel" }.ToJsonString();
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    /// <summary>No engine is installed (Matddns: nothing to clean up when a name is given back).</summary>
    private sealed class NoEngine : EngineLocator
    {
        public NoEngine() : base(null!, null!, null!, null!, null!)
        {
        }

        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default) => Task.FromResult<EngineEndpoint?>(null);
    }
}
