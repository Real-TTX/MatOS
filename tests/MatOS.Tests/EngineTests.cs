using MatOS.Core.Apps;
using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

public class EngineTests
{
    private static SystemConfigService CreateConfig()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        var store = new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance);
        return new SystemConfigService(store, new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
    }

    private static CatalogApp Entry(string id)
        => new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), NullLogger<CatalogService>.Instance).Get(id)!;

    // ------------------------------------------------------------------ the engines in the catalog

    [Theory]
    [InlineData("matdock", "MATDOCK_API_KEY", "MatDock__Api__Key")]
    [InlineData("matcad", "MATCAD_API_KEY", "Matcad__ApiKey")]
    [InlineData("matddns", "MATDDNS_API_KEY", "MATDDNS_API_KEY")]
    public void Engines_AreCore_AndHandTheirApiKeyToTheContainer(string id, string variable, string environment)
    {
        var entry = Entry(id);

        Assert.True(entry.Core);
        Assert.Equal(id, entry.Provision);
        var key = Assert.Single(entry.Variables, v => v.Key == variable);
        Assert.True(key.Generate);
        Assert.True(key.Hidden);
        Assert.Contains($"{environment}: ${{{variable}}}", entry.ComposeYaml);
    }

    [Fact]
    public void EngineIds_AreTheCatalogEntriesThatAreCore()
    {
        var core = new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), NullLogger<CatalogService>.Instance)
            .GetAll().Where(a => a.Core).Select(a => a.Id).Order().ToList();

        Assert.Equal(EngineIds.All.Order().ToList(), core);
        Assert.Equal(EngineIds.MatDock, EngineIds.All[0]); // it deploys the others
        Assert.True(EngineIds.IsEngine("matcad"));
        Assert.False(EngineIds.IsEngine("matmail"));
        Assert.False(EngineIds.IsEngine(null));
    }

    [Fact]
    public void MatAi_IsTheLastEngine_AfterMatIdentityAndMatSmtp()
    {
        // It signs in through MatIdentity and sends its mail through MatSMTP: both are there when it is deployed.
        Assert.Equal(EngineIds.MatAi, EngineIds.All[^1]);
        Assert.True(EngineIds.IsEngine("matai"));
        Assert.True(EngineIds.All.ToList().IndexOf(EngineIds.MatIdentity) < EngineIds.All.ToList().IndexOf(EngineIds.MatAi));
        Assert.True(EngineIds.All.ToList().IndexOf(EngineIds.MatSmtp) < EngineIds.All.ToList().IndexOf(EngineIds.MatAi));

        // Its entry is an engine's: core, a role of its own, the system, the platform contract (its API for MatOS is the bindings of /api), no provisioner.
        var entry = Entry(EngineIds.MatAi);
        Assert.True(entry.Core);
        Assert.Equal(AppRoles.Ai, entry.Role);
        Assert.Equal("System", entry.Category);
        Assert.True(entry.Platform);
        Assert.Null(entry.Provision);
        Assert.True(entry.Uses(Capabilities.IdentityOidc));
        Assert.True(entry.Uses(Capabilities.MailSmtp));
        Assert.Contains("MAT_FRAME_ANCESTORS: ${MAT_FRAME_ANCESTORS:-}", entry.ComposeYaml);
        var key = Assert.Single(entry.Variables, v => v.Key == "MATAI_API_KEY");
        Assert.True(key.Generate);
        Assert.True(key.Hidden);
    }

    [Fact]
    public async Task An_install_of_MatAi_from_when_it_was_an_app_becomes_the_engine()
    {
        // Owners installed MatAi from the store (core false, role app). The migration MatAiEngine makes that install the engine: no reinstall, no second copy.
        var file = Path.Combine(Path.GetTempPath(), "matos-matai-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            await using (var db = new MatOSDbContext(new DbContextOptionsBuilder<MatOSDbContext>().UseSqlite("Data Source=" + file).Options, new SystemCurrentUserAccessor()))
            {
                await db.GetService<IMigrator>().MigrateAsync("20261130160549_AppBuilder");
                // The rows as that schema has them (SQL, not the entity: a column added later, as SourceId, is not there yet).
                foreach (var (slug, name, catalogId, project) in new[] { ("matai", "MatAi", EngineIds.MatAi, "p1"), ("matdrive", "MatDrive", "matdrive", "p2") })
                {
                    await db.Database.ExecuteSqlAsync($"""
                        INSERT INTO InstalledApp (Slug, Name, CatalogId, Role, IsCore, Lifecycle, ProjectName, VariablesJson, Pinned, SortOrder, Engine, CreateDate, UpdateDate, UpdateState)
                        VALUES ({slug}, {name}, {catalogId}, {AppRoles.App}, 0, {(int)AppLifecycle.Installed}, {project}, {"{}"}, 1, 0, 'local', {DateTime.UtcNow}, {DateTime.UtcNow}, 1)
                        """);
                }

                await db.Database.MigrateAsync();
            }

            await using (var db = new MatOSDbContext(new DbContextOptionsBuilder<MatOSDbContext>().UseSqlite("Data Source=" + file).Options, new SystemCurrentUserAccessor()))
            {
                var apps = await db.InstalledApps.AsNoTracking().ToListAsync();
                var matai = Assert.Single(apps, a => a.CatalogId == EngineIds.MatAi);
                Assert.True(matai.IsCore);
                Assert.Equal(AppRoles.Ai, matai.Role);
                Assert.Equal("matai", matai.Slug);
                Assert.True(EngineIds.IsEngine(matai.CatalogId));

                var drive = Assert.Single(apps, a => a.CatalogId == "matdrive");
                Assert.False(drive.IsCore);
                Assert.Equal(AppRoles.App, drive.Role);
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void Matcad_GetsItsAdminPasswordGenerated_AndShowsIt()
    {
        var entry = Entry("matcad");

        Assert.Contains(entry.Variables, v => v.Key == "MATCAD_ADMIN_PASSWORD" && v.Generate && v.Type == "secret");
        Assert.Contains(entry.Credentials, c => c.Value == "${MATCAD_ADMIN_PASSWORD}" && c.Secret);
    }

    // ------------------------------------------------------------------ DNS account form

    [Fact]
    public void DnsForm_CredentialsOf_KeepsOnlyTheChosenProvidersFields()
    {
        var posted = new Dictionary<string, string?>
        {
            ["cloudflare:apiToken"] = "cf-token",
            ["hetzner:apiToken"] = "hz-token",
            ["netcup:apiKey"] = "nc-key",
        };

        var credentials = DnsForm.CredentialsOf("hetzner", posted);

        Assert.Equal(["apiToken"], credentials.Keys);
        Assert.Equal("hz-token", credentials["apiToken"]);
        Assert.Empty(DnsForm.CredentialsOf("", posted));
        Assert.Empty(DnsForm.CredentialsOf("unknown", posted));
    }

    [Fact]
    public void DnsForm_Missing_NamesTheFieldsWithoutAnyValue()
    {
        var posted = new Dictionary<string, string?> { ["customerNumber"] = "123", ["apiKey"] = " ", ["apiPassword"] = null };
        var stored = new Dictionary<string, string> { ["apiPassword"] = "saved" };

        var missing = DnsForm.Missing("netcup", posted, stored);

        Assert.Equal(["API key"], missing);
        Assert.Empty(DnsForm.Missing("", posted, stored));
    }

    [Fact]
    public async Task SetDns_KeepsStoredSecrets_WhenAFieldIsLeftEmpty()
    {
        var config = CreateConfig();
        await config.SetDnsAsync("netcup", "example.com", new Dictionary<string, string?> { ["customerNumber"] = "1", ["apiKey"] = "key", ["apiPassword"] = "pw" });

        await config.SetDnsAsync("netcup", "example.com", new Dictionary<string, string?> { ["customerNumber"] = "2", ["apiKey"] = "", ["apiPassword"] = null });

        var stored = await config.GetDnsCredentialsAsync();
        Assert.Equal("2", stored["customerNumber"]);
        Assert.Equal("key", stored["apiKey"]);
        Assert.Equal("pw", stored["apiPassword"]);
        var saved = await config.GetAsync();
        Assert.Equal("netcup", saved.Dns.Provider);
        Assert.Equal("example.com", saved.Dns.Zone);
        Assert.True(saved.Dns.IsConfigured);
    }

    [Fact]
    public async Task SetDns_StartsFromNothing_WhenTheProviderChanges()
    {
        var config = CreateConfig();
        await config.SetDnsAsync("cloudflare", null, new Dictionary<string, string?> { ["apiToken"] = "cloudflare-token" });

        // Both providers call the field "apiToken", but it is another token: the old one must not carry over.
        await config.SetDnsAsync("hetzner", null, new Dictionary<string, string?> { ["apiToken"] = null });

        Assert.Empty(await config.GetDnsCredentialsAsync());
        Assert.Equal("hetzner", (await config.GetAsync()).Dns.Provider);
    }

    [Fact]
    public async Task SetDns_None_RemovesTheCredentials_AndTheSecretIsNotInTheFile()
    {
        var config = CreateConfig();
        await config.SetDnsAsync("cloudflare", null, new Dictionary<string, string?> { ["apiToken"] = "super-secret-token" });
        var protectedValue = (await config.GetAsync()).ProtectedSecrets["dns"];

        Assert.DoesNotContain("super-secret-token", protectedValue);

        await config.SetDnsAsync("none", null, new Dictionary<string, string?>());

        Assert.Empty(await config.GetDnsCredentialsAsync());
        Assert.False((await config.GetAsync()).Dns.IsConfigured);
        Assert.False((await config.GetAsync()).ProtectedSecrets.ContainsKey("dns"));
    }

    [Fact]
    public void DnsProviders_MapTheirCredentialsToTheNamesOfMatcad()
    {
        var netcup = DnsProviders.Find("NETCUP")!;

        var matcad = DnsProviders.ToMatcad(netcup, new Dictionary<string, string> { ["customerNumber"] = "1", ["apiKey"] = "k", ["apiPassword"] = "p" });

        Assert.Equal("1", matcad["customer_number"]);
        Assert.Equal("k", matcad["api_key"]);
        Assert.Equal("p", matcad["api_password"]);
    }

    // ------------------------------------------------------------------ backups from more than one place

    [Theory]
    [InlineData("local:12", "local", "12")]
    [InlineData("matdock:abc-1", "matdock", "abc-1")]
    [InlineData("matdock:nightly: all", "matdock", "nightly: all")]
    [InlineData("7", "local", "7")]
    public void BackupHub_SplitId_TakesTheEngineBeforeTheFirstColon(string id, string engine, string raw)
        => Assert.Equal((engine, raw), BackupHub.SplitId(id));

    // ------------------------------------------------------------------ MatDock right after its install

    [Fact]
    public async Task MatDock_is_asked_again_after_its_install()
    {
        var locator = new SwitchLocator();
        using var handler = new StatusHandler();
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var engine = new MatDockEngine(new MatDockClient(locator, new HandlerFactory(handler)), cache);

        // Before its install: "not there", kept a few seconds.
        Assert.False(await engine.IsAvailableAsync());
        locator.Installed = true;
        Assert.False(await engine.IsAvailableAsync());

        // Its provisioner forgets that once MatDock answers: the next install deploys through it at once.
        engine.Forget();
        Assert.True(await engine.IsAvailableAsync());
        Assert.Equal(1, handler.Calls);
    }

    private sealed class SwitchLocator : EngineLocator
    {
        public SwitchLocator() : base(null!, null!, null!, null!, null!)
        {
        }

        public bool Installed { get; set; }

        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default)
            => Task.FromResult(Installed ? new EngineEndpoint(null!, "http://matdock.test", "key") : null);
    }

    private sealed class StatusHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"version":"1.0.0","apiVersion":1}""", System.Text.Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class HandlerFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
