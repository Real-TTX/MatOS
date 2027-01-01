using System.Text.Json;
using System.Text.RegularExpressions;
using MatOS.Core.Integrations;

namespace MatOS.Tests;

/// <summary>
/// The menus of a page in the status bar of the home screen (MatDesign docs/PLATFORM.md "The menus of the window in front"): the rules of <see cref="AppMenus"/>, the same
/// numbers and checks in js/os.js (which applies them to what a frame sends), the page's side in js/window-mode.js, and the menus of the settings.
/// </summary>
public class AppMenuTests
{
    private static readonly string Web = Path.Combine(FindRoot(), "src", "MatOS.Web");

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatOS.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatOS.slnx not found");
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine([Web, .. parts]));

    private static AppMenu Menu(string label, params AppMenuItem[] items) => new(label, items);

    [Fact]
    public void A_link_is_a_path_of_the_app_only()
    {
        Assert.True(AppMenus.IsOwnPath("/Settings"));
        Assert.True(AppMenus.IsOwnPath("/Settings/Updates?tab=apps#top"));
        foreach (var bad in new[] { "//evil.example", "/\\evil.example", "/\t/evil.example", "/\n/x", "https://evil.example/", "javascript:alert(1)", "Settings", "", "/" + new string('a', 600) })
        {
            Assert.False(AppMenus.IsOwnPath(bad), bad);
        }
    }

    [Fact]
    public void A_command_is_a_short_word_of_safe_characters()
    {
        Assert.True(AppMenus.IsCommand("check-updates"));
        Assert.True(AppMenus.IsCommand("sort:name.asc_1"));
        foreach (var bad in new[] { "", "a b", "x\"]", "<b>", new string('a', 65) })
        {
            Assert.False(AppMenus.IsCommand(bad), bad);
        }
    }

    [Fact]
    public void Wrong_entries_are_left_out_and_lines_stand_only_between_entries()
    {
        var menus = AppMenus.Clean(
        [
            Menu("File",
                AppMenuItem.Line,
                AppMenuItem.Link("Bad", "//evil.example"),
                AppMenuItem.Run("Save", "save"),
                AppMenuItem.Line,
                AppMenuItem.Line,
                new AppMenuItem { Label = "   " , Command = "nothing" },
                new AppMenuItem { Label = "Later", Command = "later", Hidden = true },
                new AppMenuItem { Label = "Neither" },
                AppMenuItem.Link("Open", "/open"),
                AppMenuItem.Line),
            Menu("Empty", AppMenuItem.Link("Bad", "javascript:x")),
            Menu("   ", AppMenuItem.Link("No label of its menu", "/x")),
        ]);

        var file = Assert.Single(menus);
        Assert.Equal("File", file.Label);
        Assert.Equal(["Save", null, "Open"], file.Items.Select(i => i.Label));
        Assert.True(file.Items[1].Separator);
    }

    [Fact]
    public void Labels_are_text_folded_and_cut_and_the_numbers_are_limited()
    {
        var label = "  A   very\tlong " + new string('x', 100);
        var many = Enumerable.Range(0, 60).Select(i => AppMenuItem.Run("Item " + i, "c" + i)).ToArray();
        var menus = AppMenus.Clean(Enumerable.Range(0, 12).Select(i => Menu(i == 0 ? label : "M" + i, many)).ToList());

        Assert.Equal(AppMenus.MaxMenus, menus.Count);
        Assert.Equal(AppMenus.MaxMenuLabel, menus[0].Label.Length);
        Assert.StartsWith("A very long x", menus[0].Label, StringComparison.Ordinal);
        Assert.All(menus, m => Assert.Equal(AppMenus.MaxItems, m.Items.Count));
        Assert.Equal(AppMenus.MaxItemLabel, AppMenus.Text(new string('y', 200), AppMenus.MaxItemLabel)!.Length);
    }

    [Fact]
    public void A_submenu_has_one_level_and_at_most_its_number_of_entries()
    {
        var deep = new AppMenuItem { Label = "Deeper", Items = [AppMenuItem.Run("Too deep", "deep")] };
        var sub = new AppMenuItem { Label = "Sort by", Items = [deep, .. Enumerable.Range(0, 30).Select(i => AppMenuItem.Run("S" + i, "s" + i))] };
        var menu = Assert.Single(AppMenus.Clean([Menu("View", sub)]));

        var items = Assert.Single(menu.Items).Items!;
        Assert.Equal(AppMenus.MaxSubItems, items.Count);
        Assert.DoesNotContain(items, i => i.Label == "Deeper");
        Assert.All(items, i => Assert.Null(i.Items));
    }

    [Fact]
    public void The_json_cannot_close_its_template_and_names_only_what_is_set()
    {
        var json = AppMenus.ToJson([Menu("File", AppMenuItem.Run("</template><script>alert(1)</script> & more", "save"), AppMenuItem.Link("Grid", "/grid", isChecked: false))]);

        Assert.DoesNotContain("<", json, StringComparison.Ordinal);
        Assert.DoesNotContain("&", json, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.GetProperty("menus")[0].GetProperty("items");
        Assert.Equal("</template><script>alert(1)</script> & more", items[0].GetProperty("label").GetString());
        Assert.False(items[0].TryGetProperty("disabled", out _));
        Assert.False(items[0].TryGetProperty("checked", out _));
        Assert.False(items[1].GetProperty("checked").GetBoolean());
    }

    [Fact]
    public void The_home_screen_applies_the_same_rules_to_what_a_frame_sends()
    {
        var os = Read("wwwroot", "js", "os.js");
        foreach (var (name, value) in new[]
        {
            ("MAX_MENUS", AppMenus.MaxMenus), ("MAX_ITEMS", AppMenus.MaxItems), ("MAX_SUB", AppMenus.MaxSubItems),
            ("MAX_MENU_LABEL", AppMenus.MaxMenuLabel), ("MAX_ITEM_LABEL", AppMenus.MaxItemLabel), ("MAX_SHORTCUT", AppMenus.MaxShortcut),
        })
        {
            Assert.Contains($"{name} = {value}", os, StringComparison.Ordinal);
        }

        Assert.Contains("var MENU_COMMAND = /" + AppMenus.CommandPattern + "/;", os, StringComparison.Ordinal);
        // a label goes in as text, never as markup; a link is resolved against the origin of the frame and kept only there
        var section = os[os.IndexOf("function cleanMenus(", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("\n  }\n", StringComparison.Ordinal)];
        Assert.DoesNotContain("innerHTML", section, StringComparison.Ordinal);
        Assert.Contains("if (u.origin !== origin) { return null; }", section, StringComparison.Ordinal);
        // in the whole part of the menus no markup is written but empty and the toolkit's icons (the labels are textContent)
        var part = Regex.Match(os, @"// -+ the menus of the window in front.*?// -+ the bell", RegexOptions.Singleline).Value;
        Assert.Contains("b.textContent = m.label;", part, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\.innerHTML\s*=(?>\s*)(?!''|icon\()", part);
    }

    [Fact]
    public void The_home_screen_takes_a_menu_only_from_the_frame_of_its_window_and_the_origin_opened_there()
    {
        var os = Read("wwwroot", "js", "os.js");
        Assert.Contains("e.data.type !== 'mat-app-menu') { return; }", os, StringComparison.Ordinal);
        Assert.Contains("o.frame.contentWindow === e.source && e.origin === frameOrigin(o)", os, StringComparison.Ordinal);
        Assert.DoesNotContain("postMessage({ type: 'mat-shell-hello', version: 1 }, '*')", os, StringComparison.Ordinal);
        Assert.Contains("postMessage({ type: 'mat-app-command', version: 1, command: ", os, StringComparison.Ordinal);
    }

    [Fact]
    public void A_page_in_a_window_answers_only_the_home_screen_of_its_own_origin()
    {
        var mode = Read("wwwroot", "js", "window-mode.js");
        Assert.Contains("if (e.source !== window.parent || e.origin !== location.origin ", mode, StringComparison.Ordinal);
        Assert.Contains("window.parent.postMessage({ type: 'mat-app-menu', version: 1, menus: amState(menus) }, location.origin);", mode, StringComparison.Ordinal);
        Assert.Contains("if (!menus || !AM_COMMAND.test(command) || !amHas(amState(menus), command)) { return; }", mode, StringComparison.Ordinal);
        Assert.Contains("var AM_COMMAND = /" + AppMenus.CommandPattern + "/;", mode, StringComparison.Ordinal);
    }

    [Fact]
    public void The_window_of_an_installed_app_allows_passkeys_also_after_the_way_to_MatIdentity()
    {
        // "*": the app redirects to MatIdentity in the same frame; without it the permission is only for the origin of src
        var open = Read("Pages", "Apps", "Open.cshtml");
        Assert.Contains("publickey-credentials-get *; publickey-credentials-create *\"", open, StringComparison.Ordinal);
    }

    [Fact]
    public void In_the_classic_view_an_app_opens_in_a_tab_of_its_own_never_in_a_frame_beside_the_menu()
    {
        Assert.Contains("ViewData[\"AppAddress\"] = Model.OpenUrl;", Read("Pages", "Apps", "Open.cshtml"), StringComparison.Ordinal);
        Assert.Contains("data-app-address=\"@(ViewData[\"AppAddress\"] as string)\"", Read("Pages", "Shared", "_Layout.cshtml"), StringComparison.Ordinal);

        var mode = Read("wwwroot", "js", "window-mode.js");
        Assert.Contains("if (!inWindow) { classicApps(); return; }", mode, StringComparison.Ordinal);
        Assert.Contains("window.location.replace(address);", mode, StringComparison.Ordinal);
        Assert.Contains("a.target = '_blank';", mode, StringComparison.Ordinal);
    }

    [Fact]
    public void The_window_of_an_installed_app_passes_its_menus_on_from_the_app_and_only_from_it()
    {
        // Pages/Apps/Open frames the app itself: that page relays, the home screen sees only its own origin
        var open = Read("Pages", "Apps", "Open.cshtml");
        Assert.Contains("data-app-menu-relay data-app-origin=\"@appOrigin\" data-app-window=\"/Apps/Open?id=@app.Id\"", open, StringComparison.Ordinal);
        Assert.Contains("openUri.GetLeftPart(UriPartial.Authority)", open, StringComparison.Ordinal);

        var mode = Read("wwwroot", "js", "window-mode.js");
        // the hello goes to the app's origin only; its menus are taken only from its frame and that origin
        Assert.Contains("f.contentWindow.postMessage({ type: 'mat-shell-hello', version: 1 }, origin);", mode, StringComparison.Ordinal);
        Assert.Contains("e.data.type === 'mat-app-menu' && e.source === relay.frame.contentWindow && e.origin === relay.origin", mode, StringComparison.Ordinal);
        // a link of the app becomes the window of the app at that path (ShellRules.WindowOf), never an address of its own
        Assert.Contains("return relay.base + '&path=' + encodeURIComponent(href);", mode, StringComparison.Ordinal);
        Assert.Contains("if (typeof href !== 'string' || href.charAt(0) !== '/' || href.charAt(1) === '/' || /[\\u0000-\\u001F\\u007F\\\\]/.test(href)) { return null; }", mode, StringComparison.Ordinal);
        Assert.Equal("/Apps/Open?id=9&path=%2Fdrive%2Frecent", ShellRules.WindowOf(new MatOS.Core.Entities.InstalledApp { Id = 9 }, "/drive/recent"));
        // a command comes only from the home screen of this origin and goes only to the app's origin
        Assert.Contains("e.data.type === 'mat-app-command' && e.source === window.parent && e.origin === location.origin", mode, StringComparison.Ordinal);
        Assert.Contains("relay.frame.contentWindow.postMessage({ type: 'mat-app-command', version: 1, command: e.data.command }, relay.origin);", mode, StringComparison.Ordinal);
        Assert.Contains("ownPath(base) !== base", mode, StringComparison.Ordinal);
    }

    [Fact]
    public void The_settings_have_their_menus_with_a_check_on_the_part_that_is_shown()
    {
        var menus = AppMenus.Clean(SettingsMenu.For("address", Menu("Node", AppMenuItem.Link("Add a node…", "/Settings/NodeAdd"))));
        Assert.Equal(["Settings", "Node", "View", "Help"], menus.Select(m => m.Label));
        Assert.Equal("About MatOS", menus[0].Items[0].Label);
        var view = menus[2].Items;
        Assert.Equal([true], view.Where(i => i.Checked == true).Select(i => i.Href == "/Settings/Address"));
        Assert.All(view, i => Assert.NotNull(i.Checked));

        // on Updates the check is the page's own button; elsewhere it leads there
        Assert.Equal("check-updates", SettingsMenu.For("updates")[0].Items[2].Command);
        Assert.Equal("/Settings/Updates", SettingsMenu.For("general")[0].Items[2].Href);
        Assert.Contains("data-app-command=\"check-updates\"", Read("Pages", "Settings", "Updates.cshtml"), StringComparison.Ordinal);
        Assert.Contains("data-app-command=\"save\" data-app-command-when=\"changed\"", Read("Pages", "Settings", "Index.cshtml"), StringComparison.Ordinal);
        var tabs = Read("Pages", "Settings", "_SettingsTabs.cshtml");
        Assert.Contains("SettingsMenu.For(Model, ViewData[\"AppMenu\"] as MatOS.Core.Integrations.AppMenu, Ui.App.Name)", tabs, StringComparison.Ordinal);
        Assert.Contains("<app-menu model=\"menus\" />", tabs, StringComparison.Ordinal);
    }
}
