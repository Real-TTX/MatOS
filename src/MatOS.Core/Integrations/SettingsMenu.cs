namespace MatOS.Core.Integrations;

/// <summary>
/// The menus of the settings in the status bar of the home screen (docs/ARCHITECTURE.md "The home screen", the menus of the window in front): Settings (the app's own:
/// about, the updates, the engines, the wizard), the menu of the page if it has one, View (the parts of the settings, a check on the one shown) and Help.
/// Pages/Settings/_SettingsTabs.cshtml draws them for every page of the settings; a page names its own menu in <c>ViewData["AppMenu"]</c>.
/// </summary>
public static class SettingsMenu
{
    /// <summary>The parts of the settings: the key <c>_SettingsTabs</c> is given, the label, the address.</summary>
    public static readonly IReadOnlyList<(string Key, string Label, string Href)> Parts =
    [
        ("general", "General", "/Settings"),
        ("address", "Address", "/Settings/Address"),
        ("engines", "Engines", "/Settings/Engines"),
        ("nodes", "Nodes", "/Settings/Nodes"),
        ("networks", "Networks", "/Settings/Networks"),
        ("store", "Store", "/Settings/Store"),
        ("updates", "Updates", "/Settings/Updates"),
        ("system", "System", "/Settings/System"),
        ("logs", "Logs", "/Settings/Logs"),
    ];

    public static IReadOnlyList<AppMenu> For(string current, AppMenu? page = null, string appName = "MatOS")
    {
        // On Updates the check is the button of the page (a command: data-app-command="check-updates"); elsewhere the item leads there.
        var check = current == "updates" ? AppMenuItem.Run("Check for updates", "check-updates") : AppMenuItem.Link("Check for updates…", "/Settings/Updates");
        var menus = new List<AppMenu>
        {
            new("Settings",
            [
                AppMenuItem.Link($"About {appName}", "/Settings/System"),
                AppMenuItem.Line,
                check,
                AppMenuItem.Link("Engines", "/Settings/Engines"),
                AppMenuItem.Line,
                AppMenuItem.Link("Setup assistant", Setup.SetupFlow.ResumePage),
            ]),
        };
        if (page is not null)
        {
            menus.Add(page);
        }

        menus.Add(new AppMenu("View", [.. Parts.Select(p => AppMenuItem.Link(p.Label, p.Href, p.Key == current))]));
        menus.Add(new AppMenu("Help",
        [
            AppMenuItem.Link("Getting started", "/Start"),
            AppMenuItem.Link("Activity", "/Jobs"),
            AppMenuItem.Link("Task Manager", "/Tasks"),
        ]));
        return menus;
    }
}
