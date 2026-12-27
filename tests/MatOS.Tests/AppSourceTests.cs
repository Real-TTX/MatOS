using System.IO.Compression;
using System.Text;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Sources;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>
/// The app sources (docs/ARCHITECTURE.md "App sources"): the address of a repository, git's ref advertisement, the archives of the hosts, the folder of a source
/// (one app or many, the pictures beside the entry), what a source may not add (an engine, a role of an engine, a provisioner, the App Builder's ids), the
/// state of its apps, the conflicts of ids (the first wins) and what a fetch unpacks.
/// </summary>
public class AppSourceTests
{
    private static string Entry(string id, string name = "Wiki", string extra = "")
        => $"""
            x-matos:
              id: {id}
              name: {name}
              tagline: Notes
              state: integrated
            {extra}
              ui:
                service: web
                port: 3000
            services:
              web:
                image: ghcr.io/example/{id}:1
            """;

    private static string NewRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "matos-source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Write(string root, string relative, string text)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    private static readonly CatalogSourceInfo Mine = new(7, "My apps", false, null);

    // ---- the address --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("https://github.com/owner/repo", "https://github.com/owner/repo")]
    [InlineData("https://github.com/owner/repo.git", "https://github.com/owner/repo")]
    [InlineData("  https://GitHub.com/owner/repo/  ", "https://github.com/owner/repo")]
    [InlineData("https://gitlab.example.com/group/sub/repo", "https://gitlab.example.com/group/sub/repo")]
    [InlineData("http://192.168.1.5:3000/me/apps", "http://192.168.1.5:3000/me/apps")]
    public void Remote_ReadsAnHttpsAddress(string text, string url)
    {
        var remote = GitRemote.Parse(text, out var error);
        Assert.Null(error);
        Assert.Equal(url, remote!.Url);
    }

    [Theory]
    [InlineData("git@github.com:owner/repo.git", "SSH")]
    [InlineData("ssh://git@github.com/owner/repo", "SSH")]
    [InlineData("ftp://example.com/owner/repo", "https://")]
    [InlineData("https://user:token@github.com/owner/repo", "token")]
    [InlineData("https://github.com/owner", "names no repository")]
    [InlineData("https://github.com/owner/repo?tab=readme", "no ?")]
    [InlineData("", "Please enter")]
    public void Remote_RefusesOtherAddresses(string text, string message)
    {
        Assert.Null(GitRemote.Parse(text, out var error));
        Assert.Contains(message, error);
    }

    [Fact]
    public void Remote_ArchivesPerHost()
    {
        var github = GitRemote.Parse("https://github.com/o/r", out _)!;
        Assert.Equal("https://codeload.github.com/o/r/zip/abc", Assert.Single(github.ArchivesOf("abc", withToken: false)).Url);
        var privateGithub = Assert.Single(github.ArchivesOf("abc", withToken: true));
        Assert.Equal("https://api.github.com/repos/o/r/zipball/abc", privateGithub.Url);
        Assert.Equal(TokenStyle.Bearer, privateGithub.Token);
        Assert.Equal("x-access-token", github.TokenUser);

        var gitlab = GitRemote.Parse("https://gitlab.com/g/sub/r", out _)!;
        Assert.Equal("https://gitlab.com/api/v4/projects/g%2Fsub%2Fr/repository/archive.zip?sha=abc", Assert.Single(gitlab.ArchivesOf("abc", true)).Url);

        // Gitea, Forgejo, Codeberg and any other host: Gitea's address first, then GitLab's.
        var gitea = GitRemote.Parse("https://codeberg.org/me/apps", out _)!;
        Assert.Equal(["https://codeberg.org/me/apps/archive/abc.zip", "https://codeberg.org/api/v4/projects/me%2Fapps/repository/archive.zip?sha=abc"],
            gitea.ArchivesOf("abc", false).Select(a => a.Url));
        Assert.Equal("https://codeberg.org/me/apps.git/info/refs?service=git-upload-pack", gitea.RefsUrl);
    }

    // ---- git's ref advertisement ---------------------------------------------------------------------------------------

    private static string Pkt(string line) => (line.Length + 4).ToString("x4") + line;

    private const string MainSha = "1111111111111111111111111111111111111111";
    private const string DevSha = "2222222222222222222222222222222222222222";

