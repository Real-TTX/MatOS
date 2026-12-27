using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Networks;
using MatOS.Core.Updates;
using Microsoft.Extensions.Options;
using YamlDotNet.RepresentationModel;

namespace MatOS.Tests;

/// <summary>
/// Services that share a block in the entry (an alias <c>*name</c>, a merge key <c>&lt;&lt;</c>): what MatOS writes into one service (<see cref="ComposeRenderer"/>) is in that
/// one only, and is added to what it takes from the block (docs/CATALOG.md "What MatOS adds").
/// </summary>
public class SharedBlockTests
{
    private const string Meta = "x-matos:\n  id: demo\n  name: Demo\n  ui: { service: web, port: 80 }\n";

    private static readonly string[] Injected = ["SMTP_HOST", "SMTP_PASSWORD"];

    /// <summary>The password of the mail account goes to the web service, never to a database or a worker beside it, however the entry shares its environment.</summary>
    [Theory]
    [InlineData("x-env: &env { TZ: UTC }\nservices:\n  web: { image: a, environment: *env }\n  side: { image: b, environment: *env }\n")]
    [InlineData("services:\n  side: { image: b, environment: &env { TZ: UTC } }\n  web: { image: a, environment: *env }\n")]
    [InlineData("services:\n  web: { image: a, environment: &env [\"TZ=UTC\"] }\n  side: { image: b, environment: *env }\n")]
    [InlineData("services:\n  web: &web { image: a, environment: { TZ: UTC } }\n  side: *web\n")]
    [InlineData("x-all: &all { image: a, environment: { TZ: UTC } }\nservices:\n  web: { <<: *all }\n  side: { <<: *all }\n")]
    [InlineData("x-env: &env { TZ: UTC }\nservices:\n  web: { image: a, environment: { <<: *env } }\n  side: { image: b, environment: { <<: *env } }\n")]
    public void What_the_app_gets_is_in_its_web_service_only(string services)
    {
        var (text, all) = Render(services);

        Assert.Equal(["SMTP_HOST", "SMTP_PASSWORD", "TZ"], Names(all["web"], "environment"));
        Assert.Equal(["TZ"], Names(all["side"], "environment"));
        Assert.Equal(1, text.Split("${SMTP_PASSWORD:-}").Length - 1);
    }

    /// <summary>Labels, ports, networks, names of the host and mounts too: each service has its own.</summary>
    [Fact]
    public void Every_addition_stays_in_its_service()
    {
        var (_, all) = Render("""
            x-labels: &labels { team: blue }
            x-ports: &ports ["9000:9000"]
            x-hosts: &hosts ["nas:10.0.0.2"]
            x-nets: &nets [back]
            x-mounts: &mounts ["data:/data"]
            services:
              web: { image: a, labels: *labels, ports: *ports, extra_hosts: *hosts, networks: *nets, volumes: *mounts }
              side: { image: b, labels: *labels, ports: *ports, extra_hosts: *hosts, networks: *nets, volumes: *mounts }
            networks: { back: }
            volumes: { data: }
            """, thisHost: "server.lan", mounts: [new AppMount("web", "more", "/more", ReadOnly: true)]);

        Assert.Equal("web", Value(all["web"], "labels", "matos.service"));
        Assert.Equal("side", Value(all["side"], "labels", "matos.service"));
        Assert.Equal("blue", Value(all["side"], "labels", "team"));
        Assert.Equal(["8190:80", "9000:9000"], Names(all["web"], "ports"));
        Assert.Equal(["9000:9000"], Names(all["side"], "ports"));
        Assert.Equal(["back", "default", "matos"], Names(all["web"], "networks"));
        Assert.Equal(["back"], Names(all["side"], "networks"));
        Assert.Equal(["nas:10.0.0.2", "server.lan:host-gateway"], Names(all["web"], "extra_hosts"));
        Assert.Equal(["nas:10.0.0.2", "server.lan:host-gateway"], Names(all["side"], "extra_hosts"));
        Assert.Equal(["data:/data", "matos-mount-1:/more:ro"], Names(all["web"], "volumes"));
        Assert.Equal(["data:/data"], Names(all["side"], "volumes"));
    }

