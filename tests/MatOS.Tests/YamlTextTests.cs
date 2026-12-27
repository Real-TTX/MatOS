using System.Security.Cryptography;
using System.Text;
using MatOS.Core.Apps;
using MatOS.Core.Builder;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Networks;
using MatOS.Core.Sources;
using MatOS.Core.Updates;
using Microsoft.Extensions.Options;
using YamlDotNet.Core;

namespace MatOS.Tests;

/// <summary>
/// YAML of anyone (an entry of an app source, a stack changed in the engine) that is written to cost more than its size (<see cref="YamlText"/>): aliases that multiply,
/// an anchor that holds itself, a text nested too deeply, a name repeated with every mount. Every way MatOS reads YAML refuses it by its limit. The files here are small enough that MatOS would read them
/// without the limit too, only then as valid: a test that fails says so and does not hang.
/// </summary>
public class YamlTextTests
{
    private const string Meta = """
        x-matos:
          id: demo
          name: Demo
          tagline: A demo
          category: tools
          ui: { service: web, port: 80 }

        """;

    private const string Web = """
        services:
          web:
            image: nginx:1
            build: .
            networks: [shared]
        networks:
          shared: { external: true }

        """;

    private const string TooManyValues = "repeat more than 50,000 values";
    private const string TooManyCharacters = "repeat more than 4,000,000 characters";
    private const string TooDeep = "nested too deeply (more than 100 levels)";
    private const string TooManyBlockKeys = "More than 100 of its keys are a list or a mapping";
    private const string InItself = "*a is inside the block of its own anchor &a";

    private static string List(string item, int count) => "[" + string.Join(", ", Enumerable.Repeat(item, count)) + "]";

    private static string Entry(string more) => (Meta + Web + more + "\n").ReplaceLineEndings("\n");

    /// <summary>Each list holds the one before ten times: 111,110 values in 300 characters.</summary>
    private static string Multiplied()
    {
        var text = new StringBuilder("x-l0: &l0 " + List("a", 10) + "\n");
        for (var i = 1; i < 5; i++)
        {
            text.Append($"x-l{i}: &l{i} {List($"*l{i - 1}", 10)}\n");
        }

        return text.ToString();
    }

    private static string Pairs(string value) => string.Join(", ", Enumerable.Range(0, 200).Select(i => $"k{i}: {value}"));

    /// <summary>200 services that share one list of 300: 60,200 values.</summary>
    private static string ManyServices(string key, string item)
        => $"x-list: &list {List(item, 300)}\n" + (Meta + Web).ReplaceLineEndings("\n").Replace("networks:\n  shared", string.Concat(Enumerable.Range(0, 200).Select(i => $"  s{i}: {{ {key}: *list }}\n")) + "networks:\n  shared", StringComparison.Ordinal);

    /// <summary>A list of empty lists, a different one for each number. YamlDotNet gives all of them the same hash, so a mapping compares each with each.</summary>
    private static string BlockKey(int i) => "[" + string.Join(", ", Enumerable.Range(0, 8).Select(bit => (i >> bit & 1) == 1 ? "[[]]" : "[]")) + "]";