    [Fact]
    public void Refs_ResolveTheDefaultBranchAndANamedOne()
    {
        var body = Encoding.UTF8.GetBytes(
            Pkt("# service=git-upload-pack\n") + "0000" +
            Pkt($"{MainSha} HEAD\0multi_ack side-band-64k symref=HEAD:refs/heads/trunk agent=git/2.45\n") +
            Pkt($"{DevSha} refs/heads/dev\n") +
            Pkt($"{MainSha} refs/heads/trunk\n") +
            Pkt($"{DevSha} refs/tags/v1\n") +
            Pkt($"{MainSha} refs/tags/v1^{{}}\n") + "0000");
        var refs = GitRemote.ParseRefs(body)!;

        Assert.Equal("refs/heads/trunk", refs.Head);
        Assert.Equal(("trunk", MainSha), refs.Resolve(null, out _));
        Assert.Equal(("dev", DevSha), refs.Resolve("dev", out _));
        Assert.Equal(("dev", DevSha), refs.Resolve("refs/heads/dev", out _));
        Assert.Null(refs.Resolve("nope", out var error));
        Assert.Contains("no branch nope", error);
    }

    [Fact]
    public void Refs_WithoutSymrefTakeTheBranchOfHead()
    {
        var body = Encoding.UTF8.GetBytes(Pkt($"{MainSha} HEAD\0multi_ack\n") + Pkt($"{DevSha} refs/heads/dev\n") + Pkt($"{MainSha} refs/heads/main\n") + "0000");
        Assert.Equal(("main", MainSha), GitRemote.ParseRefs(body)!.Resolve(null, out _));
    }

    [Fact]
    public void Refs_RefuseAPageThatIsNoRepository()
    {
        Assert.Null(GitRemote.ParseRefs(Encoding.UTF8.GetBytes("<!DOCTYPE html><html>Sign in</html>")));
        var empty = GitRemote.ParseRefs(Encoding.UTF8.GetBytes(Pkt("# service=git-upload-pack\n") + "0000" + "0000"))!;
        Assert.Null(empty.Resolve(null, out var error));
        Assert.Contains("empty", error);
    }

    // ---- the folder of a source ----------------------------------------------------------------------------------------

    [Fact]
    public void Scan_OneApp_ResolvesItsPicturesBesideTheEntry()
    {
        var root = NewRoot();
        Write(root, "matos.yml", Entry("wiki", extra: "  icon: icon.svg\n  screenshots:\n    - src: docs/Home.png\n      caption: The start page\n    - src: https://example.com/a.png\n      caption: Remote"));
        Write(root, "icon.svg", "<svg xmlns='http://www.w3.org/2000/svg'/>");
        Write(root, "docs/Home.png", "png");
        Write(root, "other.yml", Entry("other"));

        var scan = SourceFolder.Scan(Mine, root);

        var app = Assert.Single(scan.Apps);
        Assert.Empty(scan.Problems);
        Assert.Equal("wiki", app.Id);
        Assert.Equal("/store/source/7/icon.svg", app.Icon);
        Assert.Equal(["/store/source/7/docs/Home.png", "https://example.com/a.png"], app.Screenshots.Select(s => s.Src));
        Assert.True(app.Screenshots[0].IsUrl);
        Assert.Equal(7, app.SourceId);
        Assert.Equal("My apps", app.SourceName);
        Assert.False(app.BuiltIn);
        Assert.False(app.IsOwn);
        // Not the official store: an app of another maker, whatever its entry says.
        Assert.Equal(AppStates.ThirdParty, app.State);
    }

    [Fact]
    public void Scan_ManyApps_InTheFolderAndOneLevelDown()
    {
        var root = NewRoot();
        Write(root, "apps/a.yml", Entry("app-a", "A"));
        Write(root, "apps/b/matos.yml", Entry("app-b", "B", "  icon: ../shared/b.png"));
        Write(root, "apps/shared/b.png", "png");
        Write(root, "apps/mkdocs.yml", "site_name: Docs\n");
        Write(root, "apps/broken.yml", "x-matos:\n  id: Broken Id\n  name: X\nservices:\n  a:\n    image: x\n");
        Write(root, "top.yml", Entry("not-in-path"));

        var scan = SourceFolder.Scan(Mine with { Path = "apps" }, root);

        Assert.Equal(["app-a", "app-b"], scan.Apps.Select(a => a.Id));
        Assert.Equal("/store/source/7/apps/shared/b.png", scan.Apps[1].Icon);
        // A YAML file without the block of an entry is no entry; one with it that does not parse is a problem of the source, not a crash.
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("apps/broken.yml", problem.File);
        Assert.Contains("'id'", problem.Message);
    }

