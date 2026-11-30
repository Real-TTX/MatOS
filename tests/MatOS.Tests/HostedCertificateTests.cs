using System.Net;
using System.Text;
using MatOS.Core.Configuration;
using MatOS.Core.Integrations;
using MatOS.Core.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Tests;

/// <summary>
/// The credential of the free address for the DNS challenge of MatOS Services (<see cref="HostedCertificates"/>): asked once, kept protected, asked again for a
/// new key or another name, nothing while the service gives none, and gone with the free address.
/// </summary>
public class HostedCertificateTests
{
    private const string Answer = """
        {"serverUrl":"https://services.test/acme-dns","username":"8b5a8a51-7a3e-4b3c-9a51-0d6f2b0f3d11","password":"mad_one","subdomain":"anna","fulldomain":"_acme-challenge.anna.my.mattiverse.de"}
        """;

    [Fact]
    public async Task The_credential_is_asked_once_with_the_key_of_the_name_and_given_to_Matcad_in_the_fields_of_acmedns()
    {
        var (certificates, config, handler) = Create(Answer);
        await config.SetHostedAsync(new HostedAddress { Name = "anna" }, "mos_anna");
        var log = new List<string>();

        var credentials = await certificates.CredentialsAsync(log.Add);
        Assert.NotNull(credentials);
        Assert.Equal("https://services.test/acme-dns", credentials["server_url"]);
        Assert.Equal("8b5a8a51-7a3e-4b3c-9a51-0d6f2b0f3d11", credentials["username"]);
        Assert.Equal("mad_one", credentials["password"]);
        Assert.Equal("anna", credentials["subdomain"]);
        Assert.Equal(["POST https://services.test/api/v1/instance/acme Bearer mos_anna"], handler.Requests);

        // Kept protected: asked again, the service is not asked a second time, and the password is not in the file in the clear.
        Assert.Equal("mad_one", (await certificates.CredentialsAsync(log.Add))!["password"]);
        Assert.Single(handler.Requests);
        Assert.DoesNotContain("mad_one", (await config.GetAsync()).ProtectedSecrets[HostedCertificates.SecretKey], StringComparison.Ordinal);
        Assert.Empty(log);
    }

    [Fact]
    public async Task A_new_key_or_another_name_asks_for_a_new_credential()
    {
        var (certificates, config, handler) = Create(Answer);
        await config.SetHostedAsync(new HostedAddress { Name = "anna" }, "mos_anna");
        await certificates.CredentialsAsync(_ => { });

        await config.SetHostedAsync(new HostedAddress { Name = "anna" }, "mos_anna_new");
        await certificates.CredentialsAsync(_ => { });
        Assert.Equal(2, handler.Requests.Count);
        Assert.EndsWith("Bearer mos_anna_new", handler.Requests[1], StringComparison.Ordinal);

        // The service answered a credential of another name (the stored one says anna): asked again for bert.
        await config.SetHostedAsync(new HostedAddress { Name = "bert" }, "mos_anna_new");
        await certificates.CredentialsAsync(_ => { });
        Assert.Equal(3, handler.Requests.Count);
    }

    [Fact]
    public async Task Without_a_free_address_or_a_credential_of_the_service_there_is_none_and_the_log_says_why()
    {
        var (certificates, config, handler) = Create("<html>404</html>", HttpStatusCode.NotFound);
        var log = new List<string>();
        Assert.Null(await certificates.CredentialsAsync(log.Add));
        Assert.Empty(handler.Requests);

        // A service from before the DNS challenge (404) or one that is down: nothing kept, so the next publication asks again.
        await config.SetHostedAsync(new HostedAddress { Name = "anna" }, "mos_anna");
        Assert.Null(await certificates.CredentialsAsync(log.Add));
        Assert.Contains(log, l => l.StartsWith("MatOS Services gives no credential for the DNS challenge", StringComparison.Ordinal));
        Assert.False((await config.GetAsync()).ProtectedSecrets.ContainsKey(HostedCertificates.SecretKey));

        var (blocked, blockedConfig, _) = Create("""{"error":"blocked"}""", HttpStatusCode.Forbidden);
        await blockedConfig.SetHostedAsync(new HostedAddress { Name = "anna" }, "mos_anna");
        Assert.Null(await blocked.CredentialsAsync(_ => { }));
    }

    [Fact]
    public async Task The_credential_goes_with_the_free_address()
    {
        var (certificates, config, _) = Create(Answer);
        await config.SetHostedAsync(new HostedAddress { Name = "anna" }, "mos_anna");
        await certificates.CredentialsAsync(_ => { });
        Assert.True((await config.GetAsync()).ProtectedSecrets.ContainsKey(HostedCertificates.SecretKey));

        await config.SetHostedAsync(null, null);
        Assert.False((await config.GetAsync()).ProtectedSecrets.ContainsKey(HostedCertificates.SecretKey));
    }

    [Fact]
    public void The_fields_are_those_of_caddys_acmedns_module()
    {
        var fields = HostedCertificates.ToMatcad(new HostedAcme("https://s/acme-dns", "u", "p", "anna"));
        Assert.Equal(["server_url", "username", "password", "subdomain"], fields.Keys);
        Assert.Equal("acmedns", HostedCertificates.MatcadType);
    }

    private static (HostedCertificates Certificates, SystemConfigService Config, Stub Handler) Create(string body, HttpStatusCode status = HttpStatusCode.OK)
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        var config = new SystemConfigService(new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance),
            new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
        var handler = new Stub(status, body);
        var services = new ServicesClient(new Factory(handler), Options.Create(new MatOSOptions { ServicesUrl = "https://services.test/" }));
        return (new HostedCertificates(config, services), config, handler);
    }

    private sealed class Stub(HttpStatusCode status, string body) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add($"{request.Method} {request.RequestUri} {request.Headers.Authorization}");
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, body.StartsWith('<') ? "text/html" : "application/json"),
            });
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
