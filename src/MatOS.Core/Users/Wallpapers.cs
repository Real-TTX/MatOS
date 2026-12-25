namespace MatOS.Core.Users;

/// <summary>A picture behind the home screen. <see cref="Id"/> is what the account keeps and what the page names in <c>data-wallpaper</c>.</summary>
/// <param name="Id">Stable key (lower case), kept on the account.</param>
/// <param name="Name">What the picker shows.</param>
/// <param name="Description">One line under the name.</param>
/// <param name="Dark">A dark picture: in the light theme the home screen lays a lighter veil over it, so dark text stays readable.</param>
/// <param name="Group">The group of the picker it stands in (one of <see cref="Wallpapers.Groups"/>).</param>
public sealed record Wallpaper(string Id, string Name, string Description, bool Dark, string Group);

/// <summary>The wallpapers of the home screen. The pictures are drawn by <c>scripts/wallpapers</c> and live in <c>wwwroot/img/wallpapers</c>.</summary>
public static class Wallpapers
{
    /// <summary>The default: the planet of the logo, in a light and a dark version that follow the theme.</summary>
    public const string Default = "orbit";

    /// <summary>No picture: the plain background of the theme.</summary>
    public const string None = "none";

    /// <summary>One colour, drawn by the stylesheet: the desktop the look Retro comes with.</summary>
    public const string Teal = "teal";

    /// <summary>Sheets of silk, in a light and a dark version that follow the theme: the picture the look Modern comes with.</summary>
    public const string Silk = "silk";

    /// <summary>Whether the wallpaper is a picture in <c>wwwroot/img/wallpapers</c>, not a colour of the stylesheet.</summary>
    public static bool IsPicture(string id) => id is not (None or Teal);

    /// <summary>The pictures of a wallpaper (their names in <c>wwwroot/img/wallpapers</c>): one, a light and a dark one for those that follow the theme, or none.</summary>
    public static IReadOnlyList<string> Pictures(string id) => id is Default or Silk ? [$"{id}-light", $"{id}-dark"] : IsPicture(id) ? [id] : [];

    /// <summary>The picture the picker shows (its <c>-thumb</c>): the dark Orbit, the light Silk.</summary>
    public static string PictureOf(string id) => id == Default ? $"{id}-dark" : Pictures(id)[0];

    /// <summary>The groups of the picker, in their order: the default and no picture first.</summary>
    public static IReadOnlyList<string> Groups { get; } = ["MatOS", "Nature", "City and cyberpunk", "Cars", "Abstract", "Space"];

    public static IReadOnlyList<Wallpaper> All { get; } =
    [
        new(Default, "Orbit", "The planet of the logo, light or dark with the theme", Dark: false, "MatOS"),
        new(None, "None", "The plain background of the theme", Dark: false, "MatOS"),
        new(Silk, "Silk", "Sheets of silk in the light, light or dark with the theme", Dark: false, "MatOS"),
        new(Teal, "Teal", "One colour, like the desktops of the nineties", Dark: true, "MatOS"),
        new("jungle", "Jungle", "A river through the rainforest, from above", Dark: true, "Nature"),
        new("lagoon", "Lagoon", "An island with a reef, from above", Dark: true, "Nature"),
        new("mountains", "Mountains", "Snowy peaks above the clouds at sunrise", Dark: true, "Nature"),
        new("dawn", "Dawn", "Ridges and forest in the morning mist", Dark: true, "Nature"),
        new("coast", "Coast", "The sea at sunset, a beach in front", Dark: true, "Nature"),
        new("dunes", "Dunes", "Dunes to the horizon in the low sun", Dark: false, "Nature"),
        new("forest", "Forest", "Pines in the fog, the sun behind them", Dark: false, "Nature"),
        new("lake", "Lake", "Snowy peaks mirrored in a calm lake", Dark: true, "Nature"),
        new("blossom", "Blossom", "Cherry blossoms over misty hills", Dark: false, "Nature"),
        new("ocean", "Ocean", "Sunlight falling through the surface of the sea", Dark: true, "Nature"),
        new("aurora", "Aurora", "Northern lights over a frozen lake", Dark: true, "Nature"),
        new("city", "City", "A skyline at night over the river", Dark: true, "City and cyberpunk"),
        new("neon", "Neon", "A street of signs in the rain", Dark: true, "City and cyberpunk"),
        new("alley", "Alley", "A night alley full of glowing signs", Dark: true, "City and cyberpunk"),
        new("synthwave", "Synthwave", "A striped sun over a glowing grid", Dark: true, "City and cyberpunk"),
        new("roadster", "Roadster", "A sports car on the coast road at dusk", Dark: true, "Cars"),
        new("trails", "Trails", "A highway at night, its lights drawn long", Dark: true, "Cars"),
        new("retro", "Wedge", "A wedge coupe under neon", Dark: true, "Cars"),
        new("glass", "Glass", "Frosted panes over soft colour", Dark: false, "Abstract"),
        new("mesh", "Mesh", "A gradient of bright colours, gently bent", Dark: true, "Abstract"),
        new("chrome", "Chrome", "Twisting ribbons of liquid metal", Dark: true, "Abstract"),
        new("lowpoly", "Low poly", "Mountains at dusk, cut into facets", Dark: true, "Abstract"),
        new("blocks", "Blocks", "A tiny isometric world of islands", Dark: false, "Abstract"),
        new("marble", "Marble", "Poured paint with veins of gold", Dark: false, "Abstract"),
        new("earth", "Earth", "The Earth from orbit", Dark: true, "Space"),
        new("planet", "Planet", "A ringed giant rising over a moon", Dark: true, "Space"),
        new("nebula", "Nebula", "A cloud of gas and stars", Dark: true, "Space"),
    ];

    public static bool IsKnown(string? id) => id is not null && All.Any(w => w.Id == id);

    /// <summary>The wallpaper of an account; an unknown or empty value is the default.</summary>
    public static string Normalize(string? id) => IsKnown(id) ? id! : Default;
}