    /// <summary>What a service takes over with a merge key stays when MatOS adds to it, as Docker Compose reads it: its own word wins, then the first of several blocks.</summary>
    [Fact]
    public void What_a_service_takes_over_stays()
    {
        var (_, all) = Render("""
            x-base: &base
              restart: always
              environment: { TZ: UTC, DB_PASSWORD: "${DB_PASSWORD}" }
              labels: { team: blue }
              ports: ["9000:9000"]
              networks: [back]
              volumes: ["data:/data"]
            x-more: &more { restart: "no", init: true, environment: { LOST: 1 } }
            x-mail: &mail { SMTP_HOST: "mail.example.org", A: base }
            services:
              web:
                <<: [*base, *more]
                image: a
              side:
                image: b
                <<: *base
                restart: unless-stopped
                environment: { <<: *mail, A: own }
              third:
                "<<": text
                image: c
            networks: { back: }
            volumes: { data: }
            """, mounts: [new AppMount("web", "more", "/more", ReadOnly: false)]);

        Assert.Equal(["DB_PASSWORD", "SMTP_HOST", "SMTP_PASSWORD", "TZ"], Names(all["web"], "environment"));
        Assert.Equal("blue", Value(all["web"], "labels", "team"));
        Assert.Equal(["8190:80", "9000:9000"], Names(all["web"], "ports"));
        Assert.Equal(["back", "default", "matos"], Names(all["web"], "networks"));
        Assert.Equal(["data:/data", "matos-mount-1:/more"], Names(all["web"], "volumes"));
        Assert.Equal("always", ((YamlScalarNode)all["web"]["restart"]).Value);
        Assert.Equal("true", ((YamlScalarNode)all["web"]["init"]).Value);
        Assert.Equal("unless-stopped", ((YamlScalarNode)all["side"]["restart"]).Value);
        Assert.Equal("own", Value(all["side"], "environment", "A"));
        Assert.Equal("blue", Value(all["side"], "labels", "team"));
        Assert.DoesNotContain(all["web"].Children.Keys.Concat(all["side"].Children.Keys), k => k is YamlScalarNode { Value: "<<" });
        Assert.Equal("text", ((YamlScalarNode)all["third"]["<<"]).Value);

        // A name the block of the service sets stays as the entry writes it.
        var (_, named) = Render("x-mail: &mail { SMTP_HOST: mail.example.org }\nservices:\n  web: { image: a, environment: { <<: *mail } }\n");
        Assert.Equal("mail.example.org", Value(named["web"], "environment", "SMTP_HOST"));
    }

    /// <summary>A name given twice means the last block before the alias; the written file has no names left that could mean another one.</summary>
    [Fact]
    public void An_anchor_given_twice_keeps_both_blocks()
    {
        var (text, all) = Render("services:\n  web: { image: a, environment: &e { ONE: 1 }, tmpfs: *e }\n  side: { image: b, environment: &e { TWO: 2 } }\n  last: { image: c, environment: *e }\n");

        Assert.Equal(["ONE", "SMTP_HOST", "SMTP_PASSWORD"], Names(all["web"], "environment"));
        Assert.Equal(["TWO"], Names(all["side"], "environment"));
        Assert.Equal(["TWO"], Names(all["last"], "environment"));
        Assert.DoesNotContain("*e", text, StringComparison.Ordinal);
        Assert.DoesNotContain("&e", text, StringComparison.Ordinal);
    }

    /// <summary>A variable without a value is one the container gets from outside, an empty one is empty: written out they are still what they were.</summary>
    [Fact]
    public void Values_are_written_as_they_were()
    {
        var (text, all) = Render("x-env: &env\n  NONE:\n  TILDE: ~\n  NULL_WORD: null\n  EMPTY: \"\"\n  EMPTY2: ''\n  YES: \"yes\"\n  NUMBER: 010\n  TEXT: '010'\n  LINES: |\n    a\n    b\n"
            + "services:\n  web: { image: a, environment: *env }\n  side:\n    image: b\n    environment: *env\n");

        foreach (var service in new[] { "web", "side" })
        {
            var values = ((YamlMappingNode)all[service]["environment"]).Children.ToDictionary(c => ((YamlScalarNode)c.Key).Value!, c => (YamlScalarNode)c.Value);
            Assert.Equal(["", "~", "null", "", "", "yes", "010", "010", "a\nb\n"], new[] { "NONE", "TILDE", "NULL_WORD", "EMPTY", "EMPTY2", "YES", "NUMBER", "TEXT", "LINES" }.Select(n => values[n].Value ?? ""));
            Assert.All(["NONE", "TILDE", "NULL_WORD", "NUMBER"], n => Assert.Equal(YamlDotNet.Core.ScalarStyle.Plain, values[n].Style));
            Assert.All(["EMPTY", "EMPTY2", "YES", "TEXT"], n => Assert.NotEqual(YamlDotNet.Core.ScalarStyle.Plain, values[n].Style));
        }

        Assert.DoesNotContain("*env", text, StringComparison.Ordinal);

        // Written in a line, a key without a value stays one: { data: } is a volume, { data: "" } is none.
        var (line, _) = Render("services:\n  web: { image: a, environment: { NONE: , EMPTY: \"\" }, volumes: [\"data:/data\"] }\nvolumes: { data: }\n");
        Assert.Matches("(?m)^  data: ?$", line);
        Assert.Matches("(?m)^      NONE: ?$", line);
        Assert.Matches("(?m)^      EMPTY: \"\"$", line);
    }