    public static TheoryData<string, string, string> Prepared => new()
    {
        { "lists of lists", Entry(Multiplied()), TooManyValues },
        { "a mapping of mappings", Entry("x-a: &a {" + Pairs("v") + "}\nx-b: {" + Pairs("*a") + "}"), TooManyValues },
        { "a list as a key", Entry("x-a: &a " + List("a", 300) + "\nx-b: &b " + List("*a", 300) + "\nx-k:\n  ? *b\n  : v"), TooManyValues },
        { "the ports of many services", ManyServices("ports", "\"80:80\""), TooManyValues },
        { "the mounts of many services", ManyServices("volumes", "\"data:/data\""), TooManyValues },
        { "a long text", Entry("x-s: &s \"" + new string('x', 10_000) + "\"\nx-r: " + List("*s", 500)), TooManyCharacters },
        { "a list that holds itself", Entry("x-a: &a [*a]"), InItself },
        { "a list that holds itself twice", Entry("x-a: &a [*a, *a]"), InItself },
        { "a mapping that holds itself", Entry("x-a: &a\n  self: *a"), InItself },
        { "a key that holds itself", Entry("x-a:\n  ? &a [*a]\n  : v"), InItself },
        // This one has an end, but YamlDotNet writes it as &a [*a, *a]: the stack of the app would have none.
        { "an inner anchor of the same name", Entry("x-a: &a [&a x, *a]"), InItself },
        { "anchors that hold each other", Entry("x-a: &a [&b [*a], *b]"), InItself },
        { "an alias before its anchor", Entry("x-a: [*z]\nx-z: &z [a]"), "*z has no anchor &z before it" },
        { "nested too deeply", Entry("x-a: &a 1\nx-b: *a\nx-c: " + new string('[', 101) + new string(']', 101)), TooDeep },
        // Without an alias as well: the entry's reader skips an unknown key without a limit, and each level there costs as much as all levels above it.
        { "nested too deeply, no alias", Entry("x-c: " + new string('[', 101) + new string(']', 101)), TooDeep },
        { "keys that are lists", Entry("x-k: {" + string.Join(", ", Enumerable.Range(0, 101).Select(i => $"? {BlockKey(i)} : 1")) + "}"), TooManyBlockKeys },
        { "mappings nested too deeply, no end", Entry("x-c: " + string.Concat(Enumerable.Repeat("{a: ", 4000))), TooDeep },
    };

    [Theory]
    [MemberData(nameof(Prepared))]
    public void PreparedYaml_IsRefusedOnEveryWay(string name, string yaml, string why)
    {
        Assert.True(yaml.Length < 20_000, name);

        // The nodes: the renderer, the declared ports, the images, the networks.
        Assert.Contains(why, Assert.Throws<YamlException>(() => YamlText.Load(yaml)).Message, StringComparison.Ordinal);

        // An entry of the store, of an app source, of the App Builder's folder, and a stack MatOS takes over from MatDock.
        Assert.Contains(why, Assert.Throws<FormatException>(() => CatalogParser.Parse(yaml, "matos.yml")).Message, StringComparison.Ordinal);

        var catalog = new CatalogApp { Id = "demo", Name = "Demo", ComposeYaml = yaml };
        Assert.Throws<YamlException>(() => Renderer().Render(catalog, App()));
        Assert.Throws<YamlException>(() => ComposeRenderer.DeclaredHostPorts(catalog, "web"));

        // A stack changed in the engine is one that cannot be read, never an error.
        Assert.Empty(AppUpdateRules.ImagesOf(yaml));
        Assert.Empty(ImagePreflight.ImagesOf(yaml, null));
        Assert.False(ImagePreflight.HasLocalImages(yaml));
        Assert.Empty(AppNetworks.Deployed(yaml, ["web"]));

        // Its hash is the one of the text as it is, as of any text that is not YAML: a comment counts.
        Assert.NotEqual(ComposeHash.Of(yaml), ComposeHash.Of("# a comment\n" + yaml));
        Assert.Equal(ComposeHash.Of(yaml), ComposeHash.Of(yaml.ReplaceLineEndings("\r\n")));
    }

