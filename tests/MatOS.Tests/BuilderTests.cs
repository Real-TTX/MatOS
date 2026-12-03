using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatOS.Core.Builder;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>The App Builder (docs/ARCHITECTURE.md "The App Builder"): the answer of the AI read and checked, the entry, the diff, the zip, the icon, the instructions.</summary>
public class BuilderTests
{
    private const string Icon = "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 128 128\"><rect width=\"128\" height=\"128\" rx=\"28\" fill=\"#2f855a\"/><path d=\"M40 64h48\" stroke=\"#ffffff\" stroke-width=\"10\" stroke-linecap=\"round\" fill=\"none\"/></svg>";

    private static string Answer(string files, string manifest = """{"name":"Recipe Box","tagline":"Recipes","category":"productivity","accent":"#2F855A","stack":"dotnet","port":8080,"dataPath":"/data","summary":"Built it."}""")
        => $"Here it is.\n<<<MANIFEST\n{manifest}\nMANIFEST>>>\n{files}\nThat is all.";

    private static Dictionary<string, string> GoodTree() => new(StringComparer.Ordinal)
    {
        ["Dockerfile"] = "FROM node:24-alpine\nCOPY . .\nCMD [\"node\", \"server.js\"]\n",
        ["icon.svg"] = Icon,
        ["server.js"] = "console.log('hi');\n",
    };

    // ------------------------------------------------------------------ the answer

    [Fact]
    public void Output_ReadsTheManifestTheFilesAndTheDeletes()
    {
        var answer = BuilderOutput.Parse(Answer("<<<FILE src/a.txt\nline 1\nline 2\nFILE>>>\n<<<FILE b.txt\nB\nFILE>>>\n<<<DELETE old.txt>>>"));

        Assert.NotNull(answer.Manifest);
        Assert.Equal("Recipe Box", answer.Manifest!.Name);
        Assert.Equal("Productivity", answer.Manifest.Category);
        Assert.Equal("#2f855a", answer.Manifest.Accent);
        Assert.Equal(BuilderStacks.DotNet, answer.Manifest.Stack);
        Assert.Equal("line 1\nline 2\n", answer.Files["src/a.txt"]);
        Assert.Equal("B\n", answer.Files["b.txt"]);
        Assert.Equal(["old.txt"], answer.Deletes);
        Assert.Empty(answer.Problems);
    }

    [Fact]
    public void Output_DropsAMarkdownFenceAroundAFileAndAroundTheManifest()
    {
        var answer = BuilderOutput.Parse("<<<MANIFEST\n```json\n{\"name\":\"X\"}\n```\nMANIFEST>>>\n<<<FILE a.cs\n```csharp\nclass A {}\n```\nFILE>>>");

        Assert.Equal("X", answer.Manifest!.Name);
        Assert.Equal("class A {}\n", answer.Files["a.cs"]);
    }

    [Fact]
    public void Output_KeepsAFenceThatIsPartOfTheFile()
    {
        var answer = BuilderOutput.Parse("<<<FILE README.md\n# Title\n```\ncode\n```\nFILE>>>");

        Assert.Equal("# Title\n```\ncode\n```\n", answer.Files["README.md"]);
    }

    [Fact]
    public void Output_AFileThatIsNotClosedIsAProblemAndLeftOut()
    {
        var answer = BuilderOutput.Parse("<<<FILE a.txt\nhalf");

        Assert.Empty(answer.Files);
        Assert.Contains(answer.Problems, p => p.Contains("not closed", StringComparison.Ordinal));
    }

    [Fact]
    public void Output_WithoutAManifestKeepsNone()
    {
        var answer = BuilderOutput.Parse("<<<FILE a.txt\nA\nFILE>>>");

        Assert.Null(answer.Manifest);
        Assert.True(answer.HasWork);
    }

    [Fact]
    public void Output_AFileWrittenAndRemovedIsKept()
    {
        var answer = BuilderOutput.Parse("<<<FILE a.txt\nA\nFILE>>>\n<<<DELETE a.txt>>>");

        Assert.Empty(answer.Deletes);
        Assert.True(answer.Files.ContainsKey("a.txt"));
        Assert.NotEmpty(answer.Problems);
    }

    [Theory]
    [InlineData(80, BuilderManifest.DefaultPort)]
    [InlineData(443, BuilderManifest.DefaultPort)]
    [InlineData(70000, BuilderManifest.DefaultPort)]
    [InlineData(3000, 3000)]
    public void Manifest_APortBelow1024OrTooHighBecomesTheDefault(int port, int expected)
    {
        var manifest = new BuilderManifest { Name = "A", Port = port };
        BuilderOutput.Normalize(manifest, []);

        Assert.Equal(expected, manifest.Port);
    }