    /// <summary>A service that extends the web service gets all of its environment from Docker Compose: what MatOS gave the web service is empty in it, what the entry says stays.</summary>
    [Theory]
    [InlineData("extends: web", "", "")]
    [InlineData("extends: { service: web }", "", "")]
    [InlineData("extends: { service: web }, environment: [\"SMTP_HOST=own\"]", "own", "")]
    [InlineData("extends: { service: web }, environment: { SMTP_PASSWORD: own }", "", "own")]
    [InlineData("extends: { service: web, file: docker-compose.yml }", "", "")]
    [InlineData("extends: { service: web, file: }", "", "")]
    [InlineData("extends: \"${UI:-web}\"", "", "")]
    [InlineData("!!str extends: web", "", "")]
    [InlineData("extends: { service: db }", null, null)]
    public void A_service_that_extends_the_web_service_has_no_password(string side, string? host, string? password)
    {
        var (_, all) = Render($"services:\n  side: {{ {side} }}\n  web: {{ image: a, environment: {{ TZ: UTC }} }}\n  db: {{ image: c }}\n  last: {{ extends: side }}\n");

        Assert.Equal("${SMTP_PASSWORD:-}", Value(all["web"], "environment", "SMTP_PASSWORD"));
        Assert.Equal(host, Of("SMTP_HOST"));
        Assert.Equal(password, Of("SMTP_PASSWORD"));
        Assert.False(all["last"].Children.ContainsKey(new YamlScalarNode("environment")));

        string? Of(string name) => (all["side"].Children.TryGetValue(new YamlScalarNode("environment"), out var node) ? node : null) switch
        {
            YamlMappingNode map => map.Children.TryGetValue(new YamlScalarNode(name), out var value) ? ((YamlScalarNode)value).Value : null,
            YamlSequenceNode list => list.Children.Select(v => ((YamlScalarNode)v).Value!.Split('=', 2)).FirstOrDefault(v => v[0] == name)?[1],
            _ => null,
        };
    }

    /// <summary>What the web service takes over from a service it extends is the entry's own word: MatOS leaves it, and it is not emptied in the next one.</summary>
    [Fact]
    public void A_value_from_an_extended_service_stays()
    {
        var (_, all) = Render("services:\n  base: { image: a, environment: { SMTP_HOST: own.example.org } }\n  mid: { extends: base }\n  web: { extends: mid }\n  side: { extends: web }\n  a: { extends: b }\n  b: { extends: a }\n");

        Assert.Equal(["SMTP_PASSWORD"], Names(all["web"], "environment"));
        Assert.Equal(["SMTP_PASSWORD"], Names(all["side"], "environment"));
        Assert.Equal("", Value(all["side"], "environment", "SMTP_PASSWORD"));
    }

    /// <summary>A key written with a tag is the same key: once in the file, else Docker Compose refuses it.</summary>
    [Fact]
    public void A_key_with_a_tag_is_written_once()
    {
        var (text, all) = Render("x-b: &b { !!str image: a, !!str labels: { team: blue } }\nservices:\n  web: { <<: *b, image: b }\n  side: { <<: *b, !!str image: c }\n");

        Assert.Equal("b", ((YamlScalarNode)all["web"]["image"]).Value);
        Assert.Equal("c", ((YamlScalarNode)all["side"]["image"]).Value);
        Assert.Equal("blue", Value(all["web"], "labels", "team"));
        Assert.Equal("web", Value(all["web"], "labels", "matos.service"));
        Assert.DoesNotContain("!!str", text, StringComparison.Ordinal);
    }