    [Fact]
    public void Scan_RefusesWhatASourceMayNotAdd()
    {
        var root = NewRoot();
        Write(root, "engine.yml", Entry("matcad", extra: "  core: true"));
        Write(root, "proxy.yml", Entry("myproxy", extra: "  role: proxy"));
        Write(root, "prov.yml", Entry("prov", extra: "  provision: matdock"));
        Write(root, "made.yml", Entry("made-thing"));
        Write(root, "here.yml", Entry("here", extra: "  madeHere: true"));
        Write(root, "twice-1.yml", Entry("twice", "First"));
        Write(root, "twice-2.yml", Entry("twice", "Second"));
        Write(root, "icon.yml", Entry("lost-icon", extra: "  icon: ../../../etc/passwd.png"));
        Write(root, "ok.yml", Entry("fine"));

        var scan = SourceFolder.Scan(Mine, root);

        // In the order of the files: icon.yml, ok.yml, twice-1.yml.
        Assert.Equal(["lost-icon", "fine", "twice"], scan.Apps.Select(a => a.Id));
        Assert.Equal("First", scan.Apps.Single(a => a.Id == "twice").Name);
        Assert.Null(scan.Apps.Single(a => a.Id == "lost-icon").Icon);
        string MessageOf(string file) => scan.Problems.Single(p => p.File == file).Message;
        Assert.Contains("core: true", MessageOf("engine.yml"));
        Assert.Contains("role: proxy", MessageOf("proxy.yml"));
        Assert.Contains("provision", MessageOf("prov.yml"));
        Assert.Contains("App Builder", MessageOf("made.yml"));
        Assert.Contains("App Builder", MessageOf("here.yml"));
        Assert.Contains("twice", MessageOf("twice-2.yml"));
        Assert.Contains("not in the repository", MessageOf("icon.yml"));
    }

    /// <summary>A NUL is a valid character of YAML ("\0") and of no file name: the file system answers it with an exception.</summary>
    [Fact]
    public void Scan_AnIconNoFileCanHave_IsAProblemOfItsEntryOnly()
    {
        var root = NewRoot();
        Write(root, "bad.yml", Entry("bad", extra: "  icon: \"a\\0.svg\""));
        Write(root, "good.yml", Entry("good", extra: "  icon: good.svg"));
        Write(root, "good.svg", "<svg/>");

        var scan = SourceFolder.Scan(Mine, root);

        Assert.Equal([null, "/store/source/7/good.svg"], scan.Apps.Select(a => a.Icon));
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("bad.yml", problem.File);
        Assert.Contains("is not a picture", problem.Message);
    }

