using System.Text;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>
/// The state of an app (<see cref="AppStates"/>): every built-in entry names it, a catalog copy without it is a beta, and the table in the README is the catalog's.
/// After a change of a state: run the tests with <c>MATOS_WRITE_README=1</c> and the README gets the new table.
/// </summary>
public class AppStateTests
{
    private const string Begin = "<!-- app-states:begin (generated from the catalog by AppStateTests; run the tests with MATOS_WRITE_README=1 to write it) -->";
    private const string End = "<!-- app-states:end -->";

    private static IReadOnlyList<CatalogApp> BuiltIn()
        => new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), NullLogger<CatalogService>.Instance)
            .GetAll();

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatOS.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatOS.slnx was not found above " + AppContext.BaseDirectory);
    }

    private const string Compose = "\nservices:\n  web:\n    image: nginx\n";

    [Fact]
    public void BuiltInCatalog_EveryEntryNamesItsState()
    {
        foreach (var app in BuiltIn())
        {
            Assert.False(app.StateDefaulted, $"{app.Id}: the built-in catalog names the state of every app (state: {string.Join(" | ", AppStates.All)}).");
            Assert.True(AppStates.IsKnown(app.State), $"{app.Id}: state '{app.State}'");
            Assert.True(app.StateNote is null || !app.StateNote.Contains('|'), $"{app.Id}: the note goes into a table of the README, no '|'.");
        }
    }

    /// <summary>The table the owner approved on 2026-11-26, with the Mat apps added to the store on 2026-11-27 (beta with the one sign-in, alpha without it), and MatCMS with MatCMS Cloud raised to beta on 2026-11-28 with MatCMS's release (MatCMS signs its admins in through MatIdentity since 2026-11-28, still beta until it is tested through MatOS), and MatAi raised to beta on 2026-11-29 after its end-to-end test through MatOS (the owner's go), and MatGit added to the store on 2026-11-30 as a beta (the one sign-in, not yet tested through MatOS), and MatVote added to the store on 2026-12-01 as a beta (the same), and Matgate added on 2026-12-03 as a beta with its views Terminal, Remote Desktop and VNC (tested end to end through MatOS that day), and MatRoom added on 2026-12-06 as a beta (the one sign-in, not yet tested through MatOS), and MatFig added on 2026-12-14 as a beta (the same), and MatBi added on 2026-12-25 as a beta (the same), and InvoiceMesh added on 2026-12-26 as a beta (tested end to end through MatOS that day).</summary>
    [Theory]
    [InlineData(AppStates.Integrated, "matcad matdock matidentity matsmtp")]
    [InlineData(AppStates.Beta, "invoicemesh matai matbi matboard matbu matcloud matcms matcmscloud matcontacthub matddns matdesk matdo matdown matdrive matfig matfile matgame matgate matgit matmail matoffice matpaper matphoto matplay matregistry matroom matshape matsplit mattrakr matvote")]
    [InlineData(AppStates.Alpha, "matbill matcan matdesign matmon matnote matphone matticket")]
    [InlineData(AppStates.Preview, "matbiz")]
    [InlineData(AppStates.ThirdParty, "home-assistant immich jellyfin nextcloud nginx-proxy-manager paperless-ngx portainer uptime-kuma vaultwarden")]
    public void BuiltInCatalog_HasTheApprovedStates(string state, string ids)
    {
        var expected = ids.Split(' ').Order().ToList();
        Assert.Equal(expected, BuiltIn().Where(a => a.State == state).Select(a => a.Id).Order().ToList());
    }

    [Fact]
    public void CatalogCopy_WithoutState_IsBeta()
    {
        var app = CatalogParser.Parse("x-matos:\n  id: mine\n  name: Mine" + Compose, "mine.yml");

        Assert.Equal(AppStates.Beta, app.State);
        Assert.True(app.StateDefaulted);
        Assert.Null(app.StateNote);
    }

    [Fact]
    public void State_IsReadCaseInsensitive_WithItsNote()
    {
        var app = CatalogParser.Parse("x-matos:\n  id: mine\n  name: Mine\n  state: Third-Party\n  stateNote: \" Runs as it is. \"" + Compose, "mine.yml");

        Assert.Equal(AppStates.ThirdParty, app.State);
        Assert.False(app.StateDefaulted);
        Assert.Equal("Runs as it is.", app.StateNote);
    }

    [Fact]
    public void State_Unknown_IsRejected()
    {
        var ex = Assert.Throws<FormatException>(() => CatalogParser.Parse("x-matos:\n  id: mine\n  name: Mine\n  state: stable" + Compose, "mine.yml"));
        Assert.Contains("'state' must be one of", ex.Message);
    }

    [Fact]
    public void OnlyAPreview_CannotBeInstalled()
    {
        Assert.False(AppStates.CanInstall(AppStates.Preview));
        Assert.All(AppStates.All.Where(s => s != AppStates.Preview), s => Assert.True(AppStates.CanInstall(s)));
        Assert.All(AppStates.All, s => Assert.False(string.IsNullOrEmpty(AppStates.Meaning(s))));
    }

    [Fact]
    public void Readme_ListsTheStatesOfTheCatalog()
    {
        var path = Path.Combine(Root(), "README.md");
        var readme = File.ReadAllText(path).ReplaceLineEndings("\n");
        var start = readme.IndexOf(Begin, StringComparison.Ordinal);
        var end = readme.IndexOf(End, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"README.md has no section between '{Begin}' and '{End}'.");

        var expected = Table(BuiltIn());
        var actual = readme[(start + Begin.Length)..end];
        if (actual != expected && Environment.GetEnvironmentVariable("MATOS_WRITE_README") == "1")
        {
            File.WriteAllText(path, readme[..(start + Begin.Length)] + expected + readme[end..]);
            return;
        }

        Assert.True(actual == expected, "The table of app states in README.md differs from the catalog. Run the tests with MATOS_WRITE_README=1, or put this between the markers:\n" + expected);
    }

    /// <summary>The generated part of the README: what each state means, then every app of the catalog by state and name.</summary>
    private static string Table(IEnumerable<CatalogApp> apps)
    {
        var text = new StringBuilder("\n");
        text.Append("| State | Meaning |\n|---|---|\n");
        foreach (var state in AppStates.All)
        {
            text.Append($"| **{AppStates.Label(state)}** | {AppStates.Meaning(state)} |\n");
        }

        text.Append("\n| App | State | Note |\n|---|---|---|\n");
        foreach (var app in apps.OrderBy(a => AppStates.Rank(a.State)).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase))
        {
            var name = string.IsNullOrEmpty(app.Homepage) ? app.Name : $"[{app.Name}]({app.Homepage})";
            text.Append($"| {name} | {AppStates.Label(app.State)} | {app.StateNote ?? string.Empty} |\n");
        }

        return text.ToString();
    }

    /// <summary>
    /// The apps bound to MatIdentity that a person can also get into with a form of their own open at any name of this machine
    /// (<see cref="MatOS.Core.Integrations.BindingBroker.LivesOnSignIn"/>); every other one opens at the name of the sign-in.
    /// </summary>
    [Fact]
    public void Only_apps_with_a_form_of_their_own_open_away_from_the_sign_in()
        => Assert.Equal(["paperless-ngx", "vaultwarden"], BuiltIn()
            .Where(a => a.Consumes.Any(c => c.Capability == Capabilities.IdentityOidc) && !MatOS.Core.Integrations.BindingBroker.LivesOnSignIn(a))
            .Select(a => a.Id).Order());

}