    /// <summary>A small entry never becomes a file without end: its lines get the indentation of every place they are repeated at, and its levels add up.</summary>
    [Fact]
    public void What_is_written_out_has_a_limit()
    {
        var lines = string.Concat(Enumerable.Repeat("  a\n", 1000));
        var wide = $"x-t: &t |\n{lines}x-u: {new string('[', 90)}{string.Join(',', Enumerable.Repeat(" *t ", 1000))}, {{ n: }}{new string(']', 90)}\nservices:\n  web: {{ image: a }}\n";
        Assert.Contains("written out", Assert.Throws<YamlDotNet.Core.YamlException>(() => Render(wide)).Message, StringComparison.Ordinal);

        var chain = "x-0: &a0 [a]\n" + string.Concat(Enumerable.Range(1, 30).Select(i => $"x-{i}: &a{i} {new string('[', 96)}*a{i - 1} {new string(']', 96)}\n"));
        Assert.Contains("nested too deeply", Assert.ThrowsAny<Exception>(() => Render(chain + "services:\n  web: { image: a, x-d: *a30 , <<: {} }\n")).Message, StringComparison.Ordinal);

        // 99 levels are fine written out and as an alias, and the file MatOS writes can be read again.
        var most = $"x-0: &a {new string('[', 50)}{new string(']', 50)}\nx-1: {new string('[', 49)}*a {new string(']', 49)}\nservices:\n  web: {{ image: a }}\n";
        Assert.NotNull(CatalogParser.Parse(Render(most).Text, "demo.yml"));
        Assert.ThrowsAny<Exception>(() => Render(most.Replace("x-1: [", "x-1: [[", StringComparison.Ordinal).Replace("]\nservices", "]]\nservices", StringComparison.Ordinal)));
    }

    /// <summary>
    /// An app installed when MatOS did not see the volumes of a shared block: the volume its person mounted at that place is the choice for the folder now, so the app keeps
    /// its data. One that was mounted read-only stops the deploy instead.
    /// </summary>
    [Fact]
    public void A_volume_at_the_place_of_a_new_folder_becomes_its_choice()
    {
        var entry = CatalogParser.Parse(Meta + "x-base: &base { image: a, volumes: [\"data:/data\", \"cache:/cache\"] }\nservices:\n  web: { <<: *base }\nvolumes: { data: , cache: }\n", "demo.yml");
        var none = new Dictionary<string, string?>();
        List<string> errors = [];

        var values = AppVariables.Resolve(entry, none, new Dictionary<string, string> { [AppMounts.Key] = "web|nas|/data/|rw;web|photos|/mnt/photos|ro" }, errors);
        Assert.Empty(errors);
        Assert.Equal(new Dictionary<string, string> { ["data"] = "nas" }, AppVariables.Folders(entry, values));
        Assert.Equal([new AppMount("web", "photos", "/mnt/photos", ReadOnly: true)], AppVariables.Mounts(values));
        Assert.Equal(values, AppVariables.Resolve(entry, none, values, errors));

        AppVariables.Resolve(entry, none, new Dictionary<string, string> { [AppMounts.Key] = "web|nas|/data|ro" }, errors);
        Assert.Contains("read-only", Assert.Single(errors), StringComparison.Ordinal);

        // The folder was there before: its choice stays. And what the person types is theirs.
        Assert.Equal("", AppVariables.Resolve(entry, none, new Dictionary<string, string> { ["MATOS_FOLDER_DATA"] = "", [AppMounts.Key] = "web|nas|/data|rw" }, [])["MATOS_FOLDER_DATA"]);
        Assert.Equal("", AppVariables.Resolve(entry, new Dictionary<string, string?> { [AppMounts.Key] = "" }, new Dictionary<string, string> { [AppMounts.Key] = "web|nas|/data|rw" }, [])["MATOS_FOLDER_DATA"]);
    }