    [Theory]
    [InlineData("/data", "/data")]
    [InlineData("/var/lib/app/", "/var/lib/app")]
    [InlineData("", "/data")]
    [InlineData("/", "/data")]
    [InlineData("/source", "/data")]
    [InlineData("/source/x", "/data")]
    [InlineData("/etc", "/data")]
    [InlineData("/data/../etc", "/data")]
    [InlineData("data", "/data")]
    [InlineData("/Data With Space", "/data")]
    public void Manifest_TheDataFolderIsAnAbsolutePathOfItsOwn(string path, string expected)
    {
        var manifest = new BuilderManifest { Name = "A", DataPath = path };
        BuilderOutput.Normalize(manifest, []);

        Assert.Equal(expected, manifest.DataPath);
    }

    [Fact]
    public void Manifest_UnknownValuesBecomeSafeOnes()
    {
        var manifest = new BuilderManifest { Name = "  It's\nmine  ", Category = "Stuff", Accent = "red", Stack = "rust" };
        var problems = new List<string>();
        BuilderOutput.Normalize(manifest, problems);

        Assert.Equal("It’s mine", manifest.Name);
        Assert.Equal("Productivity", manifest.Category);
        Assert.Equal(string.Empty, manifest.Accent);
        Assert.Equal(string.Empty, manifest.Stack);
    }

    // ------------------------------------------------------------------ the checks

    [Theory]
    [InlineData("src/App/Program.cs", true)]
    [InlineData("Dockerfile", true)]
    [InlineData(".dockerignore", true)]
    [InlineData("/etc/passwd", false)]
    [InlineData("../x", false)]
    [InlineData("a/../../x", false)]
    [InlineData("a\\b", false)]
    [InlineData("C:x", false)]
    [InlineData("a//b", false)]
    [InlineData("folder/", false)]
    [InlineData("matui/matui.css", false)]
    [InlineData("MatUi/x.css", false)]
    [InlineData(".git/config", false)]
    [InlineData(".env", false)]
    [InlineData("a/-x", false)]
    [InlineData("", false)]
    public void Checks_APathStaysInTheTree(string path, bool ok)
    {
        Assert.Equal(ok, BuilderChecks.PathProblem(path) is null);
    }

    [Fact]
    public void Checks_ApplyWritesOverRemovesAndLeavesOutABadPath()
    {
        var before = new Dictionary<string, string> { ["a"] = "1", ["b"] = "2" };
        var answer = BuilderOutput.Parse("<<<FILE a\nnew\nFILE>>>\n<<<FILE ../x\nbad\nFILE>>>\n<<<DELETE b>>>");
        var problems = new List<string>();

        var tree = BuilderChecks.Apply(before, answer, problems);

        Assert.Equal("new\n", tree["a"]);
        Assert.False(tree.ContainsKey("b"));
        Assert.False(tree.ContainsKey("../x"));
        Assert.Single(problems);
    }

    [Fact]
    public void Checks_AGoodTreeHasNoProblem()
    {
        Assert.Empty(BuilderChecks.Check(GoodTree()));
    }

