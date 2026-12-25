using System.Text.RegularExpressions;
using MatOS.Core.Auth;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using MatOS.Web.Support;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Tests;

/// <summary>The looks of MatOS (<see cref="Looks"/>): what the account keeps, the wallpaper of each look, and the stylesheets of Retro and Modern.</summary>
public class LookTests
{
    private static readonly string Web = Path.Combine(Root(), "src", "MatOS.Web");

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatOS.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatOS.slnx was not found above " + AppContext.BaseDirectory);
    }

    private static string Css(string name)
        => Regex.Replace(File.ReadAllText(Path.Combine(Web, "wwwroot", "css", name)), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);

    [Fact]
    public void The_default_is_the_look_of_MatOS_and_unknown_values_fall_back_to_it()
    {
        Assert.Equal(Looks.Default, Looks.All[0].Id);
        Assert.Equal(Looks.Default, new User().Look);
        Assert.Equal(Looks.Default, Looks.Normalize(null));
        Assert.Equal(Looks.Default, Looks.Normalize("Retro"));
        Assert.Equal(Looks.Retro, Looks.Normalize("retro"));
        Assert.Equal(Looks.All.Count, Looks.All.Select(l => l.Id).Distinct().Count());
        // The column is 16 characters; the id goes into data-os-look and into a file name.
        Assert.All(Looks.All, l => Assert.Matches("^[a-z]{1,16}$", l.Id));
        Assert.All(Looks.All, l => Assert.True(Wallpapers.IsKnown(l.Wallpaper), l.Wallpaper));
        Assert.All(Looks.All, l => Assert.True(File.Exists(Path.Combine(Web, "wwwroot", "img", "looks", l.Id + ".jpg")), $"looks/{l.Id}.jpg is missing"));
    }

    [Fact]
    public async Task Each_look_keeps_its_own_wallpaper()
    {
        var file = Path.Combine(Path.GetTempPath(), "matos-look-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            await using var db = new MatOSDbContext(new DbContextOptionsBuilder<MatOSDbContext>().UseSqlite("Data Source=" + file).Options, new SystemCurrentUserAccessor());
            await db.Database.MigrateAsync();
            db.Users.Add(new User { Username = "anna" });
            await db.SaveChangesAsync();
            var id = await db.Users.Where(u => u.Username == "anna").Select(u => u.Id).SingleAsync();
            var users = new UserService(db, null!);

            var anna = await users.SetWallpaperAsync(id, "lagoon");
            Assert.Equal("lagoon", Looks.WallpaperOf(anna!));

            anna = await users.SetLookAsync(id, Looks.Retro);
            Assert.Equal(Wallpapers.Teal, Looks.WallpaperOf(anna!));
            Assert.Equal("lagoon", anna!.Wallpaper);

            anna = await users.SetWallpaperAsync(id, "city");
            Assert.Equal("city", Looks.WallpaperOf(anna!));

            anna = await users.SetLookAsync(id, Looks.Default);
            Assert.Equal("lagoon", Looks.WallpaperOf(anna!));

            anna = await users.SetLookAsync(id, Looks.Retro);
            Assert.Equal("city", Looks.WallpaperOf(anna!));

            await Assert.ThrowsAsync<ArgumentException>(() => users.SetLookAsync(id, "../retro"));
            Assert.Null(await users.SetLookAsync(id + 1000, Looks.Retro));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            File.Delete(file);
        }
    }

    [Fact]
    public void The_cookie_carries_the_look_and_only_another_look_than_the_default_is_written_on_the_page()
    {
        var retro = PrincipalFactory.Build(new User { Username = "anna", Look = Looks.Retro, Wallpaper = "lagoon" }, "token");
        Assert.Equal(Looks.Retro, retro.GetLook());
        Assert.Equal(Wallpapers.Teal, retro.GetWallpaper());
        Assert.Equal("data-os-look=\"retro\"", Ui.LookAttribute(retro)?.ToString());

        var plain = PrincipalFactory.Build(new User { Username = "ben", Wallpaper = "lagoon" }, "token");
        Assert.Equal(Looks.Default, plain.GetLook());
        Assert.Equal("lagoon", plain.GetWallpaper());
        Assert.Null(Ui.LookAttribute(plain));
        Assert.Null(Ui.LookAttribute(new System.Security.Claims.ClaimsPrincipal()));
    }

    /// <summary>
    /// The colours of a look are written once (its palette, --retro-* in css/retro.css and --modern-* in css/modern.css, with the same names in light and dark); the home
    /// screen's file names them only. Everything of both files applies under the attribute of the look, and every property and picture they name exists.
    /// </summary>
    [Theory]
    [InlineData(Looks.Retro, "face")]
    [InlineData(Looks.Modern, "bg")]
    public void The_stylesheets_of_a_look_apply_under_their_attribute_and_name_one_palette(string look, string first)
    {
        var pages = Css(look + ".css");
        var shell = Css($"os-{look}.css");
        const string colour = @"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(|:\s*(white|black|red|green|blue|gray|grey)\b";
        Assert.DoesNotMatch(colour, shell);
        Assert.DoesNotMatch(colour, Regex.Replace(pages, $@"--{look}-[\w-]+:\s*[^;]+;", string.Empty));

        // Outside the attribute: only the colour of the wallpaper Teal for the picker of the account.
        Assert.Equal(look == Looks.Retro ? [":root", ".mv-wallthumb--teal"] : [], Leaks(pages, look));
        Assert.Empty(Leaks(shell, look));
        // (the check itself: one selector of a list, and a rule inside an at-rule)
        Assert.Equal([".b"], Leaks($":root[data-os-look=\"{look}\"] .a, .b {{ color: red; }}", look));
        Assert.Equal([".c"], Leaks("@media (max-width: 700px) {\n  .c { color: red; }\n}", look));
        Assert.Empty(Leaks($":root[data-os-look=\"{look}\"] {{ .d, .e:is(.f, .g) {{ color: red; }} @media print {{ .h {{ color: red; }} }} }}", look));

        var palettes = Regex.Matches(pages, $@"\{{(?<body>[^{{}}]*--{look}-{first}:[^{{}}]*)\}}").Select(m => Regex.Matches(m.Groups["body"].Value, $@"(--{look}-[\w-]+):").Select(n => n.Groups[1].Value).ToList()).ToList();
        Assert.Equal(3, palettes.Count);
        Assert.Equal(palettes[0], palettes[1]);
        Assert.Equal(palettes[0], palettes[2]);

        var known = Regex.Matches(pages + shell, $@"(--{look}-[\w-]+):").Select(m => m.Groups[1].Value).ToHashSet();
        Assert.All(Regex.Matches(pages + shell, $@"var\((--{look}-[\w-]+)").Select(m => m.Groups[1].Value).Distinct(), name => Assert.Contains(name, known));
        Assert.All(Regex.Matches(shell, @"url\(""\.\./img/([^""]+)""\)").Select(m => m.Groups[1].Value), pic => Assert.True(File.Exists(Path.Combine(Web, "wwwroot", "img", pic)), pic));
    }

    [Fact]
    public void Retro_names_the_colour_of_the_wallpaper_teal_for_every_look()
        => Assert.Matches(@":root \{ --retro-desk: #[0-9a-f]{6}; \}", Css("retro.css"));

    /// <summary>The selectors that apply without the attribute of the look: every one of a list counts, a rule inside another rule belongs to it, an at-rule (a media query) to nothing.</summary>
    private static List<string> Leaks(string css, string look)
    {
        var leaks = new List<string>();
        var open = new Stack<bool>();
        var from = 0;
        for (var i = 0; i < css.Length; i++)
        {
            switch (css[i])
            {
                case '{':
                    var head = css[from..i].Trim();
                    var rule = !head.StartsWith('@');
                    if (rule && !open.Contains(true))
                    {
                        // commas between parentheses belong to the selector (:is(.a, .b))
                        leaks.AddRange(Regex.Split(head, @",(?![^(]*\))").Select(s => s.Trim()).Where(s => !s.Contains($"[data-os-look=\"{look}\"]", StringComparison.Ordinal)));
                    }

                    open.Push(rule);
                    from = i + 1;
                    break;
                case '}':
                    open.Pop();
                    from = i + 1;
                    break;
                case ';':
                    from = i + 1;
                    break;
            }
        }

        return leaks;
    }

    [Theory]
    [InlineData(Looks.Retro)]
    [InlineData(Looks.Modern)]
    public void Every_part_of_MatOS_has_an_icon_of_the_look(string look)
    {
        var shell = Css($"os-{look}.css");
        var parts = Regex.Matches(Css("os.css"), @"\.os-ico--([a-z]+)\b").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.NotEmpty(parts);
        Assert.All(parts, p => Assert.Contains($".os-ico--{p} {{ --{look}-pic:", shell, StringComparison.Ordinal));
    }

    [Fact]
    public void The_bar_of_the_browser_has_the_colour_of_the_taskbar()
    {
        var faces = Regex.Matches(Css("retro.css"), @"--retro-face:\s*(#[0-9a-f]{6});").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal([Ui.Chrome.RetroLight, Ui.Chrome.RetroDark, Ui.Chrome.RetroDark], faces);
        Assert.Equal((Ui.Chrome.RetroLight, Ui.Chrome.RetroDark), Ui.Chrome.Of(Looks.Retro));
        Assert.Equal((Ui.Chrome.Light, Ui.Chrome.Dark), Ui.Chrome.Of(Looks.Default));
        Assert.Contains("--os-chrome: var(--retro-face);", Css("os-retro.css"), StringComparison.Ordinal);

        var bars = Regex.Matches(Css("modern.css"), @"--modern-mica:\s*(#[0-9a-f]{6});").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal([Ui.Chrome.ModernLight, Ui.Chrome.ModernDark, Ui.Chrome.ModernDark], bars);
        Assert.Equal((Ui.Chrome.ModernLight, Ui.Chrome.ModernDark), Ui.Chrome.Of(Looks.Modern));
        Assert.Contains("--os-chrome: var(--modern-mica);", Css("os-modern.css"), StringComparison.Ordinal);
    }

    /// <summary>The home screen takes a look by its id (js/os.js SHAPES), and every page links the stylesheets of every look.</summary>
    [Fact]
    public void The_script_and_the_head_know_every_look()
    {
        var shapes = Regex.Match(File.ReadAllText(Path.Combine(Web, "wwwroot", "js", "os.js")), @"var SHAPES = \{(.+)\};").Groups[1].Value;
        var head = File.ReadAllText(Path.Combine(Web, "Pages", "Shared", "_Head.cshtml"));
        Assert.All(Looks.All, l => Assert.Matches($@"\b{l.Id}: \{{", shapes));
        Assert.All(Looks.All.Skip(1), l => Assert.Contains($"~/css/{l.Id}.css", head, StringComparison.Ordinal));
        Assert.All(Looks.All.Skip(1), l => Assert.Contains($"~/css/os-{l.Id}.css", head, StringComparison.Ordinal));
    }
}