    /// <summary>An entry may write the shared network down itself, in a shared block or not: the app is on its plan then, never deployed again for it.</summary>
    [Theory]
    [InlineData("x-base: &base { image: a, networks: [default, matos, proxy] }\nservices:\n  web: { <<: *base }\n")]
    [InlineData("services:\n  web: { image: a, networks: [default, matos, proxy] }\n")]
    public void A_network_the_entry_names_itself_matches_the_plan(string services)
    {
        var yaml = Meta + services + "networks: { matos: { external: true }, proxy: { external: true } }\n";
        var entry = CatalogParser.Parse(yaml, "demo.yml");
        var app = new InstalledApp { Slug = "demo", Name = "Demo", CatalogId = "demo", ProjectName = "matos-demo", UiService = "web", UiPort = 80, HostPort = 8190 };
        foreach (string[] plan in new[] { ["matos"], ["matos", "matos-demo"], new[] { "matos-demo" } })
        {
            var text = new ComposeRenderer(Options.Create(new MatOSOptions())).Render(entry, app, networks: plan);
            Assert.Equal(plan.Order(), AppService.NetworksIn(entry, text, plan).Order());
        }
    }

    /// <summary>What MatOS reads from an entry is what the written file has: the image, the ports, the networks and the mounts of a shared block are those of its services.</summary>
    [Fact]
    public void What_a_service_takes_over_is_read_too()
    {
        const string Entry = """
            x-base: &base
              image: a:1
              ports: ["9000:9000"]
              networks: [proxy]
              volumes: ["data:/data"]
            x-built: &built { build: . }
            services:
              web: { <<: *base }
              side: { <<: [*base], image: b:2, ports: ["9001:9001"] }
            networks: { proxy: { external: true } }
            volumes: { data: }
            """;
        var entry = CatalogParser.Parse(Meta + Entry, "demo.yml");
        var (text, _) = Render(Entry);

        Assert.Equal(["web:/data", "side:/data"], entry.Folders.Single().Mounts);
        Assert.Equal([9000, 9001], entry.FixedPorts.Select(p => p.HostPort).Order());
        Assert.Equal([9000], ComposeRenderer.DeclaredHostPorts(entry, "web"));
        foreach (var compose in new[] { Entry, text })
        {
            Assert.Equal(new Dictionary<string, string> { ["web"] = "a:1", ["side"] = "b:2" }, AppUpdateRules.ImagesOf(compose));
            Assert.Equal(["a:1", "b:2"], ImagePreflight.ImagesOf(compose, null).Select(i => i.Reference));
            Assert.Contains("proxy", AppNetworks.Deployed(compose, ["web"]));
        }

        // The entry's own network is not one MatOS put the app on.
        Assert.Equal(["matos"], AppNetworks.Deployed(text, ["web"]).Except(AppNetworks.Deployed(Entry, ["web"])));
        Assert.False(ImagePreflight.HasLocalImages(Entry));
        Assert.True(ImagePreflight.HasLocalImages(Entry.Replace("web: { <<: *base }", "web: { <<: *built }", StringComparison.Ordinal)));
    }

    private static (string Text, Dictionary<string, YamlMappingNode> Services) Render(string services, string? thisHost = null, IReadOnlyList<AppMount>? mounts = null)
    {
        var app = new InstalledApp { Slug = "demo", Name = "Demo", CatalogId = "demo", ProjectName = "matos-demo", UiService = "web", UiPort = 80, HostPort = 8190 };
        var text = new ComposeRenderer(Options.Create(new MatOSOptions())).Render(CatalogParser.Parse(Meta + services, "demo.yml"), app, Injected, mounts: mounts, thisHost: thisHost);
        var root = (YamlMappingNode)YamlText.Load(text).Documents[0].RootNode;
        return (text, ((YamlMappingNode)root["services"]).Children.ToDictionary(s => ((YamlScalarNode)s.Key).Value!, s => (YamlMappingNode)s.Value));
    }

    /// <summary>The names in a block of a service: the keys of a mapping, the entries of a list up to their "=".</summary>
    private static List<string> Names(YamlMappingNode service, string block) => (service.Children.TryGetValue(new YamlScalarNode(block), out var node) ? node : null) switch
    {
        YamlMappingNode map => map.Children.Keys.Select(k => ((YamlScalarNode)k).Value!).Order(StringComparer.Ordinal).ToList(),
        YamlSequenceNode list => list.Children.Select(k => ((YamlScalarNode)k).Value!.Split('=')[0]).Order(StringComparer.Ordinal).ToList(),
        _ => [],
    };

    private static string? Value(YamlMappingNode service, string block, string name) => ((YamlScalarNode)service[block][name]).Value;
}
