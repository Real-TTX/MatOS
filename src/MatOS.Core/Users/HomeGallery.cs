namespace MatOS.Core.Users;

/// <summary>
/// One widget the gallery of the home screen offers (docs/ARCHITECTURE.md "The home screen", "The widget gallery"): its key, its name, a line on what it shows, the group
/// it belongs to (MatOS, or the app it comes from), the sizes it offers and its own size.
/// </summary>
/// <param name="AppId">The app it comes from (its icon heads the group), or null for one of MatOS.</param>
public sealed record GalleryWidget(string Key, string Name, string Text, string Group, IReadOnlyList<string> Sizes, string DefaultSize, long? AppId = null);

/// <summary>The widgets of one source in the gallery: MatOS, or one app.</summary>
public sealed record GalleryGroup(string Name, long? AppId, IReadOnlyList<GalleryWidget> Widgets);

/// <summary>
/// The gallery of the widgets: every widget the home screen has, on it or not, grouped like the widget gallery of a phone: the ones of MatOS first, then one group per
/// app by its name; inside a group in the order of the home screen. Removing a widget puts it back here, never away.
/// </summary>
public static class HomeGallery
{
    /// <summary>The name of the group of MatOS's own widgets.</summary>
    public const string System = "MatOS";

    public static IReadOnlyList<GalleryGroup> Groups(IEnumerable<GalleryWidget> widgets)
        => widgets
            .Where(w => HomeLayout.IsKey(w.Key) && w.Key.StartsWith("w:", StringComparison.Ordinal))
            .GroupBy(w => w.Group, StringComparer.Ordinal)
            .OrderBy(g => g.Key == System ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new GalleryGroup(g.Key, g.First().AppId, g.DistinctBy(w => w.Key).ToList()))
            .ToList();
}
