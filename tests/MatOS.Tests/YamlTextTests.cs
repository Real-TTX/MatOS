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
/// an anchor that holds itself, a text nested too deeply. Every way MatOS reads YAML refuses it by its limit. The files here are small enough that MatOS would read them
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

    public static TheoryData<string, string, string> Prepared => new()
    {
        { "lists of lists", Entry(Multiplied()), TooManyValues },
        { "a mapping of mappings", Entry("x-a: &a {" + Pairs("v") + "}\nx-b: {" + Pairs("*a") + "}"), TooManyValues },
        { "a list as a key", Entry("x-a: &a " + List("a", 300) + "\nx-b: &b " + List("*a", 300) + "\nx-k:\n  ? *b\n  : v"), TooManyValues },
        { "the ports of many services", ManyServices("ports", "\"80:80\""), TooManyValues },
        { "the mounts of many services", ManyServices("volumes", "\"data:/data\""), TooManyValues },
        { "a long text", Entry("x-s: &s \"" + new string('x', 10_000) + "\"\nx-r: " + List("*s", 500)), TooManyCharacters },
        { "a list that holds itself", Entry("x-a: &a [*a]"), "&a holds itself" },
        { "a list that holds itself twice", Entry("x-a: &a [*a, *a]"), "&a holds itself" },
        { "a mapping that holds itself", Entry("x-a: &a\n  self: *a"), "&a holds itself" },
        { "a key that holds itself", Entry("x-a:\n  ? &a [*a]\n  : v"), "&a holds itself" },
        { "an inner anchor of the same name", Entry("x-a: &a [&a x, *a]"), "&a holds itself" },
        { "anchors that hold each other", Entry("x-a: &a [&b [*a], *b]"), "&a holds itself" },
        { "an alias before its anchor", Entry("x-a: [*z]\nx-z: &z [a]"), "*z has no anchor &z before it" },
        { "nested too deeply", Entry("x-a: &a 1\nx-b: *a\nx-c: " + new string('[', 101) + new string(']', 101)), "nested too deeply" },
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

    /// <summary>The same without an alias, where YamlDotNet's own limits are the ones that hold.</summary>
    [Theory]
    [InlineData(101)]
    [InlineData(5000)]
    public void YamlNestedTooDeeply_IsNotReadAndNeverThrowsAnythingElse(int depth)
    {
        var yaml = Entry("x-c: " + new string('[', depth) + new string(']', depth));

        Assert.Throws<FormatException>(() => CatalogParser.Parse(yaml, "matos.yml"));
        Assert.Throws<YamlException>(() => YamlText.Load(yaml));
        Assert.Equal(64, ComposeHash.Of(yaml).Length);
        Assert.Empty(AppUpdateRules.ImagesOf(yaml));
        Assert.Empty(ImagePreflight.ImagesOf(yaml, null));
        Assert.False(ImagePreflight.HasLocalImages(yaml));
        Assert.Empty(AppNetworks.Deployed(yaml, ["web"]));
    }

    [Fact]
    public void AnAppSource_ListsAPreparedEntryAsAProblem_AndKeepsItsOtherApps()
    {
        var root = Path.Combine(Path.GetTempPath(), "matos-yaml-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "bad.yml"), Entry(Multiplied()));
            File.WriteAllText(Path.Combine(root, "good.yml"), Entry("x-a: &a [1, 2]\nx-b: *a"));

            var scan = SourceFolder.Scan(new CatalogSourceInfo(7, "My apps", false, null), root);

            Assert.Equal("demo", Assert.Single(scan.Apps).Id);
            var problem = Assert.Single(scan.Problems);
            Assert.Contains(TooManyValues, problem.ToString(), StringComparison.Ordinal);
            Assert.Contains("bad.yml", problem.ToString(), StringComparison.Ordinal);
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
        var plain = "x-a: " + List("\"* * *\"", 60_000);
        Assert.Same(plain, YamlText.Checked(plain));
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
        Assert.Contains("*log", Renderer().Render(app, App()), StringComparison.Ordinal);

        foreach (var ordinary in new[]
        {
            "x-d: &d { restart: always }\nservices:\n  web:\n    <<: *d\n    image: a\n",
            "a: &a [1, &b 2]\nc: [*a, *b]\n",
            "a: &x 1\nb: *x\nc: &x 2\nd: *x\n",
        })
        {
            Assert.Same(ordinary, YamlText.Checked(ordinary));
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
                Assert.True(line.Contains("YamlText.Checked(", StringComparison.Ordinal), $"{Path.GetFileName(file)}: {line.Trim()}");
                readers++;
            }
        }

        Assert.Equal(6, readers);
    }

    private static ComposeRenderer Renderer() => new(Options.Create(new MatOSOptions()));

    private static InstalledApp App() => new() { Slug = "demo", Name = "Demo", ProjectName = "matos-demo", UiService = "web", UiPort = 80, HostPort = 8222 };
}
