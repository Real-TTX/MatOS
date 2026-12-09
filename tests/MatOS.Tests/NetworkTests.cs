using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Networks;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;

namespace MatOS.Tests;

/// <summary>The networks of the apps (docs/ARCHITECTURE.md "Networks"): the choice, the hub rule, the compose file, the subnets, MatDock's answer and calls.</summary>
public class NetworkTests
{
    private static readonly NetworkNaming Naming = new("matos", "matos");

    private static readonly NetworkGroup Media = new() { Id = "media", Name = "Media", Network = "matos-net-media", Subnet = "10.253.129.0/24" };

    private static ComposeRenderer Renderer(MatOSOptions? options = null) => new(Options.Create(options ?? new MatOSOptions()));

    // ------------------------------------------------------------------ the choice

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("all")]
    [InlineData("ALL")]
    [InlineData("nonsense")]
    [InlineData("g:")]
    [InlineData("g:Not A Group!")]
    public void A_missing_or_unreadable_choice_is_All_apps(string? value)
    {
        var choice = AppNetworks.Parse(value);
        Assert.True(choice.IsDefault);
        Assert.Equal("all", AppNetworks.Format(choice));
    }

    [Theory]
    [InlineData("own", false, true, "")]
    [InlineData("all,own", true, true, "")]
    [InlineData("g:media", false, false, "media")]
    [InlineData("own, g:media ,g:media,g:office", false, true, "media,office")]
    [InlineData("all,g:media,bogus", true, false, "media")]
    public void The_choice_is_read_from_its_variable(string value, bool all, bool own, string groups)
    {
        var choice = AppNetworks.Parse(value);
        Assert.Equal(all, choice.All);
        Assert.Equal(own, choice.Own);
        Assert.Equal(groups, string.Join(',', choice.Groups));
        Assert.False(choice.IsDefault);
        Assert.Equal(choice, AppNetworks.Parse(AppNetworks.Format(choice)));
    }

    [Fact]
    public void The_choice_is_written_in_its_order()
        => Assert.Equal("all,own,g:media,g:office", AppNetworks.Format(new NetworkChoice(true, true, ["media", "office", "media"])));

    [Fact]
    public void The_form_needs_one_network_and_groups_that_exist()
    {
        Assert.Contains("at least one", Assert.Single(AppNetworks.Validate(AppNetworks.FromForm(false, false, []), [Media])));
        Assert.Contains("'office'", Assert.Single(AppNetworks.Validate(AppNetworks.FromForm(false, false, ["office"]), [Media])));
        Assert.Empty(AppNetworks.Validate(AppNetworks.FromForm(false, true, ["media"]), [Media]));
        Assert.Empty(AppNetworks.Validate(AppNetworks.FromForm(true, false, null), []));

        // What is not an id is dropped from the form, not trusted.
        Assert.Equal(["media"], AppNetworks.FromForm(false, false, ["Media", "../x", "media"]).Groups);
    }

    [Theory]
    [InlineData("Media", "media")]
    [InlineData("Media & TV", "media-tv")]
    [InlineData("  Büro 2 ", "buro-2")]
    [InlineData("---", null)]
    [InlineData("", null)]
    [InlineData("A very long name for a group of apps", "a-very-long-name-for-a-g")]
    public void A_group_gets_its_id_from_its_name(string name, string? id)
    {
        Assert.Equal(id, AppNetworks.GroupIdFor(name));
        if (id is not null)
        {
            Assert.True(AppNetworks.IsGroupId(id));
        }
    }

    [Fact]
    public void The_choice_is_read_from_the_stored_variables_of_an_app()
    {
        Assert.True(AppNetworks.ChoiceOf(null).IsDefault);
        Assert.True(AppNetworks.ChoiceOf("""{"DB_PASSWORD":"x"}""").IsDefault);
        Assert.True(AppNetworks.ChoiceOf("not json").IsDefault);
        Assert.True(AppNetworks.ChoiceOf("""{"MATOS_NETWORKS":"own,g:media"}""") is { Own: true, All: false, Groups: ["media"] });
    }

    [Fact]
    public void The_choice_is_kept_with_the_variables_only_when_it_is_not_All_apps()
    {
        // An app that never chose keeps exactly its variables (and so its .env).
        var entry = CatalogParser.Parse("""
            x-matos:
              id: plain
              name: Plain
              ui: { service: web, port: 80 }
            services:
              web:
                image: nginx
            """, "plain.yml");
        var errors = new List<string>();
        Assert.False(AppVariables.Resolve(entry, new Dictionary<string, string?>(), null, errors).ContainsKey(AppNetworks.Key));
        Assert.False(AppVariables.Resolve(entry, new Dictionary<string, string?> { [AppNetworks.Key] = "all" }, null, errors).ContainsKey(AppNetworks.Key));

        var own = AppVariables.Resolve(entry, new Dictionary<string, string?> { [AppNetworks.Key] = "own,g:media" }, null, errors);
        Assert.Equal("own,g:media", own[AppNetworks.Key]);

        // Kept through a redeploy or an update (nothing typed), and back to All apps when that is chosen.
        Assert.Equal("own,g:media", AppVariables.Resolve(entry, new Dictionary<string, string?>(), own, errors)[AppNetworks.Key]);
        Assert.False(AppVariables.Resolve(entry, new Dictionary<string, string?> { [AppNetworks.Key] = "all" }, own, errors).ContainsKey(AppNetworks.Key));
        Assert.Empty(errors);
    }

    // ------------------------------------------------------------------ the plan (the hub rule)

    private static NetworkMember Member(long id, string slug, string? choice = null, bool local = true, bool proxy = false, bool ui = true, bool system = false, long? node = null)
        => new(id, slug, slug, AppNetworks.Parse(choice), local && node is null, proxy, ui, system, node);

    [Fact]
    public void An_app_is_on_the_networks_of_its_choice()
    {
        Assert.Equal(["matos"], AppNetworks.NetworksOf(NetworkChoice.Default, "paperless", Naming, [Media]));
        Assert.Equal(["matos-own-paperless"], AppNetworks.NetworksOf(AppNetworks.Parse("own"), "paperless", Naming, [Media]));
        Assert.Equal(["matos", "matos-own-paperless", "matos-net-media"], AppNetworks.NetworksOf(AppNetworks.Parse("all,own,g:media"), "paperless", Naming, [Media]));

        // A group that is gone is left out; with nothing left the app is on All apps, never on no network.
        Assert.Equal(["matos"], AppNetworks.NetworksOf(AppNetworks.Parse("g:office"), "paperless", Naming, [Media]));

        // A renamed install keeps its names.
        var legacy = new NetworkNaming("mattiverse", "mattiverse");
        Assert.Equal(["mattiverse", "mattiverse-own-x"], AppNetworks.NetworksOf(AppNetworks.Parse("all,own"), "x", legacy, []));
    }

    [Fact]
    public void Without_a_choice_every_app_is_on_the_network_of_all_apps_as_before()
    {
        var plan = AppNetworks.Plan([Member(1, "matcad", proxy: true, system: true), Member(2, "matidentity", system: true), Member(3, "paperless"), Member(4, "jellyfin")],
            [(3, 2), (3, 1), (4, 1)], Naming, []);

        Assert.All(new long[] { 1, 2, 3, 4 }, id => Assert.True(plan.IsDefault(id)));
        Assert.Equal(["matos"], plan.Self);
        Assert.Equal(["matos"], plan.Networks);
    }

    [Fact]
    public void A_provider_joins_the_networks_of_the_apps_bound_to_it_and_the_proxy_those_of_every_app_with_a_page()
    {
        var members = new[]
        {
            Member(1, "matcad", proxy: true, system: true),
            Member(2, "matidentity", system: true),
            Member(3, "matsmtp", system: true),
            Member(4, "paperless", "own"),
            Member(5, "jellyfin", "g:media"),
            Member(6, "immich", "all,g:media"),
            Member(7, "remote", "own", local: false),
            Member(8, "worker", "own", ui: false),
        };

        // identity.oidc and mail.smtp of Paperless; web.route of everyone with a page as a stored binding; a node app bound to MatIdentity; MatIdentity's own mail.
        (long, long)[] bindings = [(4, 2), (4, 3), (4, 1), (5, 1), (6, 1), (7, 2), (2, 3), (8, 3)];
        var plan = AppNetworks.Plan(members, bindings, Naming, [Media]);

        Assert.Equal(["matos-own-paperless"], plan.Of(4));
        Assert.Equal(["matos-net-media"], plan.Of(5));
        Assert.Equal(["matos", "matos-net-media"], plan.Of(6));

        // MatIdentity follows Paperless (its consumer) only; not the node app (no network of MatOS there), not Jellyfin (not bound to it).
        Assert.Equal(["matos", "matos-own-paperless"], plan.Of(2));
        Assert.Equal(["matos-own-paperless"], plan.Joined(2));

        // MatSMTP follows Paperless and the worker; that MatIdentity follows Paperless does not reach MatSMTP twice over (it reaches it on All apps).
        Assert.Equal(["matos", "matos-own-paperless", "matos-own-worker"], plan.Of(3));

        // The proxy follows every app with a page: the bindings and the rule of the proxy, without naming an app. The worker without a page it does not.
        Assert.Equal(["matos", "matos-net-media", "matos-own-paperless"], plan.Of(1));

        // An app on another node without its node known has no network of MatOS.
        Assert.False(plan.Apps.ContainsKey(7));

        // MatOS is on every network, the groups among them.
        Assert.Equal(["matos", "matos-net-media", "matos-own-paperless", "matos-own-worker"], plan.Self);
    }

    [Fact]
    public void An_app_on_a_node_is_on_the_networks_of_its_choice_there_and_reaches_only_the_apps_of_its_node()
    {
        var members = new[]
        {
            Member(1, "matcad", proxy: true, system: true),
            Member(2, "matidentity", system: true),
            Member(3, "paperless"),
            Member(4, "nextcloud", node: 7),
            Member(5, "collabora", node: 7),
            Member(6, "secret", "own", node: 7),
            Member(7, "jellyfin", "g:media", node: 7),
            Member(8, "immich", "g:media", node: 9),
        };

        // Bound to the providers of this machine: they do not follow onto a node (they are not there).
        var plan = AppNetworks.Plan(members, [(4, 2), (4, 1), (6, 1), (7, 1)], Naming, [Media]);

        Assert.Equal(["matos"], plan.Of(4));
        Assert.Equal(["matos-own-secret"], plan.Of(6));
        Assert.Equal(["matos-net-media"], plan.Of(7));
        Assert.Equal(7, plan.NodeOf(4));
        Assert.Null(plan.NodeOf(3));

        // The system parts stay on All apps of this machine; MatOS joins nothing of a node (the group of this machine it joins anyway).
        Assert.Equal(["matos"], plan.Of(1));
        Assert.Equal(["matos"], plan.Of(2));
        Assert.Equal(["matos", "matos-net-media"], plan.Self);
        Assert.Equal(["matos"], plan.Networks);
        Assert.False(plan.HasChoices);

        // A node has its own networks: All apps there, the own network, the group; a group spans no two computers.
        Assert.Equal(["matos", "matos-own-secret", "matos-net-media"], plan.On(7));
        Assert.Equal(["matos-net-media"], plan.On(9));
        Assert.Equal([7L, 9L], plan.Nodes);

        // Nextcloud reaches Collabora on its node, not Paperless on this machine (the same name, another network); Jellyfin not Immich (the same group, another node).
        Assert.Equal([5L], plan.Reaches(4).Select(r => r.App));
        Assert.DoesNotContain(plan.Reaches(3), r => r.App is 4 or 5);
        Assert.Empty(plan.Reaches(7));
        Assert.Equal([4L, 5L], plan.Members("matos", 7));
        Assert.Equal([1L, 2L, 3L], plan.Members("matos"));
        Assert.Empty(plan.NeededBy(7, [8]));
    }

    [Fact]
    public void A_stored_web_route_alone_makes_the_provider_follow()
    {
        // A proxy MatOS does not know by its role: the binding web.route is enough.
        var plan = AppNetworks.Plan([Member(1, "router"), Member(2, "app", "own")], [(2, 1)], Naming, []);
        Assert.Equal(["matos", "matos-own-app"], plan.Of(1));
    }

    [Fact]
    public void A_provider_that_came_after_the_app_follows_it_once_it_is_bound()
    {
        // A store app (not an engine) that provides something: installed after the app with its own network, it is on All apps until the binding is stored, then it
        // is on the app's own network too, and the app needs it there.
        var before = AppNetworks.Plan([Member(1, "matcms", "own"), Member(2, "matcmscloud")], [], Naming, []);
        Assert.True(before.IsDefault(2));
        Assert.True(before.HasChoices);

        var after = AppNetworks.Plan([Member(1, "matcms", "own"), Member(2, "matcmscloud")], [(1, 2)], Naming, []);
        Assert.Equal(["matos", "matos-own-matcms"], after.Of(2));
        Assert.Equal([2L], after.NeededBy(1, [2, 3]));

        // Back on All apps the app needs nobody on a network of its own.
        var back = AppNetworks.Plan([Member(1, "matcms"), Member(2, "matcmscloud")], [(1, 2)], Naming, []);
        Assert.Empty(back.NeededBy(1, [2]));
        Assert.False(back.HasChoices);
    }

    [Fact]
    public void An_engine_stays_on_All_apps_whatever_its_variable_says()
    {
        // A choice that reached an engine another way than the pages (the MCP tools): it is on All apps and still follows the apps that use it.
        var plan = AppNetworks.Plan([Member(1, "matcad", "own", proxy: true, system: true), Member(2, "paperless", "own")], [(2, 1)], Naming, []);
        Assert.Equal(["matos", "matos-own-paperless"], plan.Of(1));
        Assert.DoesNotContain("matos-own-matcad", plan.Networks);
    }

    [Fact]
    public void An_empty_group_is_a_network_of_MatOS_too()
    {
        var plan = AppNetworks.Plan([Member(1, "app")], [], Naming, [Media]);
        Assert.Equal(["matos", "matos-net-media"], plan.Self);
        Assert.Empty(plan.Members("matos-net-media"));
    }

    [Fact]
    public void Who_sees_whom_is_who_shares_a_network()
    {
        var plan = AppNetworks.Plan(
            [Member(1, "matcad", proxy: true, system: true), Member(2, "paperless", "own"), Member(3, "jellyfin", "g:media"), Member(4, "immich", "g:media"), Member(5, "notes")],
            [], Naming, [Media]);

        Assert.Equal([1L], plan.Reaches(2).Select(r => r.App));
        Assert.Equal([1L, 4L], plan.Reaches(3).Select(r => r.App).Order());
        Assert.Equal(["matos-net-media"], plan.Reaches(3).Single(r => r.App == 4).Through);
        Assert.Equal([1L], plan.Reaches(5).Select(r => r.App));
        Assert.Equal([2L, 3L, 4L, 5L], plan.Reaches(1).Select(r => r.App).Order());
    }

    [Fact]
    public void Own_networks_are_known_by_their_name()
    {
        Assert.True(Naming.IsOwn("matos-own-paperless"));
        Assert.Equal("paperless", Naming.OwnerOf("matos-own-paperless"));
        Assert.Null(Naming.OwnerOf("matos-net-media"));
        Assert.False(Naming.IsOwn("matos"));
    }

    // ------------------------------------------------------------------ the compose file

    private const string GoldenEntry = """
        x-matos:
          id: golden
          name: Golden
          tagline: A test entry
          category: Tools
          ui: { service: web, port: 8080 }
          shared: [proxy]
        services:
          web:
            image: nginx:1.27
            environment:
              A: "1"
            volumes:
              - data:/data
          proxy:
            image: caddy:2
            ports:
              - "80:80"
          db:
            image: postgres:16
            volumes:
              - db-data:/var/lib/postgresql/data
        volumes:
          data: {}
          db-data: {}
        networks:
          default:
            ipam:
              config:
                - subnet: 10.253.240.0/24
        """;

    /// <summary>What the renderer wrote for <see cref="GoldenEntry"/> before the choice of networks existed (taken from the code of then, commit 4f2f94e).</summary>
    private const string GoldenBefore = """
        x-matos:
          id: golden
          name: Golden
          tagline: A test entry
          category: Tools
          ui: {service: web, port: 8080}
          shared: [proxy]
        services:
          web:
            image: nginx:1.27
            environment:
              A: "1"
              MAT_INTERNAL_URL: "${MAT_INTERNAL_URL:-}"
            volumes:
            - data:/data
            container_name: matos-golden-web
            labels:
              matos.managed: "true"
              matos.app: "golden"
              matos.instance: "golden"
              matos.service: "web"
            extra_hosts:
            - "pc-terminal:host-gateway"
            networks:
            - default
            - matos
          proxy:
            image: caddy:2
            ports:
            - "80:80"
            container_name: matos-golden-proxy
            labels:
              matos.managed: "true"
              matos.app: "golden"
              matos.instance: "golden"
              matos.service: "proxy"
            extra_hosts:
            - "pc-terminal:host-gateway"
            networks:
            - default
            - matos
          db:
            image: postgres:16
            volumes:
            - db-data:/var/lib/postgresql/data
            container_name: matos-golden-db
            labels:
              matos.managed: "true"
              matos.app: "golden"
              matos.instance: "golden"
              matos.service: "db"
            extra_hosts:
            - "pc-terminal:host-gateway"
        volumes:
          data: {}
          db-data: {}
        networks:
          default:
            ipam:
              config:
              - subnet: 10.253.240.0/24
          matos:
            name: matos
            external: true
        x-matdock:
          name: "Golden"
          description: "A test entry"
          category: "Tools"

        """;

    private static InstalledApp Golden(long? node = null)
        => new() { Slug = "golden", Name = "Golden", ProjectName = "matos-golden", UiService = "web", UiPort = 8080, HostPort = 8100, NodeId = node, NodeAddress = node is null ? null : "vm1" };

    private static string RenderGolden(IReadOnlyList<string>? networks, InstalledApp? app = null)
        => Renderer().Render(CatalogParser.Parse(GoldenEntry, "golden.yml"), app ?? Golden(), ["MAT_INTERNAL_URL"], new ComposePorts(false, []), thisHost: "pc-terminal", networks: networks);

    [Fact]
    public void All_apps_renders_the_compose_file_byte_for_byte_as_before()
    {
        // No needless re-creation of a container on the next update: an app that never chose is written exactly as it was.
        Assert.Equal(GoldenBefore.ReplaceLineEndings("\n"), RenderGolden(null));
        Assert.Equal(GoldenBefore.ReplaceLineEndings("\n"), RenderGolden([]));
        Assert.Equal(GoldenBefore.ReplaceLineEndings("\n"), RenderGolden(["matos"]));
    }

    [Fact]
    public void Every_built_in_entry_renders_the_same_with_the_default_networks()
    {
        var catalog = new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogService>.Instance);
        foreach (var entry in catalog.GetAll())
        {
            var app = new InstalledApp { Slug = entry.Id, Name = entry.Name, ProjectName = "matos-" + entry.Id, UiService = entry.Ui?.Service, UiPort = entry.Ui?.Port, HostPort = 8100 };
            Assert.Equal(Renderer().Render(entry, app), Renderer().Render(entry, app, networks: ["matos"]));
        }
    }

    [Fact]
    public void Its_own_network_and_a_group_go_to_the_web_service_and_the_shared_ones_never_to_the_database()
    {
        var compose = new DeserializerBuilder().Build().Deserialize<Dictionary<string, object>>(RenderGolden(["matos-own-golden", "matos-net-media"]));
        var services = (IDictionary<object, object>)compose["services"];

        IEnumerable<string> NetworksOf(string service) => ((IList<object>)((IDictionary<object, object>)services[service])["networks"]).Select(n => n.ToString()!);
        Assert.Equal(["default", "matos-own-golden", "matos-net-media"], NetworksOf("web"));
        Assert.Equal(["default", "matos-own-golden", "matos-net-media"], NetworksOf("proxy"));
        Assert.False(((IDictionary<object, object>)services["db"]).ContainsKey("networks"));

        // Each an external network under its own name; All apps is not there when it was not chosen; the entry's own default stays.
        var networks = (IDictionary<object, object>)compose["networks"];
        Assert.Equal(["default", "matos-own-golden", "matos-net-media"], networks.Keys.Select(k => k.ToString()!));
        var own = (IDictionary<object, object>)networks["matos-own-golden"];
        Assert.Equal("matos-own-golden", own["name"]);
        Assert.Equal("true", own["external"].ToString());
    }

    [Fact]
    public void A_provider_on_all_apps_and_more_keeps_all_apps_first()
    {
        var text = RenderGolden(["matos", "matos-own-paperless"]);
        Assert.Equal(new HashSet<string> { "matos", "matos-own-paperless" }, AppNetworks.Deployed(text, ["web", "proxy"]));
        Assert.Contains("    networks:\n    - default\n    - matos\n    - matos-own-paperless\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_app_on_another_node_joins_the_networks_of_its_node_given_and_none_without()
    {
        // Without networks (MatDock cannot make them): the network of its own project, exactly as before.
        var alone = RenderGolden(null, Golden(node: 3));
        Assert.DoesNotContain("external", alone, StringComparison.Ordinal);
        Assert.DoesNotContain("    networks:", alone, StringComparison.Ordinal);

        // With them: the networks of its node as external networks, the port of its page published all the same, no host alias of this machine.
        var text = RenderGolden(["matos", "matos-own-golden"], Golden(node: 3));
        Assert.Equal(new HashSet<string> { "matos", "matos-own-golden" }, AppNetworks.Deployed(text, ["web", "proxy"]));
        Assert.Contains("8100:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("host-gateway", text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_networks_of_a_deployed_stack_are_read_back()
    {
        Assert.Equal(new HashSet<string> { "matos" }, AppNetworks.Deployed(GoldenBefore, ["web", "proxy"]));
        Assert.Empty(AppNetworks.Deployed(GoldenBefore, ["db"]));
        Assert.Empty(AppNetworks.Deployed(null, ["web"]));
        Assert.Empty(AppNetworks.Deployed("not: [yaml", ["web"]));

        // A network the stack declares itself (not external) is the project's, not managed here; a map of networks on the service is read too.
        var map = """
            services:
              web:
                image: x
                networks:
                  back: {}
                  shared-key: {}
            networks:
              back: {}
              shared-key:
                name: matos-net-media
                external: true
            """;
        Assert.Equal(new HashSet<string> { "matos-net-media" }, AppNetworks.Deployed(map, ["web", null]));
    }

    // ------------------------------------------------------------------ the subnets

    [Fact]
    public void Without_a_range_Docker_chooses_the_subnet()
    {
        var (subnet, error) = SubnetPool.Next(null, ["10.0.0.0/24"]);
        Assert.Null(subnet);
        Assert.Null(error);
    }

    [Fact]
    public void A_network_gets_the_first_free_24_of_the_range()
    {
        Assert.Equal("10.253.128.0/24", SubnetPool.Next("10.253.128.0/20", []).Subnet);
        Assert.Equal("10.253.130.0/24", SubnetPool.Next("10.253.128.0/20", ["10.253.128.0/24", "10.253.129.0/24", null, "fd00::/64", "garbage"]).Subnet);

        // A larger network that covers a part of the range takes all of it; the address given inside the range is masked.
        Assert.Equal("10.253.136.0/24", SubnetPool.Next("10.253.130.7/20", ["10.253.128.0/21"]).Subnet);
    }

    [Fact]
    public void A_full_or_unreadable_range_says_so()
    {
        var (full, fullError) = SubnetPool.Next("10.253.128.0/24", ["10.253.128.0/24"]);
        Assert.Null(full);
        Assert.Contains("is used", fullError);

        Assert.Contains("not a range", SubnetPool.Next("10.253.128.0/12", []).Error);
        Assert.Contains("not a range", SubnetPool.Next("fd00::/64", []).Error);
        Assert.Contains("not a range", SubnetPool.Next("nonsense", []).Error);
    }

    [Fact]
    public void Overlapping_networks_are_found()
    {
        Assert.True(SubnetPool.TryParse("172.20.0.0/16", out var a, out var aBits));
        Assert.True(SubnetPool.TryParse("172.20.5.0/24", out var b, out var bBits));
        Assert.True(SubnetPool.Overlaps(a, aBits, b, bBits));
        Assert.True(SubnetPool.TryParse("172.21.0.0/24", out var c, out var cBits));
        Assert.False(SubnetPool.Overlaps(a, aBits, c, cBits));
    }

    // ------------------------------------------------------------------ MatDock (apiVersion 14)

    [Fact]
    public void A_network_of_MatDock_is_read_with_its_mark_and_containers()
    {
        var info = NetworkInfo.Parse(JsonNode.Parse("""
            {"name":"matos-net-media","id":"ab12","driver":"bridge","scope":"local","internal":false,"subnet":"10.253.129.0/24","gateway":"10.253.129.1",
             "builtIn":false,"inUse":true,"managedBy":"matos","description":"MatOS: the group Media","composeProject":null,"labels":{},
             "containers":[{"name":"matos-jellyfin-jellyfin","ipv4":"10.253.129.2"},{"name":"/matos","ipv4":"10.253.129.3"}]}
            """))!;
        Assert.True(info.Ours);
        Assert.Equal("10.253.129.0/24", info.Subnet);
        Assert.Equal(["matos-jellyfin-jellyfin", "matos"], info.Containers.Select(c => c.Name));
        Assert.True(info.InUse);

        Assert.False(NetworkInfo.Parse(JsonNode.Parse("""{"name":"bridge","builtIn":true}"""))!.Ours);
        Assert.True(NetworkInfo.Parse(JsonNode.Parse("""{"name":"old","managedBy":"mattiverse"}"""))!.Ours);
        Assert.Null(NetworkInfo.Parse(JsonNode.Parse("""{"id":"x"}""")));
        Assert.Single(NetworkInfo.ParseAll(JsonNode.Parse("""[{"name":"a"},{"nope":1},42]""")!.AsArray()));
    }

    [Fact]
    public async Task MatOS_makes_and_removes_networks_with_its_mark()
    {
        var handler = new Recorder()
            .Answer("POST networks", """{"name":"matos-own-x","subnet":"10.253.128.0/24","managedBy":"matos","containers":[]}""")
            .Answer("GET networks/matos-missing", null, HttpStatusCode.NotFound);
        var client = new MatDockClient(new Locator(), new Factory(handler));

        var created = await client.CreateNetworkAsync("matos-own-x", "MatOS: x with the system only", "10.253.128.0/24");
        Assert.Equal("10.253.128.0/24", NetworkInfo.Parse(created)!.Subnet);
        var body = handler.Requests[0].Body!;
        Assert.Equal("matos", body["managedBy"]!.GetValue<string>());
        Assert.Equal("10.253.128.0/24", body["subnet"]!.GetValue<string>());
        Assert.Equal("matos-own-x", body["name"]!.GetValue<string>());

        // Without a subnet Docker chooses: the field is left out.
        await client.CreateNetworkAsync("matos-own-y", null, null);
        Assert.False(handler.Requests[1].Body!.AsObject().ContainsKey("subnet"));

        await client.DeleteNetworkAsync("matos-own-x");
        Assert.Equal("DELETE networks/matos-own-x?managedBy=matos", handler.Requests[2].Line);

        await client.ConnectNetworkAsync("matos-own-x", "matos");
        Assert.Equal("POST networks/matos-own-x/connect", handler.Requests[3].Line);
        Assert.Equal("matos", handler.Requests[3].Body!["container"]!.GetValue<string>());

        await client.DisconnectNetworkAsync("matos-own-x", "matos");
        Assert.Equal("POST networks/matos-own-x/disconnect", handler.Requests[4].Line);

        Assert.Null(await client.GetNetworkAsync("matos-missing"));
    }

    [Fact]
    public async Task A_network_is_removed_with_the_mark_MatDock_listed_for_it()
    {
        var handler = new Recorder();
        var client = new MatDockClient(new Locator(), new Factory(handler));

        // The mark of the list alone: an install of Mattiverse made it.
        await client.DeleteNetworkAsync("mattiverse-own-x", "mattiverse");
        Assert.Equal(["DELETE networks/mattiverse-own-x?managedBy=mattiverse"], handler.Requests.Select(r => r.Line));
    }

    [Fact]
    public async Task A_refused_removal_names_its_real_reason_not_the_other_mark()
    {
        // A container is still on it: the mark of MatOS gets "is used", the old mark only "carries another mark". The first is the reason.
        var handler = new Recorder()
            .Answer("DELETE networks/matos-own-x?managedBy=matos", """{"error":"Network \"matos-own-x\" is used by matos-x-web."}""", HttpStatusCode.Conflict)
            .Answer("DELETE networks/matos-own-x?managedBy=mattiverse", """{"error":"Network \"matos-own-x\" carries another mark (matos)."}""", HttpStatusCode.Conflict);
        var client = new MatDockClient(new Locator(), new Factory(handler));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.DeleteNetworkAsync("matos-own-x"));
        Assert.Contains("is used by", ex.Message);
        Assert.DoesNotContain("another mark", ex.Message);

        // With the mark of the list only that one is asked, and its refusal is what the page shows.
        handler.Requests.Clear();
        ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.DeleteNetworkAsync("matos-own-x", "matos"));
        Assert.Contains("is used by", ex.Message);
        Assert.Single(handler.Requests);
    }

    private sealed record Seen(string Line, JsonNode? Body);

    private sealed class Recorder : HttpMessageHandler
    {
        private readonly Dictionary<string, (string? Json, HttpStatusCode Status)> _answers = new();

        public List<Seen> Requests { get; } = [];

        public Recorder Answer(string line, string? json, HttpStatusCode status = HttpStatusCode.OK)
        {
            _answers[line] = (json, status);
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.PathAndQuery.Replace("/api/v1/", string.Empty);
            var text = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add(new Seen($"{request.Method} {path}", string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text)));
            var (json, status) = _answers.TryGetValue($"{request.Method} {path}", out var answer) ? answer : ("{}", HttpStatusCode.OK);
            return new HttpResponseMessage(status) { Content = new StringContent(json ?? """{"error":"No such network."}""", Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Locator : EngineLocator
    {
        public Locator() : base(null!, null!, null!, null!, null!)
        {
        }

        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default)
            => Task.FromResult<EngineEndpoint?>(new EngineEndpoint(null!, "http://engine.test", "key"));
    }
}