    [Fact]
    public void Checks_ATreeNeedsADockerfileAndAnIcon()
    {
        var tree = GoodTree();
        tree.Remove("Dockerfile");
        tree.Remove("icon.svg");

        var problems = BuilderChecks.Check(tree);

        Assert.Contains(problems, p => p.Contains("Dockerfile", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.Contains("icon.svg", StringComparison.Ordinal));
    }

    [Fact]
    public void Checks_AFileTooBigOrNotTextIsRefused()
    {
        var tree = GoodTree();
        tree["big.txt"] = new string('x', BuilderChecks.MaxFileBytes + 1);
        tree["bin.dat"] = "a\0b";

        var problems = BuilderChecks.Check(tree);

        Assert.Contains(problems, p => p.StartsWith("big.txt", StringComparison.Ordinal));
        Assert.Contains(problems, p => p.StartsWith("bin.dat", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("const key = 'sk-proj-abcdefghijklmnopqrstuvwxyz012345';")]
    [InlineData("-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n-----END OPENSSH PRIVATE KEY-----")]
    [InlineData("token: ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    public void Checks_ASecretInTheCodeIsRefused(string content)
    {
        var tree = GoodTree();
        tree["config.js"] = content;

        Assert.Contains(BuilderChecks.Check(tree), p => p.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public void Checks_TheWordsOfASecretAreNoSecret()
    {
        Assert.Null(BuilderChecks.SecretIn("var key = Environment.GetEnvironmentVariable(\"MATAI_KEY\"); // the sk- prefix is OpenAI's"));
    }

    [Theory]
    [InlineData("FROM alpine\nRUN --security=insecure echo", "privileged")]
    [InlineData("FROM alpine\nRUN --network=host wget x", "network")]
    [InlineData("FROM alpine\nCOPY /var/run/docker.sock /x", "socket")]
    [InlineData("FROM alpine\nRUN --mount=type=ssh git clone x", "SSH")]
    [InlineData("FROM alpine\nCOPY ../secret /x", "outside")]
    [InlineData("RUN echo", "FROM")]
    public void Checks_ADockerfileAsksForNothingButABuild(string dockerfile, string word)
    {
        Assert.Contains(BuilderChecks.DockerfileProblems(dockerfile), p => p.Contains(word, StringComparison.Ordinal));
    }

    [Fact]
    public void Checks_TheDockerfilesOfTheInstructionsPass()
    {
        foreach (var part in new[] { "dotnet.md", "node.md", "static.md" })
        {
            var text = BuilderInstructions.Read(part);
            var dockerfile = Regex.Match(text, "```\n(FROM[\\s\\S]*?)```").Groups[1].Value;
            Assert.False(string.IsNullOrEmpty(dockerfile), part);
            Assert.Empty(BuilderChecks.DockerfileProblems(dockerfile));
        }
    }

    // ------------------------------------------------------------------ the icon

    [Fact]
    public void Icon_AFlatTileWithAGlyphIsAnIcon()
    {
        Assert.Null(SvgIcon.Problem(Icon));
    }

    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" onload=\"alert(1)\"></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><foreignObject><div/></foreignObject></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><use xlink:href=\"https://evil.example/x.svg#a\"/></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><image href=\"data:image/png;base64,AAAA\"/></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><a href=\"javascript:alert(1)\"><rect/></a></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><style>rect { fill: url(https://evil.example/x) }</style></svg>")]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"><rect style=\"fill:url('http://x')\"/></svg>")]
    [InlineData("<!DOCTYPE svg [<!ENTITY x \"y\">]><svg xmlns=\"http://www.w3.org/2000/svg\">&x;</svg>")]
    [InlineData("<html><svg/></html>")]
    [InlineData("not xml")]
    [InlineData("")]
    public void Icon_AnythingButAPictureIsRefused(string svg)
    {
        Assert.NotNull(SvgIcon.Problem(svg));
    }

    [Fact]
    public void Icon_AReferenceInsideTheFileIsAllowed()
    {
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><defs><path id=\"p\" d=\"M0 0h1\"/></defs><use href=\"#p\"/><rect style=\"fill:url(#p)\"/></svg>";

        Assert.Null(SvgIcon.Problem(svg));
    }

    // ------------------------------------------------------------------ the zip and the diff

    [Fact]
    public void Archive_ATreeComesBackAsItWasAndTheSameTreeIsTheSameZip()
    {
        var tree = GoodTree();
        tree["src/gruss.txt"] = "Grüße\n";

        var zip = SourceArchive.Write(tree);

        Assert.Equal(tree, SourceArchive.Read(zip));
        Assert.Equal(zip, SourceArchive.Write(new Dictionary<string, string>(tree.Reverse())));
    }

    [Fact]
    public void Diff_SaysWhatWasAddedRemovedAndChanged()
    {
        var before = new Dictionary<string, string> { ["a"] = "1\n2\n3\n", ["gone"] = "x\n", ["same"] = "s\n" };
        var after = new Dictionary<string, string> { ["a"] = "1\nzwei\n3\n4\n", ["new"] = "n\n", ["same"] = "s\n" };

        var changes = TextDiff.Compare(before, after);

        Assert.Equal(["a", "gone", "new"], changes.Select(c => c.Path));
        var a = changes[0];
        Assert.Equal(FileChangeKind.Changed, a.Kind);
        Assert.Equal(2, a.Added);
        Assert.Equal(1, a.Removed);
        Assert.Equal(FileChangeKind.Removed, changes[1].Kind);
        Assert.Equal(FileChangeKind.Added, changes[2].Kind);
        Assert.Equal(1, changes[2].Added);
    }

    [Fact]
    public void Diff_TheLinesKeepTheirNumbersAndTheContextIsThreeLines()
    {
        var old = string.Join('\n', Enumerable.Range(1, 20)) + "\n";
        var now = old.Replace("\n10\n", "\nten\n", StringComparison.Ordinal);

        var change = TextDiff.Of("f", FileChangeKind.Changed, old, now);

        var hunk = Assert.Single(change.Hunks);
        Assert.Equal(8, hunk.Lines.Count);
        Assert.Equal(new DiffLine(' ', "7", 7, 7), hunk.Lines[0]);
        Assert.Contains(new DiffLine('-', "10", 10, null), hunk.Lines);
        Assert.Contains(new DiffLine('+', "ten", null, 10), hunk.Lines);
    }

    [Fact]
    public void Diff_ChangesFarApartAreTwoHunks()
    {
        var old = string.Join('\n', Enumerable.Range(1, 30)) + "\n";
        var now = old.Replace("\n2\n", "\nB\n", StringComparison.Ordinal).Replace("\n28\n", "\nX\n", StringComparison.Ordinal);

        Assert.Equal(2, TextDiff.Of("f", FileChangeKind.Changed, old, now).Hunks.Count);
    }

    // ------------------------------------------------------------------ the entry

    private static BuiltEntryInput Input(BuilderSwitches switches)
        => new("recipes", new BuilderManifest { Name = "Recipe \"Box\"", Tagline = "Recipes: all of them", Description = "d", Category = "Productivity", Port = 8080, DataPath = "/data", Stack = "dotnet" },
            switches, BuiltEntry.ImageOf("recipes", 3), "matos-recipes-source", 3);

    [Fact]
    public void Entry_IsAnEntryOfTheCatalogMadeHere()
    {
        var app = CatalogParser.Parse(BuiltEntry.Render(Input(BuilderSwitches.None)), "test");

        Assert.Equal("made-recipes", app.Id);
        Assert.Equal("Recipe \"Box\"", app.Name);
        Assert.Equal("Recipes: all of them", app.Tagline);
        Assert.True(app.MadeHere);
        Assert.Equal(AppRoles.App, app.Role);
        Assert.Equal(BuiltEntry.Service, app.Ui!.Service);
        Assert.Equal(8080, app.Ui.Port);
        Assert.Null(app.Ui.SignIn);
        Assert.False(app.Platform);
        Assert.Empty(app.Consumes);
        Assert.Equal("/builder/icon/recipes?v=3", app.Icon);
        Assert.Contains(app.Folders, f => f.Volume == "data");
        Assert.True(BuiltEntry.Belongs(app, inBuilderFolder: true));
        Assert.False(BuiltEntry.Belongs(app, inBuilderFolder: false));
    }

    [Fact]
    public void Entry_RunsTheLocalImageWithItsDataAndItsSourceReadOnly()
    {
        var compose = BuiltEntry.Render(Input(BuilderSwitches.None));

        var images = MatOS.Core.Apps.ImagePreflight.ImagesOf(compose, null);
        var image = Assert.Single(images);
        Assert.Equal("matos-made/recipes:3", image.Reference);
        Assert.True(image.LocalOnly);
        Assert.Contains("- source:/source:ro", compose, StringComparison.Ordinal);
        Assert.Contains("- data:/data", compose, StringComparison.Ordinal);
        Assert.Contains("external: true", compose, StringComparison.Ordinal);
        Assert.Contains("\"matos-recipes-source\"", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("ports:", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("privileged", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("docker.sock", compose, StringComparison.Ordinal);
    }

    [Fact]
    public void Entry_TheSwitchesAreItsCapabilities()
    {
        var all = new BuilderSwitches(true, true, true, true, true, true);
        var app = CatalogParser.Parse(BuiltEntry.Render(Input(all)), "test");

        Assert.True(app.Platform);
        Assert.Equal(BuiltEntry.SignInPath, app.Ui!.SignIn);
        Assert.Equal([Capabilities.IdentityOidc, Capabilities.MailSmtp, Capabilities.AiOpenAi, Capabilities.Notify], app.Consumes.Select(c => c.Capability));
        Assert.Equal("recipes", app.Consumes.First(c => c.Capability == Capabilities.MailSmtp).Params["sender"]);
        Assert.Equal("/signin-oidc", app.Consumes[0].Params["callback"]);
        Assert.Equal(string.Empty, app.Consumes[0].Params["backchannel"]);
        Assert.Contains("MAT_API_KEY: ${MAT_API_KEY}", app.ComposeYaml, StringComparison.Ordinal);
    }

    [Fact]
    public void Entry_EveryVariableItNamesHasADefaultOrIsGiven()
    {
        foreach (var switches in new[] { BuilderSwitches.None, new BuilderSwitches(true, true, true, true, true, true) })
        {
            var app = CatalogParser.Parse(BuiltEntry.Render(Input(switches)), "test");
            foreach (Match match in Regex.Matches(app.ComposeYaml, @"\$\{([A-Z0-9_]+)(:-[^}]*)?\}"))
            {
                var name = match.Groups[1].Value;
                var given = match.Groups[2].Success || name == "TZ" || (name == ManagedVariables.ApiKey && app.Platform);
                Assert.True(given, $"{name} has no default");
            }
        }
    }

    [Theory]
    [InlineData("10.253.240.0/20", 1, "10.253.240.0/24")]
    [InlineData("10.253.240.0/20", 2, "10.253.241.0/24")]
    [InlineData("10.253.240.0/20", 17, "10.253.240.0/24")]
    [InlineData("10.253.245.7/20", 1, "10.253.240.0/24")]
    [InlineData("10.200.0.0/16", 300, "10.200.43.0/24")]
    [InlineData("10.253.7.0/24", 5, "10.253.7.0/24")]
    [InlineData("10.253.0.0/8", 1, null)]
    [InlineData("fd00::/64", 1, null)]
    [InlineData("nonsense", 1, null)]
    [InlineData(null, 1, null)]
    public void Entry_TheNetworkOfAnAppComesFromTheRangeWhenOneIsSet(string? range, long id, string? subnet)
    {
        Assert.Equal(subnet, BuiltEntry.SubnetFor(range, id));
    }

    [Fact]
    public void Entry_WithASubnetTheDefaultNetworkHasIt()
    {
        var compose = BuiltEntry.Render(Input(BuilderSwitches.None) with { Subnet = "10.253.240.0/24" });

        Assert.Contains("networks:\n  default:\n    ipam:\n      config:\n        - subnet: 10.253.240.0/24", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("networks:", BuiltEntry.Render(Input(BuilderSwitches.None)), StringComparison.Ordinal);
    }

    [Fact]
    public void Entry_TakesTheFrameAncestorsItself()
    {
        var app = CatalogParser.Parse(BuiltEntry.Render(Input(BuilderSwitches.None)), "test");

        Assert.True(MatOS.Core.Integrations.FrameHeaders.TakesOrigins(app));
        Assert.True(MatOS.Core.Integrations.BindingBroker.NamesPublicUrl(app));
    }

    [Fact]
    public void Catalog_ReadsTheBuiltAppsFromTheBuilderFolderOnly()
    {
        var data = Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"));
        var paths = new AppPaths(data);
        Directory.CreateDirectory(paths.BuilderCatalogPath);
        Directory.CreateDirectory(paths.CatalogPath);
        var entry = BuiltEntry.Render(Input(BuilderSwitches.None));
        File.WriteAllText(Path.Combine(paths.BuilderCatalogPath, "made-recipes.yml"), entry);
        File.WriteAllText(Path.Combine(paths.CatalogPath, "made-other.yml"), entry.Replace("made-recipes", "made-other", StringComparison.Ordinal));
        File.WriteAllText(Path.Combine(paths.BuilderCatalogPath, "fake.yml"), entry.Replace("madeHere: true", "madeHere: false", StringComparison.Ordinal).Replace("made-recipes", "made-fake", StringComparison.Ordinal));

        try
        {
            var catalog = new CatalogService(paths, NullLogger<CatalogService>.Instance);

            Assert.True(catalog.Get("made-recipes")?.MadeHere);
            Assert.Null(catalog.Get("made-other"));
            Assert.Null(catalog.Get("made-fake"));
        }
        finally
        {
            Directory.Delete(data, recursive: true);
        }
    }

    // ------------------------------------------------------------------ the instructions

    private static InstructionInput Instructions(BuilderTask task, string stack, BuilderSwitches switches)
        => new(task, "recipes", stack, switches, "MatUi 0.2.0", ["book", "plus"]);

    [Fact]
    public void Instructions_EveryFileIsUsedAndEveryPartIsAFile()
    {
        var all = BuilderInstructions.All();
        var used = new HashSet<string>(StringComparer.Ordinal) { "matui-dotnet.md", "matui-node.md" };
        foreach (var task in Enum.GetValues<BuilderTask>())
        {
            foreach (var stack in BuilderStacks.All)
            {
                foreach (var switches in new[] { BuilderSwitches.None, new BuilderSwitches(true, true, true, true, true, true) })
                {
                    foreach (var part in BuilderInstructions.Parts(Instructions(task, stack, switches)))
                    {
                        Assert.Contains(part, all);
                        used.Add(part);
                    }
                }
            }
        }

        Assert.Equal(all.Order(StringComparer.Ordinal), used.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Instructions_HaveNoPlaceholderLeft()
    {
        foreach (var task in Enum.GetValues<BuilderTask>())
        {
            foreach (var stack in BuilderStacks.All)
            {
                foreach (var switches in new[] { BuilderSwitches.None, new BuilderSwitches(true, true, true, true, true, true) })
                {
                    var text = BuilderInstructions.Compose(Instructions(task, stack, switches));
                    Assert.DoesNotContain("{{", text, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void Instructions_FollowTheSwitches()
    {
        var plain = BuilderInstructions.Parts(Instructions(BuilderTask.New, BuilderStacks.Auto, BuilderSwitches.None));
        Assert.Contains("look-plain.md", plain);
        Assert.Contains("static.md", plain);
        Assert.DoesNotContain("matui.md", plain);
        Assert.DoesNotContain("identity.md", plain);
        Assert.Equal("task-new.md", plain[^1]);

        var family = BuilderInstructions.Parts(Instructions(BuilderTask.Change, BuilderStacks.DotNet, new BuilderSwitches(true, true, false, true, false, false)));
        Assert.Contains("matui.md", family);
        Assert.Contains("identity.md", family);
        Assert.Contains("mail.md", family);
        Assert.DoesNotContain("ai.md", family);
        Assert.DoesNotContain("node.md", family);
        Assert.DoesNotContain("static.md", family);
        Assert.Equal("task-change.md", family[^1]);

        // A server is needed for MatUi's sprite and for every capability: no static page then.
        Assert.DoesNotContain("static.md", BuilderInstructions.Parts(Instructions(BuilderTask.New, BuilderStacks.Auto, BuilderSwitches.None with { Mail = true })));
    }

    [Fact]
    public void Instructions_FillTheSlugTheIconsAndTheToolkit()
    {
        var text = BuilderInstructions.Compose(Instructions(BuilderTask.New, BuilderStacks.DotNet, new BuilderSwitches(true, false, false, false, false, true)));

        Assert.Contains("`recipes`", text, StringComparison.Ordinal);
        Assert.Contains("book, plus", text, StringComparison.Ordinal);
        Assert.Contains("MatUi 0.2.0", text, StringComparison.Ordinal);
        Assert.Contains("COPY matui/ src/App/wwwroot/matui/", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Instructions_NameTheVariablesMatOSGives()
    {
        Assert.All(new[] { ManagedVariables.IdentityAuthority, ManagedVariables.IdentityInternalUrl, ManagedVariables.IdentityClientId, ManagedVariables.IdentityClientSecret },
            v => Assert.Contains(v, BuilderInstructions.Read("identity.md"), StringComparison.Ordinal));
        Assert.All(new[] { ManagedVariables.MailHost, ManagedVariables.MailPort, ManagedVariables.MailUsername, ManagedVariables.MailPassword, ManagedVariables.MailFrom, ManagedVariables.MailTls },
            v => Assert.Contains(v, BuilderInstructions.Read("mail.md"), StringComparison.Ordinal));
        Assert.All(new[] { ManagedVariables.NotifyUrl, ManagedVariables.NotifyToken }, v => Assert.Contains(v, BuilderInstructions.Read("notify.md"), StringComparison.Ordinal));
        Assert.All(new[] { "MATAI_URL", "MATAI_KEY", "MATAI_MODEL" }, v => Assert.Contains(v, BuilderInstructions.Read("ai.md"), StringComparison.Ordinal));
        Assert.Contains(ManagedVariables.ApiKey, BuilderInstructions.Read("platform.md"), StringComparison.Ordinal);
        Assert.Contains(ManagedVariables.FrameAncestors, BuilderInstructions.Read("security.md"), StringComparison.Ordinal);

        // The paths of the sign-in the instructions give are the ones the entry registers.
        var identity = BuilderInstructions.Read("identity.md");
        var parameters = BuiltEntry.Consumes("x", BuilderSwitches.None with { Identity = true })[0].Params;
        Assert.Contains($"`{parameters["callback"]}`", identity, StringComparison.Ordinal);
        Assert.Contains($"`{parameters["signedOut"]}`", identity, StringComparison.Ordinal);
        Assert.Contains($"`GET {BuiltEntry.SignInPath}`", identity, StringComparison.Ordinal);
    }

    [Fact]
    public void Instructions_TheFormatIsTheOneTheParserReads()
    {
        var format = BuilderInstructions.Read("format.md");
        var example = Regex.Match(format, "```\n(<<<MANIFEST[\\s\\S]*?MANIFEST>>>)\n```").Groups[1].Value;

        var answer = BuilderOutput.Parse(example);

        Assert.Equal("Recipe Box", answer.Manifest?.Name);
        Assert.Contains(BuilderOutput.FileEnd, format, StringComparison.Ordinal);
        Assert.Contains("<<<DELETE ", format, StringComparison.Ordinal);
    }

    [Fact]
    public void Instructions_TheIconOfTheInstructionsPassesTheCheck()
    {
        var icon = BuilderInstructions.Read("icon.md");
        var frame = Regex.Match(icon, "`(<svg[^`]*</svg>)`").Groups[1].Value.Replace(" … ", " ", StringComparison.Ordinal);

        Assert.Null(SvgIcon.Problem(frame));
    }

    // ------------------------------------------------------------------ the prompts

    [Fact]
    public void Prompts_TheAppAsItIsCanBeReadBackAsAnAnswer()
    {
        var manifest = new BuilderManifest { Name = "Recipe Box", Stack = "node", Summary = "s" };
        var text = BuilderPrompts.Change(manifest, GoodTree(), "Add a field.", BuilderSwitches.None);

        var back = BuilderOutput.Parse(text);

        Assert.Equal("Recipe Box", back.Manifest?.Name);
        Assert.Equal(GoodTree()["server.js"], back.Files["server.js"]);
        Assert.Equal(GoodTree().Count, back.Files.Count);
        Assert.EndsWith("Add a field.\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompts_AFixGetsTheEndOfTheBuild()
    {
        var output = string.Join('\n', Enumerable.Range(1, 200).Select(i => $"line {i}"));
        var text = BuilderPrompts.Fix(null, GoodTree(), ["The Dockerfile has no FROM line."], output, "A recipe box");

        Assert.Contains("- The Dockerfile has no FROM line.", text, StringComparison.Ordinal);
        Assert.Contains("line 200", text, StringComparison.Ordinal);
        Assert.DoesNotContain("line 120\n", text, StringComparison.Ordinal);
        Assert.Contains("line 121", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Prompts_TheSwitchesAreSaid()
    {
        Assert.Contains("nothing (a plain app", BuilderPrompts.New("A recipe box", "", BuilderSwitches.None), StringComparison.Ordinal);
        Assert.Contains("Sign-in with MatIdentity", BuilderPrompts.New("A recipe box", "", BuilderSwitches.None with { Identity = true }), StringComparison.Ordinal);
    }

    // ------------------------------------------------------------------ the rules of the forms

    [Fact]
    public void Rules_ANewAppNeedsADescriptionAndAKnownStack()
    {
        Assert.Empty(BuilderRules.CheckNew(new NewAppRequest("Recipes", "A box for the family's recipes.", BuilderStacks.Auto, BuilderSwitches.None)));
        Assert.Contains("Description", BuilderRules.CheckNew(new NewAppRequest(null, "short", BuilderStacks.Auto, BuilderSwitches.None)).Keys);
        Assert.Contains("Stack", BuilderRules.CheckNew(new NewAppRequest(null, "A box for the family's recipes.", "cobol", BuilderSwitches.None)).Keys);
        Assert.Contains("Name", BuilderRules.CheckNew(new NewAppRequest("!!!", "A box for the family's recipes.", BuilderStacks.Auto, BuilderSwitches.None)).Keys);
    }

    [Fact]
    public void Rules_AStaticPageHasNoSwitches()
    {
        Assert.Empty(BuilderRules.CheckNew(new NewAppRequest(null, "A calculator for the kitchen.", BuilderStacks.Static, BuilderSwitches.None)));
        Assert.Contains("Stack", BuilderRules.CheckNew(new NewAppRequest(null, "A calculator for the kitchen.", BuilderStacks.Static, BuilderSwitches.None with { MatUi = true })).Keys);
    }

    [Theory]
    [InlineData("Recipe Box", "whatever", "recipe-box")]
    [InlineData(null, "A recipe box for the family", "a-recipe-box")]
    [InlineData("", "!!!", "app")]
    [InlineData("A very long name that goes on and on", "", "a-very-long-name-that-goes-on")]
    public void Rules_TheSlugComesFromTheNameOrTheDescription(string? name, string description, string slug)
    {
        Assert.Equal(slug, BuilderRules.SlugFrom(name, description));
    }

    [Fact]
    public void Rules_APromptSaysSomething()
    {
        Assert.NotNull(BuilderRules.CheckPrompt(" "));
        Assert.NotNull(BuilderRules.CheckPrompt(new string('x', BuilderRules.MaxPrompt + 1)));
        Assert.Null(BuilderRules.CheckPrompt("Add a field."));
    }

    [Fact]
    public void Rules_TheModelOfAnApp_EmptyIsTheBindingsAndALongOneIsRefused()
    {
        // The chip of the composer and Settings (BuilderService.SetModelAsync, SaveSettingsAsync) share the rule.
        Assert.Equal((null, null), BuilderRules.CleanModel(null));
        Assert.Equal((null, null), BuilderRules.CleanModel("   "));
        Assert.Equal(("gpt-5-mini", null), BuilderRules.CleanModel("  gpt-5-mini "));
        Assert.Equal((new string('m', BuilderRules.MaxModel), null), BuilderRules.CleanModel(new string('m', BuilderRules.MaxModel)));
        var (model, error) = BuilderRules.CleanModel(new string('m', BuilderRules.MaxModel + 1));
        Assert.Null(model);
        Assert.Equal("At most 120 characters.", error);
    }

    [Fact]
    public void Rules_TheStackOfATree()
    {
        Assert.Equal(BuilderStacks.DotNet, BuilderRules.StackOf(new Dictionary<string, string> { ["src/A/A.csproj"] = "" }));
        Assert.Equal(BuilderStacks.Node, BuilderRules.StackOf(new Dictionary<string, string> { ["package.json"] = "{}" }));
        Assert.Equal(BuilderStacks.Static, BuilderRules.StackOf(new Dictionary<string, string> { ["site/index.html"] = "" }));
    }

    [Fact]
    public void Rules_AFileOfABuildStaysInItsFolder()
    {
        var root = Path.Combine(Path.GetTempPath(), "build");

        Assert.Equal(Path.Combine(root, "src", "a.cs"), BuilderRules.PathIn(root, "src/a.cs"));
        Assert.Null(BuilderRules.PathIn(root, "../a.cs"));
        Assert.Null(BuilderRules.PathIn(root, "/etc/passwd"));
    }

    [Fact]
    public void Rules_TheSourceVolumeIsNamedAfterTheProject()
    {
        Assert.Equal("matos-recipes-source", BuilderRules.VolumeName("matos-recipes"));
    }

    // ------------------------------------------------------------------ the AI through MatAi

    [Fact]
    public void Ai_TheLinesOfTheStreamAreRead()
    {
        Assert.Equal("Hel", AiStream.Read("data: {\"choices\":[{\"delta\":{\"content\":\"Hel\"}}]}").Delta);
        Assert.Equal("stop", AiStream.Read("data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"stop\"}]}").FinishReason);
        Assert.Equal(1234, AiStream.Read("data: {\"choices\":[],\"usage\":{\"total_tokens\":1234}}").Tokens);
        Assert.True(AiStream.Read("data: [DONE]").Done);
        Assert.Equal("upstream", AiStream.Read("data: {\"error\":{\"message\":\"upstream\"}}").Error);
        Assert.Equal(string.Empty, AiStream.Read(": keep-alive").Delta);
        Assert.Equal(string.Empty, AiStream.Read("data: not json").Delta);
        Assert.False(AiStream.Read("").Done);
    }

    [Fact]
    public void Ai_TheRequestIsStreamedWithALongAnswerAllowed()
    {
        var body = JsonNode.Parse(BuilderAi.RequestBody("smart", [new ChatMessage("system", "s"), new ChatMessage("user", "u")]))!;

        Assert.Equal("smart", body["model"]!.GetValue<string>());
        Assert.True(body["stream"]!.GetValue<bool>());
        Assert.True(body["stream_options"]!["include_usage"]!.GetValue<bool>());
        Assert.Equal(BuilderAi.MaxTokens, body["max_tokens"]!.GetValue<int>());
        Assert.Equal("user", body["messages"]![1]!["role"]!.GetValue<string>());
    }

    [Fact]
    public void Ai_AnErrorOfMatAiIsSaidInWords()
    {
        var text = BuilderAi.ErrorText(503, "{\"error\":{\"message\":\"No route.\",\"code\":\"model_not_configured\"}}");

        Assert.Contains("503", text, StringComparison.Ordinal);
        Assert.Contains("No route.", text, StringComparison.Ordinal);
        Assert.Contains("Models", text, StringComparison.Ordinal);
        Assert.Contains("500", BuilderAi.ErrorText(500, "<html>"), StringComparison.Ordinal);
    }

    [Fact]
    public void Ai_TheValuesOfTheBinding()
    {
        Assert.Null(AiSettings.Of(new Dictionary<string, string> { ["MATAI_URL"] = "http://m/v1" }));
        var settings = AiSettings.Of(new Dictionary<string, string> { ["MATAI_URL"] = "http://m/v1", ["MATAI_KEY"] = "k" });
        Assert.Equal("default", settings?.Model);
    }

    // ------------------------------------------------------------------ the toolkit

    [Fact]
    public void Toolkit_TheVersionAndTheIcons()
    {
        Assert.Equal("MatUi 0.2.0", BuilderToolkit.VersionOf("/* MatUi 0.2.0 (460d) - build local */"));
        Assert.Equal("MatUi", BuilderToolkit.VersionOf("/* something */"));
        Assert.Equal(["book", "plus"], BuilderToolkit.IconsOf("<symbol id=\"mat-i-plus\" viewBox=\"0 0 24 24\"/><symbol id=\"mat-i-book\"/><symbol id=\"other\"/>"));
    }

    [Fact]
    public void Toolkit_MatOSHasItsFiles()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "MatOS.Web", "wwwroot", "matui");
        var toolkit = new BuilderToolkit(folder);

        Assert.True(toolkit.Available);
        Assert.StartsWith("MatUi ", toolkit.Version, StringComparison.Ordinal);
        Assert.Contains("plus", toolkit.Icons);
        Assert.Contains("sparkles", toolkit.Icons);
    }
}
