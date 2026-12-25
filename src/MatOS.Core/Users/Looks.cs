using MatOS.Core.Entities;

namespace MatOS.Core.Users;

/// <summary>A look of MatOS: how its home screen, its windows and its own pages are drawn. <see cref="Id"/> is what the account keeps and the pages name in <c>data-os-look</c>.</summary>
/// <param name="Id">Stable key (lower case), kept on the account.</param>
/// <param name="Name">What the picker shows.</param>
/// <param name="Description">One line under the name.</param>
/// <param name="Wallpaper">The wallpaper the look comes with (an id of <see cref="Wallpapers.All"/>).</param>
public sealed record Look(string Id, string Name, string Description, string Wallpaper);

/// <summary>
/// The looks a person can choose for MatOS. The light and dark theme is a separate choice, and every look has both. A look is a stylesheet of its own on top of the
/// one of MatOS (docs/ARCHITECTURE.md "The looks"); the pages of the installed apps keep their own look.
/// </summary>
public static class Looks
{
    /// <summary>The look of MatOS itself.</summary>
    public const string Default = "matos";

    /// <summary>Grey windows with bevelled edges, a taskbar with a Start button at the bottom, like the desktops of the nineties.</summary>
    public const string Retro = "retro";

    /// <summary>Rounded windows on a quiet surface, a taskbar with its icons in the middle and a Start menu, like the desktops of today.</summary>
    public const string Modern = "modern";

    public static IReadOnlyList<Look> All { get; } =
    [
        new(Default, "MatOS", "Glass, a bar on top and a dock", Wallpapers.Default),
        new(Modern, "Modern", "Rounded windows, a centred taskbar and a Start menu", Wallpapers.Silk),
        new(Retro, "Retro", "Grey windows, a taskbar and a Start button", Wallpapers.Teal),
    ];

    public static bool IsKnown(string? id) => id is not null && All.Any(l => l.Id == id);

    /// <summary>The look of an account; an unknown or empty value is the default.</summary>
    public static string Normalize(string? id) => IsKnown(id) ? id! : Default;

    /// <summary>The wallpaper a person sees: the look of MatOS has the one of the account, every other look keeps its own and starts with the one it comes with.</summary>
    public static string WallpaperOf(User user)
    {
        var look = All.First(l => l.Id == Normalize(user.Look));
        return look.Id == Default
            ? Wallpapers.Normalize(user.Wallpaper)
            : Wallpapers.IsKnown(user.LookWallpaper) ? user.LookWallpaper! : look.Wallpaper;
    }
}