    /// <summary>
    /// Texts YamlDotNet's parser answers with an <see cref="InvalidOperationException"/> or an <see cref="ArgumentException"/>. A stack changed by hand may be one: it
    /// counts as changed, by the hash of its text, and the look for updates goes on with the other apps.
    /// </summary>
    [Theory]
    [InlineData("x-c:\n    y: [a\n  b, c]\n")] // a value of a list that goes on further left than the list may be
    [InlineData("x-c: !<not an address> a\n")]
    [InlineData("x-c: !b a\n%TAG ! \u0085 b\n")]
    [InlineData("...\nx-c: a\n")]
    [InlineData("x-c:\n  ? [a]\n  : 1\n  ? [b]\n  : 2\n")] // valid, but two keys have the same text
    public void BrokenYaml_NeverThrowsAnythingElse(string more)
    {
        foreach (var yaml in new[] { Entry(more), Entry("x-a: &a 1\nx-b: *a\n" + more) })
        {
            Assert.Equal(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(yaml.TrimEnd()))), ComposeHash.Of(yaml));
            Assert.True(Record.Exception(() => YamlText.Load(yaml)) is null or YamlException, more);
            Assert.True(Record.Exception(() => CatalogParser.Parse(yaml, "matos.yml")) is null or FormatException, more);
            Assert.InRange(AppUpdateRules.ImagesOf(yaml).Count, 0, 1);
            Assert.Empty(ImagePreflight.ImagesOf(yaml, null));
            Assert.InRange(AppNetworks.Deployed(yaml, ["web"]).Count, 0, 1);
        }
    }

    /// <summary>Each mount of a volume repeats the name of its service: a name as long as the file, times all its mounts, would be gigabytes.</summary>
    [Fact]
    public void TheNameOfAService_HasALongest()
    {
        static string Named(string name) => Entry("").Replace("networks:\n  shared", $"  ? {name}\n  : volumes: [\"data:/data\", \"gone:/gone\"]\nnetworks:\n  shared", StringComparison.Ordinal) + "volumes:\n  data:\n";

        var longest = new string('n', CatalogParser.MaxServiceName);
        var app = CatalogParser.Parse(Named(longest), "matos.yml");
        Assert.Equal(["web", longest], app.ServiceNames);
        Assert.Equal([longest + ":/data"], Assert.Single(app.Folders).Mounts);

        foreach (var name in new[] { longest + "n", "two words", "\"a:b\"", "\"web\\n\"", "\"\"", "[a]" })
        {
            var message = Assert.Throws<FormatException>(() => CatalogParser.Parse(Named(name), "matos.yml")).Message;
            Assert.Contains("the name of a service is letters, digits, dots, dashes and underscores, at most 128 of them", message, StringComparison.Ordinal);
            Assert.True(message.Length < 250, message);
        }
    }

    /// <summary>A key without a value is null in YAML. One left empty in one entry counts as not there; it never takes the catalog down.</summary>
    [Theory]
    [InlineData("tagline")]
    [InlineData("description")]
    [InlineData("category")]
    [InlineData("role")]
    [InlineData("screenshots")]
    [InlineData("notes")]
    [InlineData("shared")]
    [InlineData("variables")]
    [InlineData("credentials")]
    [InlineData("folders")]
    [InlineData("consumes")]
    public void AnEmptyValueOfAnEntry_CountsAsNotThere(string key)
    {
        const string start = "x-matos:\n  id: demo\n  name: Demo\n";
        var web = Web.ReplaceLineEndings("\n");
        var without = CatalogParser.Parse(start + web, "matos.yml");
        without.ComposeYaml = "";
        foreach (var value in new[] { "", " ~", "\n    -" })
        {
            if (value.Contains('-') && key is "tagline" or "description" or "category" or "role")
            {
                continue;
            }

            var app = CatalogParser.Parse($"{start}  {key}:{value}\n{web}", "matos.yml");
            app.ComposeYaml = "";
            Assert.Equal(System.Text.Json.JsonSerializer.Serialize(without), System.Text.Json.JsonSerializer.Serialize(app));
        }
    }

    /// <summary>The same in an item of a list or a block: the store page asks for a variable without a type as for any other, as text.</summary>
    [Theory]
    [InlineData("variables: [{ key: A, label: Name, type: , default: , help: }]", "variables: [{ key: A, label: Name }]")]
    [InlineData("variables: [{ key: A, label: , required: true }]", "variables: [{ key: A, required: true }]")]
    [InlineData("variables: [{ key: , label: Lost }, { label: Lost, default: x }, { key: A }]", "variables: [{ key: A }]")]
    [InlineData("credentials: [{ label: , value: x }, { label: User, value: }]", "credentials: [{ value: x }, { label: User }]")]
    [InlineData("identity: { callback: , signedOut: , backchannel: }", "identity: {}")]
    [InlineData("home:\n    extras:", "home: {}")]
    [InlineData("consumes: [{ capability: mail.smtp, params: }]", "consumes: [{ capability: mail.smtp }]")]
    public void AnEmptyValueInAnItem_CountsAsNotThere(string empty, string without)
    {
        CatalogApp Read(string line) => CatalogParser.Parse($"x-matos:\n  id: demo\n  name: Demo\n  ui: {{ service: web, port: 80 }}\n  {line}\n{Web.ReplaceLineEndings("\n")}", "matos.yml");
        var (app, expected) = (Read(empty), Read(without));
        app.ComposeYaml = expected.ComposeYaml = "";
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(expected), System.Text.Json.JsonSerializer.Serialize(app));

        // And everything that asks an app for its values takes it.
        Assert.All(app.Variables, v => Assert.False(v.IsSecret));
        var errors = new List<string>();
        var values = AppVariables.Resolve(app, new Dictionary<string, string?> { ["A"] = "typed" }, null, errors);
        Assert.Empty(errors);
        Assert.All(app.Variables, v => Assert.Equal("typed", values[v.Key]));
        Assert.DoesNotContain(string.Empty, values.Keys);
        Assert.All(AppCredentials.Build(app, values), c => Assert.Equal("x", c.Value));
    }

    /// <summary>The store page asks for the defaults of an entry before anything is typed: a variable named twice does not break it.</summary>
    [Fact]
    public void AVariableNamedTwice_HasOneDefault()
    {
        var app = CatalogParser.Parse(Entry("").Replace("  category: tools\n", "  variables: [{ key: PORT, default: 1 }, { key: PORT, default: 2 }, { key: NONE }]\n", StringComparison.Ordinal), "matos.yml");
        Assert.Equal([new KeyValuePair<string, string>("PORT", "2")], AppVariables.Defaults(app));
        Assert.Equal("2", AppVariables.Resolve(app, new Dictionary<string, string?>(), null, [])["PORT"]);
    }

    [Theory]
    [InlineData("id:")]
    [InlineData("name:")]
    [InlineData("consumes: [{ capability: mail.smtp, params: { sender: } }]")]
    [InlineData("home: { extras: [~] }\n  platform: true")]
    [InlineData("ui:\n    service:")]
    public void AnEmptyValueAnEntryNeeds_IsAProblemOfThisEntry(string line)
    {
        var id = line.StartsWith("id", StringComparison.Ordinal) ? "" : "  id: demo\n";
        var name = line.StartsWith("name", StringComparison.Ordinal) ? "" : "  name: Demo\n";

        Assert.StartsWith("matos.yml: ", Assert.Throws<FormatException>(() => CatalogParser.Parse($"x-matos:\n{id}{name}  {line}\n{Web.ReplaceLineEndings("\n")}", "matos.yml")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AnAppSource_ListsAPreparedEntryAsAProblem_AndKeepsItsOtherApps()
    {
        var root = Path.Combine(Path.GetTempPath(), "matos-yaml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "bad.yml"), Entry(Multiplied()));
            File.WriteAllText(Path.Combine(root, "empty.yml"), Entry("").Replace("  category: tools\n", "  consumes: [{ capability: mail.smtp, params: { sender: } }]\n", StringComparison.Ordinal));
            File.WriteAllText(Path.Combine(root, "good.yml"), Entry("x-a: &a [1, 2]\nx-b: *a"));

            var scan = SourceFolder.Scan(new CatalogSourceInfo(7, "My apps", false, null), root);

            Assert.Equal("demo", Assert.Single(scan.Apps).Id);
            Assert.Equal(["bad.yml", "empty.yml"], scan.Problems.Select(p => p.File));
            Assert.Contains(TooManyValues, scan.Problems[0].Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>The limit itself: a list of nine is ten values, so 5,000 aliases of it repeat 50,000.</summary>
    [Fact]
    public void TheLimits_AreWhereTheySay()
    {
        var nine = "x-a: &a " + List("b", 9) + "\nx-b: ";
        Assert.Single(YamlText.Load(nine + List("*a", 5000)).Documents);
        Assert.Contains(TooManyValues, Assert.Throws<YamlException>(() => YamlText.Load(nine + List("*a", 5001))).Message, StringComparison.Ordinal);

        var text = "x-a: &a \"" + new string('x', 40_000) + "\"\nx-b: ";
        Assert.Single(YamlText.Load(text + List("*a", 100)).Documents);
        Assert.Contains(TooManyCharacters, Assert.Throws<YamlException>(() => YamlText.Load(text + List("*a", 101))).Message, StringComparison.Ordinal);

        // Only what aliases repeat counts, never the size of a text: a long file without one is read, stars in its values or not.
        Assert.Single(YamlText.Load("x-a: " + List("\"* * *\"", 60_000)).Documents);

        // 100 levels are read (the mapping of the text is the first), 101 are not.
        static string Nested(int levels) => "x-a: " + new string('[', levels - 1) + new string(']', levels - 1);
        Assert.Single(YamlText.Load(Nested(100)).Documents);
        Assert.Contains(TooDeep, Assert.Throws<YamlException>(() => YamlText.Load(Nested(101))).Message, StringComparison.Ordinal);
    }

    /// <summary>Lists and mappings as keys: a hundred in one text, written out or by an alias, wherever they are. Any number of them as values, and of plain keys.</summary>
    [Fact]
    public void KeysThatAreAListOrAMapping_HaveALimit()
    {
        const string anchors = "x-l: &l [1]\nx-m: &m { a: 1 }\nx-s: &s text\n";
        var kinds = new Func<int, string>[]
        {
            i => $"? {BlockKey(i)}\n    : [{{ a: 1 }}, []]",
            i => $"? {{ a{i}: [1], b: {{ c: 1 }} }}\n    : {{ d: [1], e: {{ f: 1 }} }}",
            i => $"? [{i}]\n    : ? {{ g: 1 }}\n      : *l",
            i => i % 2 == 0 ? "x: 1\n  - ? *l\n    : 1" : "x: 1\n  - ? *m\n    : *m",
        };
        foreach (var (kind, perItem) in kinds.Select((kind, i) => (kind, i == 2 ? 2 : 1)))
        {
            string Text(int count) => anchors + "x-keys:\n  - y: 1\n    " + string.Join("\n    ", Enumerable.Range(0, count).Select(kind)) + "\n";
            Assert.Single(YamlText.Load(Text(100 / perItem)).Documents);
            Assert.Contains(TooManyBlockKeys, Assert.Throws<YamlException>(() => YamlText.Load(Text(100 / perItem + 1))).Message, StringComparison.Ordinal);
        }

        var plain = anchors + "x-keys:\n" + string.Concat(Enumerable.Range(0, 300).Select(i => $"  k{i}: [*l, {{ a: *m, ? *s : [{i}] }}]\n"));
        Assert.Single(YamlText.Load(plain).Documents);
    }

    /// <summary>What compose files do with anchors: a block shared by many services, a merge, an anchor in an anchor, a name given again, one in each document.</summary>
    [Fact]
    public void OrdinaryAnchorsAndAliases_AreReadAsBefore()
    {
        var shared = "    restart: always\n    logging: { driver: local, options: { max-size: 10m } }\n";
        var aliased = Meta + "x-log: &log { driver: local, options: { max-size: 10m } }\nservices:\n  web:\n    image: nginx:1\n"
            + string.Concat(Enumerable.Range(0, 60).Select(i => $"  s{i}:\n    image: a:{i}\n    restart: always\n    logging: *log\n"));
        var written = Meta + "x-log: { driver: local, options: { max-size: 10m } }\nservices:\n  web:\n    image: nginx:1\n"
            + string.Concat(Enumerable.Range(0, 60).Select(i => $"  s{i}:\n    image: a:{i}\n{shared}"));

        var app = CatalogParser.Parse(aliased, "matos.yml");
        Assert.Equal(61, app.ServiceNames.Count);
        Assert.Equal(61, AppUpdateRules.ImagesOf(aliased).Count);
        Assert.Equal(ComposeHash.Of(written), ComposeHash.Of(aliased));
        var rendered = Renderer().Render(app, App());
        Assert.DoesNotContain("*log", rendered, StringComparison.Ordinal);
        Assert.Equal(61, rendered.Split("max-size: 10m").Length - 1);

        foreach (var ordinary in new[]
        {
            "x-d: &d { restart: always }\nservices:\n  web:\n    <<: *d\n    image: a\n",
            "a: &a [1, &b 2]\nc: [*a, *b]\n",
            "a: &x 1\nb: *x\nc: &x 2\nd: *x\n",
        })
        {
            Assert.NotEmpty(YamlText.Load(ordinary).Documents);
            Assert.Equal(ComposeHash.Of(ordinary), ComposeHash.Of("# a comment\n" + ordinary));
        }

        // Every document has anchors of its own.
        Assert.Equal(2, YamlText.Load("a: &x 1\nb: *x\n---\na: &x 2\nb: *x\n").Documents.Count);
        Assert.Throws<YamlException>(() => YamlText.Load("a: &x 1\n---\nb: *x\n"));
    }

    /// <summary>The mounts are found in one walk: each volume has its own, in the order of the services, and none of another.</summary>
    [Fact]
    public void TheDataFolders_HaveTheMountsOfTheirVolume()
    {
        var app = CatalogParser.Parse(Meta + """
            services:
              web:
                image: nginx:1
                volumes: ["data:/data", "/srv:/srv", { type: volume, source: db, target: /db }]
              worker:
                image: nginx:1
                volumes: ["data:/work:ro", "/anonymous"]
            volumes:
              data:
              db:
              unused:
            """, "matos.yml");

        Assert.Equal(["data", "db"], app.Folders.Select(f => f.Volume));
        Assert.Equal(["web:/data", "worker:/work"], app.Folders[0].Mounts);
        Assert.Equal(["web:/db"], app.Folders[1].Mounts);
    }

    /// <summary>The App Builder writes its entry itself: what the AI or the person names something never becomes an anchor or an alias.</summary>
    [Fact]
    public void TheEntryOfTheAppBuilder_HasNoAliases()
    {
        const string text = "*a &a [*a, *a]";
        var manifest = new BuilderManifest { Name = text, Tagline = text, Description = text, Category = text, Port = 8080, DataPath = "/data", Stack = "dotnet" };

        var app = CatalogParser.Parse(BuiltEntry.Render(new BuiltEntryInput("demo", manifest, BuilderSwitches.None, BuiltEntry.ImageOf("demo", 1), "matos-demo-source", 1)), "made-demo.yml");

        Assert.Equal((text, text, text), (app.Name, app.Tagline, app.Description));
    }

    /// <summary>A new way to read YAML goes through <see cref="YamlText"/> as well: nothing in the sources loads or deserializes YAML past it.</summary>
    [Fact]
    public void EveryYamlIsReadThroughYamlText()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "MatOS.slnx")))
        {
            folder = folder.Parent;
        }

        var readers = 0;
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder!.FullName, "src"), "*.cs", SearchOption.AllDirectories)
                     .Where(f => Path.GetFileName(f) != "YamlText.cs" && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)))
        {
            var source = File.ReadAllText(file);
            if (!source.Contains("YamlDotNet", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.DoesNotContain("new YamlStream(", source, StringComparison.Ordinal);
            Assert.DoesNotContain("new Parser(", source, StringComparison.Ordinal);
            foreach (var line in source.Split('\n').Where(l => l.Contains(".Deserialize<", StringComparison.Ordinal) && !l.Contains("JsonSerializer", StringComparison.Ordinal)))
            {
                Assert.True(line.Contains("YamlText.Deserialize<", StringComparison.Ordinal), $"{Path.GetFileName(file)}: {line.Trim()}");
                readers++;
            }
        }

        Assert.Equal(6, readers);
    }

    private static ComposeRenderer Renderer() => new(Options.Create(new MatOSOptions()));

    private static InstalledApp App() => new() { Slug = "demo", Name = "Demo", ProjectName = "matos-demo", UiService = "web", UiPort = 80, HostPort = 8222 };
}
