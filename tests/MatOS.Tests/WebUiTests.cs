using System.Text.RegularExpressions;

namespace MatOS.Tests;

/// <summary>
/// What the rules of MatDesign say about the pages of MatOS, checked on the source of the pages: they are built from the toolkit
/// (<c>wwwroot/matui</c>), name only icons that exist in its sprite, carry no inline style, script or handler, and the stylesheet of the app uses tokens only.
/// </summary>
public partial class WebUiTests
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

    /// <summary>The folder of the web project (src/MatOS.Web).</summary>
    internal static string WebRoot() => Web;

    private static IEnumerable<string> Pages() => Directory.EnumerateFiles(Path.Combine(Web, "Pages"), "*.cshtml", SearchOption.AllDirectories);

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Web, .. parts]));

    private static HashSet<string> Sprite()
        => SymbolRegex().Matches(Read("wwwroot", "matui", "matui-icons.svg")).Select(m => m.Groups[1].Value).ToHashSet();

    [GeneratedRegex(@"<symbol id=""mat-i-([a-z0-9-]+)""")]
    private static partial Regex SymbolRegex();

    [GeneratedRegex(@"<icon\b[^>]*?\bname=""([^""]+)""")]
    private static partial Regex IconTagRegex();

    [GeneratedRegex(@"""([a-z][a-z0-9-]*)""")]
    private static partial Regex QuotedWordRegex();

    [GeneratedRegex(@"\bUi\.Icon\(""([a-z0-9-]+)""")]
    private static partial Regex UiIconRegex();

    [GeneratedRegex(@"\bIcon = ""([a-z0-9-]+)""")]
    private static partial Regex IconPropertyRegex();

    [GeneratedRegex(@"new\(""[^""]+"", (?:""[^""]*""|null), ""([a-z0-9-]+)""")]
    private static partial Regex NavItemIconRegex();

    [GeneratedRegex(@"new\(""[a-z]+"", ""[^""]+"", ""([a-z0-9-]+)""")]
    private static partial Regex NavSetIconRegex();

    /// <summary>
    /// Razor writes <c>data-x=""</c> for a null value, and an empty <c>data-autorefresh</c> makes the page reload every five seconds (it happened once):
    /// the attribute is written only with a value.
    /// </summary>
    [Fact]
    public void Data_autorefresh_is_never_bound_to_a_value_that_may_be_null()
    {
        foreach (var page in Directory.GetFiles(Path.Combine(Web, "Pages"), "*.cshtml", SearchOption.AllDirectories))
        {
            Assert.DoesNotContain("data-autorefresh=\"@", File.ReadAllText(page), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_toolkit_is_in_the_static_files_and_says_which_version_it_is()
    {
        foreach (var file in new[] { "matui.css", "matui.js", "matui.boot.js", "matui-icons.svg" })
        {
            Assert.True(File.Exists(Path.Combine(Web, "wwwroot", "matui", file)), file + " is missing; scripts/update-matui.ps1 brings it");
        }

        Assert.Matches(@"^/\* MatUi \S+ \(", File.ReadLines(Path.Combine(Web, "wwwroot", "matui", "matui.css")).First());
    }

    [Fact]
    public void The_accent_of_the_app_is_the_one_the_toolkit_has_for_it()
    {
        // Ui.App.Accent colours the bar of the browser; the colour of the app itself comes from data-app in matui.css (the registry of MatDesign).
        var inCode = Regex.Match(Read("Support", "Ui.cs"), @"Accent = ""(#[0-9a-f]{6})""").Groups[1].Value;
        var inCss = Regex.Match(Read("wwwroot", "matui", "matui.css"), @"\[data-app=""matos""\]\s*\{\s*--mat-app-accent:\s*(#[0-9a-f]{6})").Groups[1].Value;
        Assert.NotEmpty(inCss);
        Assert.Equal(inCss, inCode);
    }

    [Fact]
    public void The_bar_of_the_browser_on_the_home_screen_has_the_colour_of_its_status_bar()
    {
        // Ui.Chrome is the first colour (_Head), --os-chrome in os.css the one js/os.js keeps current: light, and dark in both places the dark theme is written.
        var ui = Read("Support", "Ui.cs");
        var light = Regex.Match(ui, @"Light = ""(#[0-9a-f]{6})""").Groups[1].Value;
        var dark = Regex.Match(ui, @"Dark = ""(#[0-9a-f]{6})""").Groups[1].Value;
        var css = Read("wwwroot", "css", "os.css");
        Assert.NotEmpty(light);
        Assert.NotEmpty(dark);
        Assert.Equal([light], Regex.Matches(css, @"^\s*--os-chrome:\s*(#[0-9a-f]{6});", RegexOptions.Multiline).Select(m => m.Groups[1].Value));
        Assert.Equal([dark, dark], Regex.Matches(css, @"--os-chrome:\s*(#[0-9a-f]{6});\s*\}").Select(m => m.Groups[1].Value));
        Assert.Equal(light, Regex.Match(Read("wwwroot", "manifest.webmanifest"), @"""theme_color"":\s*""(#[0-9a-f]{6})""").Groups[1].Value);
        // The status bar keeps clear of what the device keeps at the top (a notch): its height includes the inset. A phone has no status bar (the app MatOS
        // has what it held): what keeps clear of it keeps clear of the inset alone.
        Assert.Contains("--os-status-h: calc(34px + var(--os-safe-top));", css, StringComparison.Ordinal);
        Assert.Contains("--os-status-h: var(--os-safe-top);", css, StringComparison.Ordinal);
    }

    [Fact]
    public void MatOS_itself_is_first_in_the_dock_and_cannot_leave_the_home_screen()
    {
        // first in the dock as it comes, for an administrator and a user; kept there (HomeLayout.Keeping, its own test) unless it is on a page
        var launcher = Read("Support", "Launcher.cs");
        Assert.Equal(2, Regex.Matches(launcher, @"\[\s*MatOS,").Count);
        Assert.Contains("MatOSKey = \"s:matos\"", launcher, StringComparison.Ordinal);
        Assert.Contains("Launcher.KeepMatOS(", Read("Pages", "Index.cshtml.cs"), StringComparison.Ordinal);
        // the page and the dock draw it as fixed (no minus, no Remove: js/os.js fixed()), and it opens the panel MatOS
        var index = Read("Pages", "Index.cshtml");
        Assert.Equal(2, Regex.Matches(index, @"data-os-center[^>]*data-os-fixed").Count);
        Assert.Contains("id=\"os-center\"", Read("Pages", "Shared", "_Launcher.cshtml"), StringComparison.Ordinal);
    }

    /// <summary>
    /// A launcher's window has the launcher's name, not the app's (docs/ARCHITECTURE.md "A launcher's window is the launcher's"): its icon on the screen and in the dock
    /// names it (data-window-name, only a launcher's: a plain app's window takes the title of its page), and js/os.js keeps that name over the page's title and across a reload.
    /// </summary>
    [Fact]
    public void A_launcher_names_its_window_and_the_window_keeps_that_name()
    {
        var index = Read("Pages", "Index.cshtml");
        Assert.Contains("data-window-name=\"@l.Label\"", index, StringComparison.Ordinal);
        Assert.Contains("data-window-name=\"@l?.Label\"", index, StringComparison.Ordinal);
        Assert.Equal(2, Regex.Matches(index, "data-window-name=").Count);
        var os = Read("wwwroot", "js", "os.js");
        // the window takes the launcher's name (or the one it had before a reload) and shows it before its first page has loaded
        Assert.Contains("name: windowName(app) || opts.name || null", os, StringComparison.Ordinal);
        Assert.Contains("setTitle(w, w.name || opts.title || '')", os, StringComparison.Ordinal);
        Assert.Contains("setTitle(w, w.name || (doc.title", os, StringComparison.Ordinal);
        // a reload: the name is kept in sessionStorage and given back
        Assert.Contains("name: w.name,", os, StringComparison.Ordinal);
        Assert.Contains("name: typeof k.name === 'string' && k.name ? k.name : null", os, StringComparison.Ordinal);
        // the address (decoded, path=/...) finds the launcher's window (path=%2F...), and a new window takes the key of the launcher, not the decoded path
        var fromAddress = os[os.IndexOf("function fromAddress()", StringComparison.Ordinal)..];
        fromAddress = fromAddress[..fromAddress.IndexOf("window.addEventListener('popstate'", StringComparison.Ordinal)];
        Assert.Contains("ownPath(decodeURIComponent(p)) === path", fromAddress, StringComparison.Ordinal);
        Assert.Contains("same(pathOf(o)) || same(o.url) || same(o.start)", fromAddress, StringComparison.Ordinal);
        Assert.Contains("$$('[data-window]').filter(function (a) { return same(a.getAttribute('data-window')); })", fromAddress, StringComparison.Ordinal);
        Assert.Contains("open(named ? named.getAttribute('data-window') : path,", fromAddress, StringComparison.Ordinal);
        // a new tab with that address (a bookmark) has no windows to restore: the address is kept until fromAddress has read it
        Assert.Contains("if (!want) { if (addressRead) {", os, StringComparison.Ordinal);
        Assert.Contains("restoreWindows();\n  fromAddress();\n  addressRead = true;", os.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_icon_the_pages_name_is_in_the_sprite()
    {
        var sprite = Sprite();
        var missing = new List<string>();
        foreach (var file in Pages().Concat(Directory.EnumerateFiles(Web, "*.cs", SearchOption.AllDirectories).Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))))
        {
            var text = File.ReadAllText(file);
            var names = new List<string>();
            foreach (Match tag in IconTagRegex().Matches(text))
            {
                var value = tag.Groups[1].Value;
                names.AddRange(value.StartsWith('@') ? QuotedWordRegex().Matches(value).Select(m => m.Groups[1].Value) : [value]);
            }

            names.AddRange(UiIconRegex().Matches(text).Select(m => m.Groups[1].Value));
            names.AddRange(IconPropertyRegex().Matches(text).Select(m => m.Groups[1].Value));
            if (file.EndsWith("Navigation.cs", StringComparison.Ordinal))
            {
                names.AddRange(NavItemIconRegex().Matches(text).Select(m => m.Groups[1].Value));
                names.AddRange(NavSetIconRegex().Matches(text).Select(m => m.Groups[1].Value));
            }

            missing.AddRange(names.Where(n => !sprite.Contains(n)).Select(n => $"{Path.GetRelativePath(Web, file)}: {n}"));
        }

        Assert.Empty(missing);
    }

    [Fact]
    public void The_pages_find_their_icons_by_name_at_all()
    {
        // The test above must not pass because it finds nothing.
        var count = Pages().Sum(f => IconTagRegex().Matches(File.ReadAllText(f)).Count);
        Assert.True(count > 100, $"found only {count} icons in the pages");
    }

    [Fact]
    public void A_page_has_no_inline_style_no_inline_script_and_no_event_handler()
    {
        var problems = new List<string>();
        foreach (var file in Pages())
        {
            var text = File.ReadAllText(file);
            if (Regex.IsMatch(text, @"<[a-z][^>]*\sstyle="""))
            {
                problems.Add(Path.GetRelativePath(Web, file) + ": style attribute");
            }

            if (Regex.IsMatch(text, @"<[a-z][^>]*\son[a-z]+="""))
            {
                problems.Add(Path.GetRelativePath(Web, file) + ": event handler attribute");
            }

            if (Regex.IsMatch(text, @"<script(?![^>]*\ssrc=)[^>]*>"))
            {
                problems.Add(Path.GetRelativePath(Web, file) + ": inline script");
            }
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void A_page_loads_nothing_from_another_site()
    {
        var problems = Pages().Where(f => Regex.IsMatch(File.ReadAllText(f), @"(src|href)=""https?://")).Select(f => Path.GetRelativePath(Web, f)).ToList();
        Assert.Empty(problems);
    }

    [Fact]
    public void The_stylesheet_of_the_app_uses_tokens_and_no_literal_colours()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "matos.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
    }

    /// <summary>
    /// The notification center of the home screen (css/os-notify.css, js/os-notify.js): the colours of the home screen only (--os-*), its own classes start with
    /// os-notify, it honours reduced motion, the home screen loads both, and the bell opens the panel instead of a window.
    /// </summary>
    [Fact]
    public void The_notification_center_of_the_home_screen_is_a_panel_in_the_look_of_the_home_screen()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "os-notify.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
        Assert.DoesNotMatch(@":\s*(white|black|red|green|blue|gray|grey)\b", css);
        Assert.DoesNotMatch(@"var\(--mat-", css);
        Assert.All(Regex.Matches(css, @"(?<![\w-])\.([a-z][\w-]*)").Select(m => m.Groups[1].Value).Distinct(),
            c => Assert.True(c.StartsWith("os-notify") || c is "is-leaving" or "is-stacked" or "is-unread" or "is-swiping" or "is-gone" or "is-open" or "is-left" or "is-right" or "is-armed" or "mat-icon",
                $".{c} is not of the notification center"));
        Assert.Contains("prefers-reduced-motion", css, StringComparison.Ordinal);
        Assert.Matches(@"ViewData\[""Os""\] is true\)\s*\{[^}]*css/os\.css[^}]*css/os-notify\.css", Read("Pages", "Shared", "_Head.cshtml"));
        var launcher = Read("Pages", "Shared", "_Launcher.cshtml");
        Assert.Matches(@"js/os\.js[^\n]*\n\s*<script src=""~/js/os-notify\.js""", launcher);
        Assert.Contains("id=\"os-notify\"", launcher, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"data-os-bell[^>]*data-window|data-window[^>]*data-os-bell", launcher);
        Assert.Matches(@"<button[^>]*data-os-notify data-os-bell", launcher);
        // os.js asks the center first on Back, and the bell of os.js is the center's
        var os = Read("wwwroot", "js", "os.js");
        Assert.Contains("window.MatOSNotify.back()", os, StringComparison.Ordinal);
        Assert.Contains("window.MatOSNotify.bell()", os, StringComparison.Ordinal);
        var script = Read("wwwroot", "js", "os-notify.js");
        Assert.Contains("prefers-reduced-motion", script, StringComparison.Ordinal);
        Assert.Contains("/restore", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_classes_of_the_app_start_with_mv()
    {
        // CODE-04: the toolkit's classes start with mat-, the app's own ones with its own prefix.
        var css = Regex.Replace(Read("wwwroot", "css", "matos.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        var selectors = Regex.Matches(css, @"(?<![\w-])\.([a-z][a-z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct();
        Assert.All(selectors, c => Assert.True(c.StartsWith("mv-") || c.StartsWith("mat-") || c is "is-active" or "is-invalid", $".{c} is neither of the app nor of the toolkit"));
    }

    /// <summary>The Task Manager (css/tasks.css): the toolkit's tokens only, its own classes start with mv-tm, and its page loads it and its script.</summary>
    [Fact]
    public void The_stylesheet_of_the_Task_Manager_uses_tokens_and_its_own_classes()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "tasks.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
        Assert.DoesNotMatch(@":\s*(white|black|red|green|blue|gray|grey)\b", css);
        Assert.Contains("prefers-reduced-motion", css, StringComparison.Ordinal);
        var selectors = Regex.Matches(css, @"(?<![\w-])\.([a-z][a-z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("mv-tm-card", selectors);
        Assert.All(selectors, c => Assert.True(c.StartsWith("mv-tm") || c.StartsWith("mat-") || c is "mv-progress", $".{c} is neither of the Task Manager nor of the toolkit"));

        var page = Read("Pages", "Tasks", "Index.cshtml");
        Assert.Contains("ViewData[\"Tasks\"] = true", page, StringComparison.Ordinal);
        Assert.Contains("~/js/tasks.js", page, StringComparison.Ordinal);
        Assert.Matches(@"ViewData\[""Tasks""\] is true\)\s*\{[^}]*css/tasks\.css", Read("Pages", "Shared", "_Head.cshtml"));
    }

    /// <summary>
    /// The backups (css/backups.css): the toolkit's tokens only, its own classes start with mv-bk, the pages say they want it, and the pages with a chart or the
    /// wizard of a task load js/backups.js. The task list is cards, the wizard and the restore are the toolkit's wizard (docs/ARCHITECTURE.md "Backup tasks").
    /// </summary>
    [Fact]
    public void The_backups_have_their_own_stylesheet_of_tokens_and_the_toolkit_s_wizard()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "backups.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
        Assert.DoesNotMatch(@":\s*(white|black|red|green|blue|gray|grey)\b", css);
        Assert.Contains("prefers-reduced-motion", css, StringComparison.Ordinal);
        var selectors = Regex.Matches(css, @"(?<![\w-])\.([a-z][a-z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("mv-bk-task", selectors);
        Assert.All(selectors, c => Assert.True(c.StartsWith("mv-bk") || c.StartsWith("mat-"), $".{c} is neither of the backups nor of the toolkit"));
        Assert.Matches(@"ViewData\[""Backups""\] is true\)\s*\{[^}]*css/backups\.css", Read("Pages", "Shared", "_Head.cshtml"));

        foreach (var page in new[] { "Index", "Task", "Plan", "Restore", "History" })
        {
            Assert.Contains("ViewData[\"Backups\"] = true", Read("Pages", "Backups", page + ".cshtml"), StringComparison.Ordinal);
        }

        Assert.Contains("~/js/backups.js", Read("Pages", "Backups", "Task.cshtml"), StringComparison.Ordinal);
        var plan = Read("Pages", "Backups", "Plan.cshtml");
        Assert.Contains("~/js/backups.js", plan, StringComparison.Ordinal);
        Assert.Contains("data-wizard", plan, StringComparison.Ordinal);
        Assert.Equal(5, Regex.Matches(plan, @"class=""mat-wizard__step""").Count);
        Assert.Contains("class=\"mat-steps\"", Read("Pages", "Backups", "Restore.cshtml"), StringComparison.Ordinal);
        Assert.Contains("class=\"mat-stats", Read("Pages", "Backups", "Index.cshtml"), StringComparison.Ordinal);
    }

    /// <summary>The file manager (css/files.css): the toolkit's tokens only, its own classes start with mv-fm, and its page loads it and its script.</summary>
    [Fact]
    public void The_stylesheet_of_the_file_manager_uses_tokens_and_its_own_classes()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "files.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
        Assert.DoesNotMatch(@":\s*(white|black|red|green|blue|gray|grey)\b", css);
        Assert.Contains("prefers-reduced-motion", css, StringComparison.Ordinal);
        var selectors = Regex.Matches(css, @"(?<![\w-])\.([a-z][a-z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("mv-fm__tile", selectors);
        Assert.All(selectors, c => Assert.True(c.StartsWith("mv-fm") || c.StartsWith("mat-") || c is "is-selected" or "is-drop" or "is-dropping" or "is-done" or "is-failed" or "is-side-open" or "is-idle",
            $".{c} is neither of the file manager nor of the toolkit"));

        var page = Read("Pages", "Files", "Index.cshtml");
        Assert.Contains("ViewData[\"Files\"] = true", page, StringComparison.Ordinal);
        Assert.Contains("~/js/files.js", page, StringComparison.Ordinal);
        Assert.Matches(@"ViewData\[""Files""\] is true\)\s*\{[^}]*css/files\.css", Read("Pages", "Shared", "_Head.cshtml"));
    }

    /// <summary>The look of the store (css/store.css) is made of the toolkit's tokens, and it moves only when motion is welcome.</summary>
    [Fact]
    public void The_stylesheet_of_the_store_uses_tokens_and_no_literal_colours()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "store.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
        Assert.DoesNotMatch(@":\s*(white|black|red|green|blue|gray|grey)\b", css);
        Assert.Contains("prefers-reduced-motion", css, StringComparison.Ordinal);
    }

    [Fact]
    public void The_classes_of_the_store_are_its_own_or_the_toolkits()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "store.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        var selectors = Regex.Matches(css, @"(?<![\w-])\.([a-z][a-z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("mv-store-app", selectors);
        Assert.All(selectors, c => Assert.True(
            c.StartsWith("mv-store") || c.StartsWith("mat-") || c is "mv-appicon" or "mv-in-window",
            $".{c} is neither of the store nor of the toolkit"));
    }

    [Fact]
    public void The_pages_of_the_store_load_its_stylesheet()
    {
        var store = Directory.EnumerateFiles(Path.Combine(Web, "Pages", "Store"), "*.cshtml").Where(f => !Path.GetFileName(f).StartsWith('_')).ToList();
        Assert.NotEmpty(store);
        Assert.All(store, f => Assert.Contains("ViewData[\"Store\"] = true", File.ReadAllText(f), StringComparison.Ordinal));
        Assert.Matches(@"ViewData\[""Store""\] is true\)\s*\{[^}]*css/store\.css", Read("Pages", "Shared", "_Head.cshtml"));
    }

    /// <summary>The store says how far an app is in plain words: the catalog's note on the state (tests, integration) stands among the technical notes only.</summary>
    [Fact]
    public void The_store_speaks_of_the_state_in_plain_words()
    {
        Assert.DoesNotContain("StateNote", Read("Pages", "Store", "Index.cshtml"), StringComparison.Ordinal);
        var page = Read("Pages", "Store", "Install.cshtml");
        Assert.Contains("StoreWords.State(", page, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(page, @"app\.StateNote\b"));
        Assert.Matches(@"app\.StateNote[^;]*app\.Notes\.Prepend", page);
    }

    /// <summary>The look of the first start (css/onboarding.css) is made of tokens too: the --os-* of the home screen and the --mat-* of the toolkit.</summary>
    [Fact]
    public void The_stylesheet_of_the_first_start_uses_tokens_and_no_literal_colours()
    {
        var css = Regex.Replace(Read("wwwroot", "css", "onboarding.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        Assert.DoesNotMatch(@"#[0-9a-fA-F]{3,8}\b|\brgba?\(|\bhsla?\(", css);
        Assert.DoesNotMatch(@":\s*(white|black|red|green|blue|gray|grey)\b", css);
        Assert.Contains("prefers-reduced-motion", css, StringComparison.Ordinal);
    }

    [Fact]
    public void The_classes_of_the_first_start_start_with_ob()
    {
        // Its own prefix (ob-), beside the home screen's (os-) and the toolkit's (mat-), whose classes it reuses.
        var css = Regex.Replace(Read("wwwroot", "css", "onboarding.css"), @"/\*.*?\*/", string.Empty, RegexOptions.Singleline);
        var selectors = Regex.Matches(css, @"(?<![\w-])\.([a-z][a-z0-9_-]*)").Select(m => m.Groups[1].Value).Distinct().ToList();
        Assert.Contains("ob-card", selectors);
        Assert.All(selectors, c => Assert.True(
            c.StartsWith("ob-") || c.StartsWith("os-") || c.StartsWith("mat-") || c is "os" || c.StartsWith("is-"),
            $".{c} is neither of the first start, of the home screen nor of the toolkit"));
    }

    [Fact]
    public void The_pages_of_the_first_start_are_in_its_own_look()
    {
        var setup = Directory.EnumerateFiles(Path.Combine(Web, "Pages", "Setup"), "*.cshtml").Where(f => !Path.GetFileName(f).StartsWith('_')).ToList();
        Assert.Equal(["Account.cshtml", "Choose.cshtml", "Engines.cshtml", "Index.cshtml", "Mail.cshtml", "Progress.cshtml", "Resume.cshtml"], setup.Select(Path.GetFileName).Order());
        Assert.All(setup, f => Assert.Contains("Layout = \"_Onboarding\"", File.ReadAllText(f), StringComparison.Ordinal));

        var layout = Read("Pages", "Shared", "_Onboarding.cshtml");
        Assert.Contains("js/onboarding.js", layout, StringComparison.Ordinal);
        Assert.Contains("data-top-level", layout, StringComparison.Ordinal);
        Assert.Contains("data-wallpaper", layout, StringComparison.Ordinal);
        Assert.Contains("onboarding.css", Read("Pages", "Shared", "_Head.cshtml"), StringComparison.Ordinal);
    }

    /// <summary>
    /// The update screen covers the home screen (in its own look) and every page of the toolkit outside it; a page in a window draws none (the home screen
    /// behind it covers the window), and nothing underneath can be used (a modal dialog that Escape does not close while an update runs).
    /// </summary>
    [Fact]
    public void The_update_screen_is_on_the_home_screen_and_on_the_pages_outside_it()
    {
        var launcher = Read("Pages", "Shared", "_Launcher.cshtml");
        var layout = Read("Pages", "Shared", "_Layout.cshtml");
        Assert.Contains("<partial name=\"_UpdateScreen\" model=\"@(\"os\")\" />", launcher, StringComparison.Ordinal);
        Assert.Contains("<partial name=\"_UpdateScreen\" model=\"@(\"mat\")\" />", layout, StringComparison.Ordinal);
        Assert.Contains("js/update-screen.js", launcher, StringComparison.Ordinal);
        Assert.Contains("js/update-screen.js", layout, StringComparison.Ordinal);

        var script = Read("wwwroot", "js", "update-screen.js");
        Assert.Contains("window.top !== window.self", script, StringComparison.Ordinal);
        Assert.Contains("showModal()", script, StringComparison.Ordinal);
        Assert.Contains("addEventListener('cancel'", script, StringComparison.Ordinal);
        Assert.Contains("/api/updates/screen", script, StringComparison.Ordinal);
    }

    /// <summary>
    /// The home screen has the look airy like every layout, and keeps the colour of its status bar (js/os.js, --os-chrome) in theme-color: under a look
    /// matui.js writes the colour of a header bar there, which the home screen does not have, unless the page says it keeps the metas itself (MatUi 0.14.0).
    /// </summary>
    [Fact]
    public void The_home_screen_has_the_look_and_keeps_its_own_theme_color()
    {
        var html = Regex.Match(Read("Pages", "Shared", "_Launcher.cshtml"), "<html [^\n]*>").Value;
        Assert.Contains("data-look=\"airy\"", html, StringComparison.Ordinal);
        Assert.Contains("data-theme-color=\"own\"", html, StringComparison.Ordinal);
        Assert.Contains("root.getAttribute('data-theme-color') === 'own'", Read("wwwroot", "matui", "matui.js"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_tour_of_the_home_screen_is_loaded_only_when_it_is_due()
    {
        var launcher = Read("Pages", "Shared", "_Launcher.cshtml");
        Assert.Matches(@"ViewData\[""Tour""\] is true\)\s*\{[^}]*js/onboarding\.js", launcher);
        Assert.Contains("data-ob-tour", Read("Pages", "Index.cshtml"), StringComparison.Ordinal);
    }

    /// <summary>
    /// A page in a window opens another window only through the home screen (<c>mv-open</c>): window-mode.js posts it to its own origin, and os.js takes it only
    /// from that origin, from a frame of one of its windows, and for a path of this MatOS (never <c>//host</c> or <c>/\host</c>).
    /// </summary>
    [Fact]
    public void A_page_in_a_window_opens_another_window_only_through_the_home_screen()
    {
        var mode = Read("wwwroot", "js", "window-mode.js");
        Assert.Contains("window.top.postMessage({ type: 'mv-open', url: own, title: a.getAttribute('data-title') || '' }, location.origin);", mode, StringComparison.Ordinal);
        Assert.Matches(@"own = ownPath\(own\);\s*if \(own\) \{[^}]*mv-open", mode);

        // The path check: a control character (the address parser drops a tab or a line break: /<tab>/host is //host) or a backslash is refused, and the path is
        // resolved and kept only on this origin; the resolved path is what opens. The same in both scripts.
        const string check = "if (typeof path !== 'string' || path.charAt(0) !== '/' || /[\\u0000-\\u001F\\u007F\\\\]/.test(path)) { return null; }";
        Assert.Contains(check, mode, StringComparison.Ordinal);
        Assert.Contains("return u.origin === window.location.origin ? u.pathname + u.search + u.hash : null;", mode, StringComparison.Ordinal);
        var os = Read("wwwroot", "js", "os.js");
        Assert.Contains(check, os, StringComparison.Ordinal);
        Assert.Contains("return u.origin === location.origin ? u.pathname + u.search + u.hash : null;", os, StringComparison.Ordinal);
        Assert.Contains("path = ownPath(path);", os, StringComparison.Ordinal);
        var listener = Regex.Match(os, @"window\.addEventListener\('message', function \(e\) \{(.*?)\n  \}\);", RegexOptions.Singleline);
        Assert.True(listener.Success, "the message listener of os.js");
        var body = listener.Groups[1].Value;
        var origin = body.IndexOf("e.origin !== location.origin", StringComparison.Ordinal);
        var frame = body.IndexOf("o.frame.contentWindow === e.source", StringComparison.Ordinal);
        var path = body.IndexOf("var url = ownPath(e.data.url);", StringComparison.Ordinal);
        var opens = body.IndexOf("open(url, ", StringComparison.Ordinal);
        Assert.DoesNotContain("open(e.data.url", body, StringComparison.Ordinal);
        Assert.True(origin >= 0 && frame > origin && path > frame && opens > path, "mv-open is opened only behind the origin, the frame and the path checks");

        // The end of the first start opens the list in a window, once.
        Assert.Contains("open('/Start', { title: 'Getting started' });", os, StringComparison.Ordinal);
    }

    [Fact]
    public void The_list_Getting_started_is_a_page_of_the_toolkit()
    {
        var page = Read("Pages", "Start", "Index.cshtml");
        Assert.DoesNotContain("Layout = ", page, StringComparison.Ordinal);
        Assert.Matches(@"<ul class=""mat-itemlist [^""]*\bmat-itemlist--tasks\b", page);
        Assert.Contains("\"is-done\"", page, StringComparison.Ordinal);
        Assert.Contains("data-autorefresh=\"30000\"", page, StringComparison.Ordinal);
        Assert.Contains("<icon name=\"check-circle\" />", page, StringComparison.Ordinal);
        Assert.Contains("<icon name=\"circle\" />", page, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"class=""[^""]*\b(ob|os)-", page);
        Assert.Contains("\"/Start\"", Read("Program.cs"), StringComparison.Ordinal);
        Assert.Contains("data-window=\"/Start\"", Read("Pages", "Index.cshtml"), StringComparison.Ordinal);
    }

    [Fact]
    public void Every_form_of_the_toolkit_is_novalidate()
    {
        // FORM-05: the browser shows no bubbles; the messages come from the toolkit and from the model.
        var problems = new List<string>();
        foreach (var file in Pages())
        {
            var text = File.ReadAllText(file);
            foreach (Match form in Regex.Matches(text, @"<form\b[^>]*\bclass=""[^""]*\bmat-form\b[^""]*""[^>]*>"))
            {
                if (!form.Value.Contains("novalidate", StringComparison.Ordinal))
                {
                    problems.Add(Path.GetRelativePath(Web, file) + ": a mat-form without novalidate");
                }
            }
        }

        Assert.Empty(problems);
    }

    /// <summary>The App Builder: the icons of its templates are in the sprite, its workspace has its five tabs, and only the conversation loads the live script.</summary>
    [Fact]
    public void The_App_Builder_names_icons_of_the_sprite_and_its_workspace_has_its_tabs()
    {
        var sprite = Sprite();
        Assert.All(MatOS.Core.Builder.BuilderTemplates.All, t => Assert.Contains(t.Icon, sprite));

        var head = Read("Pages", "Builder", "BuilderPageModel.cs");
        foreach (var tab in new[] { "App", "Files", "Versions", "Settings", "Entry" })
        {
            Assert.Contains($"Href = $\"/Builder/{tab}?id=", head, StringComparison.Ordinal);
            Assert.Contains("<partial name=\"_BuilderHead\" model=\"Model\" />", Read("Pages", "Builder", tab + ".cshtml"), StringComparison.Ordinal);
        }

        Assert.Contains("~/js/builder.js", Read("Pages", "Builder", "App.cshtml"), StringComparison.Ordinal);
        Assert.Contains("data-builder-live=", Read("Pages", "Builder", "_BuilderLive.cshtml"), StringComparison.Ordinal);
    }

    /// <summary>
    /// The conversation of the App Builder is a chat (docs/ARCHITECTURE.md "The conversation"): a scroll area of its own, the composer always there with Build and Ask
    /// as real radios (it works without the script), Send or Stop; the head keeps the rest in its menu More, Remove apart; Enter sends, but never in the middle of a
    /// word an input method is still composing.
    /// </summary>
    [Fact]
    public void The_conversation_of_the_App_Builder_is_a_chat_with_its_composer_always_at_the_bottom()
    {
        var page = Read("Pages", "Builder", "App.cshtml");
        foreach (var part in new[] { "data-builder-scroll", "data-builder-send", "data-builder-stop", "data-builder-input", "data-builder-jump", "name=\"Mode\" value=\"ask\"", "name=\"Mode\" value=\"build\"", "form=\"builder-stop\"" })
        {
            Assert.Contains(part, page, StringComparison.Ordinal);
        }

        // The composer is drawn whatever the AI does: only its last button changes (Send or Stop).
        var composer = page.IndexOf("id=\"composer\"", StringComparison.Ordinal);
        Assert.True(composer > 0, "the composer");
        Assert.DoesNotMatch(@"@if \(!Model\.Busy\)\s*\{\s*<form[^>]*id=""composer""", page);

        var head = Read("Pages", "Builder", "_BuilderHead.cshtml");
        Assert.Contains("data-menu-toggle=\"builder-more\"", head, StringComparison.Ordinal);
        Assert.Contains("mat-menu__item--danger", head, StringComparison.Ordinal);
        Assert.Single(Regex.Matches(head, "/Apps/Open"));

        var script = Read("wwwroot", "js", "builder.js");
        Assert.Contains("isComposing", script, StringComparison.Ordinal);
        Assert.Contains("requestSubmit", script, StringComparison.Ordinal);
        Assert.DoesNotContain("innerHTML", script, StringComparison.Ordinal);
    }
}
