namespace MatOS.Web.Support;

/// <summary>A part of MatOS shown as an app on the home screen: the store, the backups, the settings ... It opens in the window of the home screen.</summary>
/// <param name="Name">The name under the icon (and the tooltip in the dock).</param>
/// <param name="Href">The page it opens in the window.</param>
/// <param name="Icon">An icon of the toolkit's sprite.</param>
/// <param name="Look">The colour of its icon: one of the <c>os-ico--*</c> classes of <c>os.css</c>.</param>
/// <param name="Count">A number on the corner of the icon (running tasks), or <c>null</c>.</param>
/// <param name="CountLabel">What the number means, for a screen reader.</param>
/// <param name="Id">Its key on the home screen and in the dock when <paramref name="Href"/> changes with its state (Settings leads to Updates while one waits).</param>
public sealed record SystemApp(string Name, string Href, string Icon, string Look, int? Count = null, string? CountLabel = null, string? Id = null)
{
    /// <summary>Its key in the person's layout (<c>s:jobs</c>, <c>s:settings</c>, <c>s:account-profile</c>): stable, whatever it opens now.</summary>
    public string Key => Id ?? "s:" + Href.Trim('/').Replace('/', '-').ToLowerInvariant();
}

/// <summary>Which parts of MatOS the home screen shows as apps, for an administrator and for a user (the menus of <see cref="Navigation"/> as icons).</summary>
public static class Launcher
{
    /// <summary>
    /// The key of MatOS itself on the home screen: the planet. On a phone, where the home screen has no status bar (the phone shows its own clock), it opens
    /// everything the status bar has on a larger screen (the panel MatOS, <c>os-center</c> in <c>_Launcher</c>: the menu of MatOS, the settings, the account,
    /// the notifications, what runs, the theme). It cannot leave the home screen: no minus, no "Remove", never out of the dock unless it is on a page. On a
    /// larger screen the status bar does this, and it is not shown (<c>css/os.css</c>).
    /// </summary>
    public const string MatOSKey = "s:matos";

    /// <summary>MatOS itself as an app (<see cref="MatOSKey"/>): first in the dock as it comes, for everyone.</summary>
    public static SystemApp MatOS { get; } = new(Ui.App.Name, "/", "home", "os-ico--matos", Id: MatOSKey);

    /// <summary>
    /// The dock as it is drawn: the person's (or as it comes), with MatOS first when it is neither there nor on a page (<paramref name="placed"/>), so it can
    /// never be gone from the home screen (a dock the person arranged before it existed gets it too).
    /// </summary>
    public static IReadOnlyList<string> KeepMatOS(IReadOnlyList<string> dock, bool placed) => global::MatOS.Core.Users.HomeLayout.Keeping(dock, MatOSKey, placed);

    /// <summary>The dock at the bottom as it comes: MatOS itself, then what is used most. The person changes it (<c>HomeLayout.Dock</c>).</summary>
    /// <param name="updateNotice">What waits in Settings, Updates (a newer MatOS, security updates of this computer), or null: a mark on Settings (an administrator's) that leads there.</param>
    public static IReadOnlyList<SystemApp> Dock(bool isAdmin, string? updateNotice = null) => isAdmin
        ?
        [
            MatOS,
            new("Store", "/Store", "store", "os-ico--store"),
            new("Apps", "/Apps", "apps", "os-ico--apps"),
            new("Backups", "/Backups", "save", "os-ico--backups"),
            updateNotice is not null
                ? new("Settings", "/Settings/Updates", "settings", "os-ico--settings", 1, updateNotice, "s:settings")
                : new("Settings", "/Settings", "settings", "os-ico--settings"),
        ]
        :
        [
            MatOS,
            new("Apps", "/Apps", "apps", "os-ico--apps"),
            new("Account", "/Account/Profile", "user", "os-ico--account"),
        ];

    /// <summary>The others, as icons on the screen after the installed apps.</summary>
    public static IReadOnlyList<SystemApp> OnScreen(bool isAdmin, int activeJobs) => isAdmin
        ?
        [
            new("Activity", "/Jobs", "activity", "os-ico--activity", activeJobs > 0 ? activeJobs : null, activeJobs == 1 ? "task running" : "tasks running"),
            new("Task Manager", "/Tasks", "bar-chart", "os-ico--tasks"),
            new("Files", "/Files", "folder-open", "os-ico--files"),
            new("Volumes", "/Volumes", "hard-drive", "os-ico--volumes"),
            new("App Builder", "/Builder", "sparkles", "os-ico--builder"),
            new("People", "/People", "users", "os-ico--users"),
        ]
        : [];
}