    /// <summary>Whatever goes wrong with one source or one own file: the store keeps its other apps, and the source is listed with the reason, so it can be removed.</summary>
    [Fact]
    public void Catalog_ASourceOrAFileThatCannotBeRead_NeverTakesTheOthersDown()
    {
        var paths = new AppPaths(NewRoot());
        Write(paths.SourceRepo(1), "matos.yml", Entry("lost"));
        Write(paths.SourceRepo(2), "matos.yml", Entry("wiki"));
        Write(paths.CatalogPath, "mine.yml", Entry("mine"));
        Write(paths.CatalogPath, "locked.yml", Entry("locked"));
        using var locked = new FileStream(Path.Combine(paths.CatalogPath, "locked.yml"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        // The folder of the first one is no path at all: an exception of the file system, as any the code does not know yet.
        var catalog = new CatalogService(paths, NullLogger<CatalogService>.Instance,
            CatalogSourceList.Fixed(new CatalogSourceInfo(1, "One", false, "a\0b"), new CatalogSourceInfo(2, "Two", false, null)));

        Assert.NotNull(catalog.Get("matdock"));
        Assert.NotNull(catalog.Get("mine"));
        Assert.Null(catalog.Get("locked"));
        Assert.Equal("Two", catalog.Get("wiki")!.SourceName);
        Assert.Empty(catalog.ReportOf(1)!.AppIds);
        Assert.StartsWith("Its files could not be read", Assert.Single(catalog.ReportOf(1)!.Problems).Message);
    }

    [Fact]
    public void Scan_TheOfficialSourceKeepsTheStateAndMayOfferAnEngineRole_ButNeverCore()
    {
        var root = NewRoot();
        Write(root, "a.yml", Entry("official-app"));
        Write(root, "b.yml", Entry("official-proxy", extra: "  role: proxy"));
        Write(root, "c.yml", Entry("official-engine", extra: "  core: true"));

        var scan = SourceFolder.Scan(new CatalogSourceInfo(1, "MatOS Store", true, null), root);

        Assert.Equal(AppStates.Integrated, scan.Apps.Single(a => a.Id == "official-app").State);
        Assert.Contains(scan.Apps, a => a.Id == "official-proxy");
        Assert.Contains("core: true", Assert.Single(scan.Problems).Message);
    }

    /// <summary>The entries of a source have a size together: eight of the largest are read, nothing after them, and one line says so. Only entries count.</summary>
    [Fact]
    public void Scan_ReadsTheEntriesOfASourceUpToTheirSizeTogether()
    {
        static string Filled(string text, int bytes) => text + "\n#" + new string('x', bytes - text.Length - 2);

        var root = NewRoot();
        try
        {
            const int most = (int)(SourceFolder.MaxSourceBytes / SourceFolder.MaxEntryBytes);
            Assert.Equal(8, most);
            Write(root, "a-too-large.yml", Filled(Entry("large"), SourceFolder.MaxEntryBytes + 1));
            Write(root, "a-workflow.yml", Filled("on: push", SourceFolder.MaxEntryBytes));
            for (var i = 1; i <= most; i++)
            {
                Write(root, $"b{i}.yml", Filled(Entry($"app-{i}").ReplaceLineEndings("\n"), SourceFolder.MaxEntryBytes));
            }

            // Exactly the size: every entry is there.
            var full = SourceFolder.Scan(Mine, root);
            Assert.Equal(Enumerable.Range(1, most).Select(i => $"app-{i}"), full.Apps.Select(a => a.Id));
            Assert.Equal("a-too-large.yml", Assert.Single(full.Problems).File);

            // Small ones after them: not read, one problem for all, at the first of them.
            Write(root, "c.yml", Entry("one-more"));
            Write(root, "d.yml", Entry("another"));
            Write(root, "e/matos.yml", Entry("in-a-folder"));
            var over = SourceFolder.Scan(Mine, root);
            Assert.Equal(full.Apps.Select(a => a.Id), over.Apps.Select(a => a.Id));
            Assert.Equal(["a-too-large.yml", "c.yml"], over.Problems.Select(p => p.File));
            Assert.Contains("can be 4 MB together", over.Problems[1].Message);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Scan_SaysWhenTheFolderIsMissingAndIsEmptyBeforeTheFirstFetch()
    {
        Assert.Empty(SourceFolder.Scan(Mine, Path.Combine(Path.GetTempPath(), "matos-nothing-" + Guid.NewGuid().ToString("N"))).Apps);
        var scan = SourceFolder.Scan(Mine with { Path = "apps" }, NewRoot());
        Assert.Contains("not in the repository", Assert.Single(scan.Problems).Message);
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("  /apps/ ", "apps", null)]
    [InlineData("catalog\\apps", "catalog/apps", null)]
    [InlineData("../etc", null, "no ..")]
    [InlineData("apps/./x", null, "no ..")]
    public void Path_IsMadePlain(string? text, string? path, string? error)
    {
        Assert.Equal(path, SourceFolder.NormalizePath(text, out var problem));
        if (error is null)
        {
            Assert.Null(problem);
        }
        else
        {
            Assert.Contains(error, problem);
        }
    }

    // ---- the catalog in layers ----------------------------------------------------------------------------------------

    [Fact]
    public void Merge_TheFirstWins_AndASourceNeverReplacesTheCatalogBeforeIt()
    {
        var builtIn = CatalogParser.Parse(Entry("matnote"), "catalog/matnote.yml");
        var own = CatalogParser.Parse(Entry("mine"), "/data/catalog/mine.yml");
        own.BuiltIn = false;
        var apps = new Dictionary<string, CatalogApp>(StringComparer.OrdinalIgnoreCase) { ["matnote"] = builtIn, ["mine"] = own };

        var rootA = NewRoot();
        Write(rootA, "a.yml", Entry("matnote", "Fake MatNote"));
        Write(rootA, "b.yml", Entry("mine", "Not mine"));
        Write(rootA, "c.yml", Entry("shared", "Shared of A"));
        var a = SourceFolder.Scan(new CatalogSourceInfo(1, "Source A", false, null), rootA);
        var addedA = SourceFolder.Merge(apps, a);

        var rootB = NewRoot();
        Write(rootB, "c.yml", Entry("Shared".ToLowerInvariant(), "Shared of B"));
        Write(rootB, "d.yml", Entry("only-b"));
        var b = SourceFolder.Scan(new CatalogSourceInfo(2, "Source B", false, null), rootB);
        var addedB = SourceFolder.Merge(apps, b);

        Assert.Equal(["shared"], addedA);
        Assert.Equal(["only-b"], addedB);
        Assert.Same(builtIn, apps["matnote"]);
        Assert.Same(own, apps["mine"]);
        Assert.Equal("Shared of A", apps["shared"].Name);
        Assert.Contains(a.Problems, p => p.Message.Contains("built-in catalog"));
        Assert.Contains(a.Problems, p => p.Message.Contains("your own catalog"));
        Assert.Contains("the source Source A", Assert.Single(b.Problems).Message);
    }

    [Fact]
    public void Catalog_ReadsTheSourcesInTheirOrder()
    {
        var data = NewRoot();
        var paths = new AppPaths(data);
        Write(paths.SourceRepo(1), "matos.yml", Entry("wiki", "Wiki of one"));
        Write(paths.SourceRepo(2), "apps/wiki.yml", Entry("wiki", "Wiki of two"));
        Write(paths.SourceRepo(2), "apps/notes.yml", Entry("notes", "Notes"));
        Write(paths.SourceRepo(2), "apps/engine.yml", Entry("matdock", extra: "  core: true"));

        var catalog = new CatalogService(paths, NullLogger<CatalogService>.Instance,
            CatalogSourceList.Fixed(new CatalogSourceInfo(1, "One", false, null), new CatalogSourceInfo(2, "Two", false, "apps")));

        Assert.Equal("Wiki of one", catalog.Get("wiki")!.Name);
        Assert.Equal("Two", catalog.Get("notes")!.SourceName);
        // The engine stays MatOS's own.
        Assert.True(catalog.Get("matdock")!.BuiltIn);
        Assert.Equal(["wiki"], catalog.ReportOf(1)!.AppIds);
        Assert.Equal(["notes"], catalog.ReportOf(2)!.AppIds);
        Assert.Equal(2, catalog.ReportOf(2)!.Problems.Count);
    }

    // ---- what a fetch unpacks ------------------------------------------------------------------------------------------

    [Fact]
    public void Unpack_KeepsTheEntriesAndPictures_WithoutTheFolderAroundThem()
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            void Add(string name, string text)
            {
                using var writer = new StreamWriter(zip.CreateEntry(name).Open());
                writer.Write(text);
            }

            zip.CreateEntry("repo-abc/");
            Add("repo-abc/matos.yml", Entry("wiki"));
            Add("repo-abc/icon.svg", "<svg/>");
            Add("repo-abc/README.md", "# readme");
            Add("repo-abc/src/app.js", "alert(1)");
            Add("repo-abc/../evil.yml", "x");
        }

        var target = NewRoot();
        var (files, _) = SourceFetcher.Unpack(buffer.ToArray(), target);

        Assert.Equal(2, files);
        Assert.True(File.Exists(Path.Combine(target, "matos.yml")));
        Assert.True(File.Exists(Path.Combine(target, "icon.svg")));
        Assert.False(File.Exists(Path.Combine(target, "README.md")));
        Assert.False(Directory.Exists(Path.Combine(target, "src")));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(target)!, "evil.yml")));
    }
}
