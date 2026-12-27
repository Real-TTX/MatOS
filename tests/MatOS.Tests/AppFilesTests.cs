using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;

namespace MatOS.Tests;

public class AppFilesTests
{
    private static readonly IOptions<MatOSOptions> Options = Microsoft.Extensions.Options.Options.Create(new MatOSOptions());

    private static ComposeRenderer Renderer() => new(Options);

    private static ComposeFiles CreateFiles(string? data = null)
        => new(new AppPaths(data ?? Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), Renderer());

    private static string ReadCatalog(string id)
    {
        using var stream = typeof(CatalogService).Assembly.GetManifestResourceStream($"catalog/{id}.yml")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static CatalogApp Entry(string id) => CatalogParser.Parse(ReadCatalog(id), id + ".yml");

    private static InstalledApp AppOf(string slug, string? uiService, int? uiPort, int? hostPort)
        => new() { Slug = slug, Name = slug, ProjectName = "matos-" + slug, UiService = uiService, UiPort = uiPort, HostPort = hostPort };

    /// <summary>The rendered compose as plain dictionaries, to assert on what compose will read.</summary>
    private static Dictionary<string, object> Parse(string yaml)
        => new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(yaml);

    private static IDictionary<object, object> Service(Dictionary<string, object> compose, string name)
        => (IDictionary<object, object>)((IDictionary<object, object>)compose["services"])[name];

    [Theory]
    [InlineData("pc-terminal", "pc-terminal")]
    [InlineData("Server.local.", "server.local")]
    [InlineData("matos.example.org", "matos.example.org")]
    [InlineData("localhost", null)]
    [InlineData("matos.localhost", null)]
    [InlineData("192.168.1.10", null)]
    [InlineData("fd00::10", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Only_a_name_of_this_machine_is_given_to_the_containers(string? host, string? alias)
        => Assert.Equal(alias, ComposeRenderer.HostAlias(host));

    [Fact]
    public void Every_service_finds_this_machine_by_the_name_of_the_settings()
    {
        // An app of another maker asks MatIdentity at its public address (http://pc-terminal:8100/): a container does not know the name of the machine.
        var rendered = Parse(Renderer().Render(Entry("vaultwarden"), AppOf("vaultwarden", "vaultwarden", 80, 8222), thisHost: "pc-terminal"));
        Assert.Equal(["pc-terminal:host-gateway"], ((IEnumerable<object>)Service(rendered, "vaultwarden")["extra_hosts"]).Select(h => h.ToString()));

        // Every service, not only the web one (a worker that signs in or sends mail).
        var paperless = Parse(Renderer().Render(Entry("paperless-ngx"), AppOf("paperless-ngx", "webserver", 8000, 8000), thisHost: "pc-terminal"));
        foreach (var service in ((IDictionary<object, object>)paperless["services"]).Values.Cast<IDictionary<object, object>>())
        {
            Assert.Contains("pc-terminal:host-gateway", ((IEnumerable<object>)service["extra_hosts"]).Select(h => h.ToString()));
        }

        // An address or localhost needs none, and an app on another node is not on this machine.
        Assert.False(Service(Parse(Renderer().Render(Entry("vaultwarden"), AppOf("vaultwarden", "vaultwarden", 80, 8222), thisHost: "192.168.1.10")), "vaultwarden").ContainsKey("extra_hosts"));
        var remote = AppOf("vaultwarden", "vaultwarden", 80, 8222);
        remote.NodeId = 3;
        Assert.False(Service(Parse(Renderer().Render(Entry("vaultwarden"), remote, thisHost: "pc-terminal")), "vaultwarden").ContainsKey("extra_hosts"));
    }

    [Fact]
    public void A_name_the_entry_maps_itself_stays_its_own()
    {
        var entry = CatalogParser.Parse(
            "x-matos:\n  id: own\n  name: Own\n  ui:\n    service: web\n    port: 80\nservices:\n  web:\n    image: nginx:1\n    extra_hosts:\n      - \"pc-terminal:10.0.0.5\"\n",
            "own.yml");
        var hosts = ((IEnumerable<object>)Service(Parse(Renderer().Render(entry, AppOf("own", "web", 80, 8080), thisHost: "PC-Terminal")), "web")["extra_hosts"]).Select(h => h.ToString());
        Assert.Equal(["pc-terminal:10.0.0.5"], hosts);
    }

    [Fact]
    public void An_app_the_proxy_routes_publishes_no_port_and_the_proxy_publishes_its_port_routes()
    {
        var own = Parse(Renderer().Render(Entry("matdo"), AppOf("matdo", "web", 6006, 6006)));
        Assert.Contains("6006:6006", ((IEnumerable<object>)Service(own, "web")["ports"]).Select(p => p.ToString()));

        var routed = Parse(Renderer().Render(Entry("matdo"), AppOf("matdo", "web", 6006, 6006), ports: new ComposePorts(false, [])));
        Assert.False(Service(routed, "web").ContainsKey("ports"));

        // Matcad: its UI keeps its own port; the route service publishes 80 and 443 and the port of every app it serves without a domain.
        var proxy = Parse(Renderer().Render(Entry("matcad"), AppOf("matcad", "matcad", 4433, 4433), ports: new ComposePorts(true, [6006, 8080])));
        Assert.Contains("4433:4433", ((IEnumerable<object>)Service(proxy, "matcad")["ports"]).Select(p => p.ToString()));
        Assert.Equal(["80:80", "443:443", "443:443/udp", "6006:6006", "8080:8080"], ((IEnumerable<object>)Service(proxy, "caddy")["ports"]).Select(p => p.ToString()));
    }

    [Fact]
    public void An_app_the_proxy_routes_keeps_the_ports_its_entry_fixes()
    {
        // MatGit's web page goes through Matcad, git over SSH cannot: the routed app drops only its UI port, its SSH port stays.
        var routed = Parse(Renderer().Render(Entry("matgit"), AppOf("matgit", "web", 7084, 7084), ports: new ComposePorts(false, [])));
        Assert.Equal(["${SSH_PORT:-7022}:7022"], ((IEnumerable<object>)Service(routed, "web")["ports"]).Select(p => p.ToString()));

        var own = Parse(Renderer().Render(Entry("matgit"), AppOf("matgit", "web", 7084, 7084)));
        Assert.Equal(["${SSH_PORT:-7022}:7022", "7084:7084"], ((IEnumerable<object>)Service(own, "web")["ports"]).Select(p => p.ToString()));
        // A variable names the SSH port, so MatOS moves it when another container holds 7022; the same variable tells MatGit the port of its clone addresses.
        Assert.Equal("SSH_PORT", PortPlanner.HostPortVariable(Assert.Single(Entry("matgit").FixedPorts).Raw));
        Assert.Equal("${SSH_PORT:-7022}", ((IDictionary<object, object>)Service(own, "web")["environment"])["Ssh__PublicPort"].ToString());
    }

    [Fact]
    public void The_ports_an_entry_declares_are_read_with_the_defaults_of_their_variables()
    {
        Assert.Equal(new HashSet<int> { 80, 443 }, ComposeRenderer.DeclaredHostPorts(Entry("matcad"), "caddy"));
        Assert.Contains(2587, ComposeRenderer.DeclaredHostPorts(Entry("matsmtp"), "matsmtp"));
        Assert.Empty(ComposeRenderer.DeclaredHostPorts(Entry("matcad"), "matcad"));
        Assert.Empty(ComposeRenderer.DeclaredHostPorts(Entry("matcad"), "nothing"));
        Assert.Equal("caddy", Entry("matcad").Routes?.Service);
        Assert.Null(Entry("matdo").Routes);
    }

    [Fact]
    public void Render_NamesEveryContainer_AndLabelsIt()
    {
        var compose = Parse(Renderer().Render(Entry("matcad"), AppOf("matcad", "matcad", 4433, 4433)));

        var caddy = Service(compose, "caddy");
        Assert.Equal("matos-matcad-caddy", caddy["container_name"]);
        Assert.Equal("matos-matcad-matcad", Service(compose, "matcad")["container_name"]);

        var labels = (IDictionary<object, object>)caddy["labels"];
        Assert.Equal("matcad", labels["matos.instance"]);
        Assert.Equal("caddy", labels["matos.service"]);
        Assert.Equal("true", labels["matos.managed"]);
    }

    [Fact]
    public void Render_AppendsTheUiPort_ToTheServiceThatHasThePorts()
    {
        var compose = Parse(Renderer().Render(Entry("matmail"), AppOf("matmail", "matmail", 9933, 9100)));

        var ports = ((IList<object>)Service(compose, "matmail")["ports"]).Select(p => p.ToString()).ToList();

        // The catalog's own mail ports stay, the UI port is added after them.
        Assert.Contains("${SMTP_PORT:-25}:25", ports);
        Assert.Equal("9100:9933", ports[^1]);
        Assert.False(Service(compose, "db").ContainsKey("ports"));
    }

    [Fact]
    public void Render_PublishesTheUiPort_OfAServiceWithoutPorts()
    {
        var compose = Parse(Renderer().Render(Entry("matcad"), AppOf("matcad", "matcad", 4433, 4500)));

        Assert.Equal(["4500:4433"], ((IList<object>)Service(compose, "matcad")["ports"]).Select(p => p.ToString()!).ToArray());
        // Caddy keeps only the ports the catalog gave it.
        Assert.Equal(3, ((IList<object>)Service(compose, "caddy")["ports"]).Count);
    }

    [Fact]
    public void Render_JoinsTheSharedNetwork_OnlyWhereTheProxyMustReach()
    {
        var matcad = Parse(Renderer().Render(Entry("matcad"), AppOf("matcad", "matcad", 4433, 4433)));
        var matmail = Parse(Renderer().Render(Entry("matmail"), AppOf("matmail", "matmail", 9933, 9933)));

        // Matcad's UI service and its Caddy (listed as shared) join the network; the UI service of MatMail does, its database does not.
        Assert.Contains("matos", ((IList<object>)Service(matcad, "caddy")["networks"]).Select(n => n.ToString()));
        Assert.Contains("matos", ((IList<object>)Service(matcad, "matcad")["networks"]).Select(n => n.ToString()));
        Assert.Contains("matos", ((IList<object>)Service(matmail, "matmail")["networks"]).Select(n => n.ToString()));
        Assert.False(Service(matmail, "db").ContainsKey("networks"));

        var network = (IDictionary<object, object>)((IDictionary<object, object>)matmail["networks"])["matos"];
        Assert.Equal("matos", network["name"]);
        Assert.Equal("true", network["external"].ToString()!.ToLowerInvariant());
    }

    [Fact]
    public void Render_KeepsTheVariablePlaceholders_ForComposeToResolve()
    {
        var yaml = Renderer().Render(Entry("matcad"), AppOf("matcad", "matcad", 4433, 4433));

        Assert.Contains("${MATCAD_API_KEY}", yaml);
        Assert.DoesNotContain("\r", yaml);
        Assert.False(yaml.TrimEnd().EndsWith("...", StringComparison.Ordinal));
    }

    [Fact]
    public void Render_AddsTheBlockMatDockShowsAsAnAppTile_AndKeepsOurOwn()
    {
        var app = AppOf("matddns", "matddns", 8080, 4060);
        app.Name = "Matddns (home)";

        var compose = Parse(Renderer().Render(Entry("matddns"), app));

        var block = (IDictionary<object, object>)compose["x-matdock"];
        Assert.Equal("Matddns (home)", block["name"]);
        Assert.Equal("System", block["category"]);
        Assert.True(compose.ContainsKey("x-matos"));
    }

    [Fact]
    public void Render_MergesWithLabelsAndNetworksThatTheEntryAlreadyHas()
    {
        var entry = CatalogParser.Parse("""
            x-matos:
              id: custom
              name: Custom
              ui: { service: web, port: 80 }
            services:
              web:
                image: nginx
                labels:
                  - "traefik.enable=false"
                networks:
                  back: {}
            networks:
              back: {}
            """, "custom.yml");

        var compose = Parse(Renderer().Render(entry, AppOf("custom", "web", 80, 8100)));

        var web = Service(compose, "web");
        var labels = ((IList<object>)web["labels"]).Select(l => l.ToString()).ToList();
        Assert.Contains("traefik.enable=false", labels);
        Assert.Contains("matos.instance=custom", labels);

        var networks = (IDictionary<object, object>)web["networks"];
        Assert.True(networks.ContainsKey("back") && networks.ContainsKey("default") && networks.ContainsKey("matos"));
        var top = (IDictionary<object, object>)compose["networks"];
        Assert.True(top.ContainsKey("back") && top.ContainsKey("matos"));
    }

    [Fact]
    public void Render_EveryBuiltInEntry_ProducesAComposeFileThatStillParsesAsAnEntry()
    {
        var catalog = new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogService>.Instance);

        foreach (var entry in catalog.GetAll())
        {
            var app = AppOf(entry.Id, entry.Ui?.Service, entry.Ui?.Port, entry.Ui?.HostPort);
            var rendered = Renderer().Render(entry, app);

            var again = CatalogParser.Parse(rendered, entry.Id);
            Assert.Equal(entry.ServiceNames, again.ServiceNames);
            Assert.Equal(entry.Variables.Count, again.Variables.Count);

            var compose = Parse(rendered);
            foreach (var service in entry.ServiceNames)
            {
                Assert.Equal($"matos-{entry.Id}-{service}", Service(compose, service)["container_name"]);
            }
        }
    }

    [Fact]
    public void ProjectAndContainerNames_UseThePrefix()
    {
        var files = CreateFiles();

        Assert.Equal("matos-matcad", files.ProjectName("matcad"));
        Assert.Equal("matos-matcad-caddy", files.ContainerName("matcad", "caddy"));
    }

    [Fact]
    public async Task Build_AndWrite_ProduceTheFilesAnEngineDeploys()
    {
        var data = Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"));
        var files = CreateFiles(data);
        var app = AppOf("matcad", "matcad", 4433, 4433);

        var spec = files.Build(app, Entry("matcad"), new Dictionary<string, string> { ["MATCAD_API_KEY"] = "k3y" }, "nas.local");
        await files.WriteAsync(spec);
        var read = await files.ReadAsync("matcad", "matos-matcad");

        Assert.Equal("matos-matcad", spec.Name);
        Assert.Contains("MATCAD_API_KEY='k3y'", spec.Env);
        Assert.Contains("MV_PUBLIC_HOST='nas.local'", spec.Env);
        Assert.Contains("MV_SLUG='matcad'", spec.Env);
        Assert.NotNull(read);
        Assert.Equal(spec.Compose, read!.Compose);
        Assert.True(files.Exists("matcad"));
        Assert.False(File.Exists(Path.Combine(files.Folder("matcad"), "docker-compose.override.yml")));
    }

    [Fact]
    public void EnvFile_RoundTrips_AndQuotesSpecialCharacters()
    {
        var env = AppVariables.BuildEnvFile(
            new Dictionary<string, string> { ["MV_SLUG"] = "x" },
            new Dictionary<string, string> { ["PASSWORD"] = "pa$$ w#rd" });

        var parsed = EnvFileParser.Parse(env);

        Assert.Contains("PASSWORD='pa$$ w#rd'", env);
        Assert.Equal("pa$$ w#rd", parsed["PASSWORD"]);
        Assert.True(EnvFileParser.IsBuiltIn("MV_SLUG"));
        Assert.False(EnvFileParser.IsBuiltIn("PASSWORD"));
    }

    [Fact]
    public void ComposeHash_IgnoresFormatting_ButNotMeaning()
    {
        var a = "services:\n  web:\n    image: nginx\n    ports:\n      - \"80:80\"\n";
        var reformatted = "# comment\r\nservices:\r\n  web:\r\n    ports: ['80:80']\r\n    image: \"nginx\"\r\n\r\n";
        var changed = "services:\n  web:\n    image: nginx:1.27\n    ports:\n      - \"80:80\"\n";

        Assert.Equal(ComposeHash.Of(a), ComposeHash.Of(reformatted));
        Assert.NotEqual(ComposeHash.Of(a), ComposeHash.Of(changed));
        Assert.Equal(ComposeHash.Of("not: [valid"), ComposeHash.Of("not: [valid\r\n"));
    }

    /// <summary>
    /// The hash is stored with every installed app (InstalledApp.ComposeSha). A new version of YamlDotNet that reads or writes one of these values differently would make
    /// every app look changed by the person after an update of MatOS: the value here was made with YamlDotNet 16.3.0 and must stay.
    /// </summary>
    [Fact]
    public void ComposeHash_IsTheSameWithEveryVersionOfTheYamlLibrary()
    {
        const string compose = """
            services:
              web:
                image: "nginx:1.27"
                restart: unless-stopped
                ports: ["80:80", 443:443/udp]
                environment:
                  EMPTY:
                  "NULL": "null"
                  NUMBER: 1_000
                  TAB: "a\t"
                  NEWLINE: "\n"
                  KEEP: |+
                    one
                      two

                  FOLDED: >-
                    one
                    two
                  ALIAS: &x "yes"
                  SAME: *x
            volumes:
              data: {}

            """;

        Assert.Equal("55184CAF195D8314DF3A", ComposeHash.Of(compose.ReplaceLineEndings("\n"))[..20]);
    }

    /// <summary>YAML that ends the process with a stack overflow when it is walked without a limit (GHSA-r5w3-c3gf-w53h): an entry of an app source may hold it.</summary>
    [Theory]
    [InlineData("? &a [*a]\n  : v")]
    [InlineData("list: &a [*a]")]
    [InlineData("twice: &a [*a, *a]")]
    [InlineData("map: &a\n    self: *a")]
    public void AnAnchorThatHoldsItself_IsReadRenderedAndHashed(string block)
    {
        var yaml = ReadCatalog("vaultwarden").ReplaceLineEndings("\n") + "\nx-test:\n  " + block + "\n";
        var entry = CatalogParser.Parse(yaml, "matos.yml", filesBesideEntry: false);

        var rendered = Renderer().Render(entry, AppOf("vaultwarden", "vaultwarden", 80, 8222));

        Assert.Equal(64, ComposeHash.Of(rendered).Length);
        Assert.NotEqual(ComposeHash.Of(rendered), ComposeHash.Of(rendered.Replace("8222", "8223")));
        Assert.Contains("vaultwarden", MatOS.Core.Updates.AppUpdateRules.ImagesOf(rendered).Keys);
        Assert.NotEmpty(ImagePreflight.ImagesOf(rendered, null));
        Assert.False(ImagePreflight.HasLocalImages(rendered));
        Assert.NotEmpty(MatOS.Core.Networks.AppNetworks.Deployed(rendered, ["vaultwarden"]));
    }

    /// <summary>Nested too deeply is a text that cannot be read, for every reader: the entry is refused with a message, a stack changed in the engine has no images to show.</summary>
    [Theory]
    [InlineData(101)]
    [InlineData(5000)]
    public void YamlNestedTooDeeply_IsNotReadAndNeverThrowsAnythingElse(int depth)
    {
        var yaml = ReadCatalog("vaultwarden") + "\nx-test: " + new string('[', depth) + new string(']', depth) + "\n";

        Assert.Throws<FormatException>(() => CatalogParser.Parse(yaml, "matos.yml"));
        Assert.Throws<YamlDotNet.Core.YamlException>(() => YamlText.Load(yaml));
        Assert.Equal(64, ComposeHash.Of(yaml).Length);
        Assert.Empty(MatOS.Core.Updates.AppUpdateRules.ImagesOf(yaml));
        Assert.Empty(ImagePreflight.ImagesOf(yaml, null));
        Assert.False(ImagePreflight.HasLocalImages(yaml));
        Assert.Empty(MatOS.Core.Networks.AppNetworks.Deployed(yaml, ["vaultwarden"]));
    }

}
