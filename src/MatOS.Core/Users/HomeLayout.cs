using System.Text.Json;
using System.Text.RegularExpressions;

namespace MatOS.Core.Users;

/// <summary>
/// How a person arranged their home screen (<c>User.HomeLayout</c>, JSON): the pages with the keys of what is on them in order, what they took off the screen,
/// the size they chose for a widget, the apps they keep in the dock (<see cref="Dock"/>) and the folders they made (<see cref="Folders"/>). A key names one thing of
/// the home screen (<c>w:today</c>, <c>a:matdrive</c>, <c>a:matdrive/files</c>, <c>w:matdrive/storage</c>, <c>s:jobs</c>, <c>f:system</c>, a folder of the
/// person's <c>f:&lt;id&gt;</c>); the home screen makes them, this class only keeps their order. What a layout does not know (an app installed since) joins the
/// end of the first page, unless it starts off the screen (the drawer All apps has it: <see cref="Arrange"/>); what is gone from the screen (an app removed) drops out of it. A layout of before the dock and the folders reads as one without them.
/// </summary>
public sealed partial record HomeLayout(IReadOnlyList<IReadOnlyList<string>> Pages, IReadOnlyList<string> Hidden, IReadOnlyDictionary<string, string> Sizes)
{
    /// <summary>The most pages a home screen can have.</summary>
    public const int MaxPages = 20;

    /// <summary>The most keys of a layout, all pages, the hidden ones and the apps in folders together.</summary>
    public const int MaxKeys = 400;

    /// <summary>The most apps in the dock.</summary>
    public const int MaxDock = 24;

    /// <summary>The most folders of the person's.</summary>
    public const int MaxFolders = 60;

    /// <summary>The longest name of a folder.</summary>
    public const int MaxFolderName = 40;

    /// <summary>The key of the folder of the system (the engines): the home screen's own, never one of the person's.</summary>
    public const string SystemFolder = "f:system";

    /// <summary>The sizes of a widget: two cells (<c>small</c>), two by two (<c>medium</c>), four by two (<c>wide</c>), as the contract names them.</summary>
    public static readonly IReadOnlyList<string> SizeNames = ["small", "medium", "wide"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The layout of a person who never arranged anything: the home screen as it comes (<see cref="OrDefault"/>).</summary>
    public static HomeLayout Empty { get; } = new([], [], new Dictionary<string, string>());

    /// <summary>
    /// The apps in the dock, in order (their keys, <c>a:</c> or <c>s:</c>), or <c>null</c> for the dock as it comes (<see cref="DockOr"/>). An empty list is a dock
    /// the person emptied.
    /// </summary>
    public IReadOnlyList<string>? Dock { get; init; }

    /// <summary>The folders the person made: each is a thing of a page (its key on a page or off the screen) with the apps in it, in order.</summary>
    public IReadOnlyList<HomeFolder> Folders { get; init; } = [];

    /// <summary>The numbers of columns a page of the home screen has (css/os.css: a large screen, in between, a phone): the cells are kept for each.</summary>
    public static readonly IReadOnlyList<int> GridColumns = [8, 6, 4];

    /// <summary>How far down a page may reach (rows over all its screens): js/home-grid.js has the same.</summary>
    public const int MaxRows = 400;

    /// <summary>
    /// Where the person put each thing (free positioning, js/home-grid.js): per number of columns (<see cref="GridColumns"/>), the cell of a key on its page
    /// (column and row from 0, the row over all the screens of the page). A thing without a cell flows (a page never arranged, a new app: the first free cell).
    /// A phone and a large screen each keep their own; none at all is the home screen of before, which flows as it did.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyDictionary<string, GridCell>> Cells { get; init; } = new Dictionary<int, IReadOnlyDictionary<string, GridCell>>();

    public bool IsEmpty => Pages.Count == 0 && Hidden.Count == 0 && Sizes.Count == 0 && Dock is null && Folders.Count == 0 && Cells.Count == 0;

    /// <summary>A key of the home screen: letters, digits and <c>:/._-</c>, starting with a letter or digit, at most 160 characters.</summary>
    public static bool IsKey(string? key) => key is not null && KeyPattern().IsMatch(key);

    /// <summary>A key of an app (an app, one of its launchers, a part of MatOS): what can be in the dock or in a folder. Never a widget or a folder.</summary>
    public static bool IsAppKey(string? key) => IsKey(key) && (key!.StartsWith("a:", StringComparison.Ordinal) || key.StartsWith("s:", StringComparison.Ordinal));

    /// <summary>A key of a folder of the person's: <c>f:</c> and a name of its own, never the folder of the system.</summary>
    public static bool IsFolderKey(string? key) => IsKey(key) && key!.StartsWith("f:", StringComparison.Ordinal) && key.Length > 2 && key != SystemFolder;

    /// <summary>A key of a widget of an app (<c>w:&lt;slug&gt;/&lt;widget&gt;</c>), taken apart; false for any other key (<c>w:today</c>, an app, a folder).</summary>
    public static bool TryAppWidget(string? key, out string slug, out string widget)
    {
        slug = widget = string.Empty;
        if (!IsKey(key) || !key!.StartsWith("w:", StringComparison.Ordinal))
        {
            return false;
        }

        var slash = key.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 2 || slash == key.Length - 1 || key.IndexOf('/', slash + 1) >= 0)
        {
            return false;
        }

        slug = key[2..slash];
        widget = key[(slash + 1)..];
        return true;
    }

    /// <summary>
    /// A name for a widget whose app said nothing yet (it keeps its place while the app is stopped): its id in words, <c>todayTasks</c> as "Today tasks",
    /// <c>disk-usage</c> as "Disk usage".
    /// </summary>
    public static string WidgetName(string id)
    {
        var words = WordPattern().Matches(id).Select(m => m.Value.ToLowerInvariant()).ToList();
        if (words.Count == 0)
        {
            return id;
        }

        var text = string.Join(' ', words);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    [GeneratedRegex(@"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|[0-9]+")]
    private static partial Regex WordPattern();

    /// <summary>The name of a folder as it is kept: trimmed, 1 to <see cref="MaxFolderName"/> characters, no control character; <c>null</c> when it is none.</summary>
    public static string? FolderName(string? name)
    {
        var clean = name?.Trim();
        return string.IsNullOrEmpty(clean) || clean.Length > MaxFolderName || clean.Any(char.IsControl) ? null : clean;
    }

    /// <summary>
    /// The layout as stored, or <see cref="Empty"/> when there is none or it cannot be read (an old or damaged value never breaks the home screen).
    /// </summary>
    public static HomeLayout Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty;
        }

        try
        {
            return From(JsonSerializer.Deserialize<Stored>(json, Json)) ?? Empty;
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    /// <summary>
    /// A layout sent by the home screen, checked: <c>null</c> when it is not one (too many pages, keys, apps in the dock or folders, a key that is no key, an unknown
    /// size, a widget or a folder in the dock or in a folder, a folder without a name). A key twice counts where it is first: in a folder, then off the screen, then on
    /// a page.
    /// </summary>
    public static HomeLayout? From(Stored? stored)
    {
        if (stored is null)
        {
            return null;
        }

        var pages = stored.Pages ?? [];
        var hidden = stored.Hidden ?? [];
        var sizes = stored.Sizes ?? new Dictionary<string, string>();
        var folders = stored.Folders ?? [];
        var inFolders = folders.Sum(f => f?.Items?.Count ?? 0);
        if (pages.Count > MaxPages || pages.Sum(p => p?.Count ?? 0) + hidden.Count + inFolders > MaxKeys || sizes.Count > MaxKeys
            || stored.Dock is { Count: > MaxDock } || folders.Count > MaxFolders)
        {
            return null;
        }

        if (pages.Any(p => p is null || p.Any(k => !IsKey(k))) || hidden.Any(k => !IsKey(k)) || sizes.Any(s => !IsKey(s.Key) || !SizeNames.Contains(s.Value))
            || stored.Dock?.Any(k => !IsAppKey(k)) == true
            || folders.Any(f => f is null || !IsFolderKey(f.Key) || FolderName(f.Name) is null || f.Items?.Any(k => !IsAppKey(k)) == true))
        {
            return null;
        }

        if (CellsFrom(stored.Cells) is not { } cells)
        {
            return null;
        }

        // What is in a folder is there and nowhere else; a folder twice is the first.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var seenFolders = new HashSet<string>(StringComparer.Ordinal);
        var cleanFolders = folders
            .Where(f => seenFolders.Add(f!.Key!))
            .Select(f => new HomeFolder(f!.Key!, FolderName(f.Name)!, (f.Items ?? []).Where(seen.Add).ToList()))
            .ToList();
        var cleanHidden = hidden.Where(seen.Add).ToList();
        var cleanPages = pages.Select(p => (IReadOnlyList<string>)p!.Where(seen.Add).ToList()).ToList();
        return new HomeLayout(cleanPages, cleanHidden, new Dictionary<string, string>(sizes, StringComparer.Ordinal))
        {
            Dock = stored.Dock?.Distinct(StringComparer.Ordinal).ToList(),
            Folders = cleanFolders,
            Cells = cells,
        };
    }

    /// <summary>
    /// The cells as sent, checked: <c>null</c> when they are not cells (a number of columns the home screen does not have, a key that is no key, a cell outside the
    /// columns or below <see cref="MaxRows"/>, more than <see cref="MaxKeys"/> for one number of columns). None is an empty map.
    /// </summary>
    private static Dictionary<int, IReadOnlyDictionary<string, GridCell>>? CellsFrom(Dictionary<string, Dictionary<string, int[]?>?>? stored)
    {
        var cells = new Dictionary<int, IReadOnlyDictionary<string, GridCell>>();
        foreach (var (name, byKey) in stored ?? [])
        {
            if (!int.TryParse(name, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var cols) || !GridColumns.Contains(cols)
                || byKey is null || byKey.Count > MaxKeys)
            {
                return null;
            }

            var clean = new Dictionary<string, GridCell>(StringComparer.Ordinal);
            foreach (var (key, cell) in byKey)
            {
                if (!IsKey(key) || cell is not [var c, var r] || c < 0 || c >= cols || r < 0 || r >= MaxRows)
                {
                    return null;
                }

                clean[key] = new GridCell(c, r);
            }

            cells[cols] = clean;
        }

        return cells;
    }

    public string ToJson() => JsonSerializer.Serialize(new Stored
    {
        Pages = Pages.Select(p => (List<string>?)p.ToList()).ToList(),
        Hidden = Hidden.ToList(),
        Sizes = new Dictionary<string, string>(Sizes, StringComparer.Ordinal),
        Dock = Dock?.ToList(),
        Folders = Folders.Count == 0 ? null : Folders.Select(f => (StoredFolder?)new StoredFolder { Key = f.Key, Name = f.Name, Items = f.Items.ToList() }).ToList(),
        Cells = Cells.Count == 0 ? null : CellsJson(),
    }, Json);

    /// <summary>The cells as the home screen reads them (<c>data-os-cells</c>): <c>{"8": {"a:matdo": [2, 0]}}</c>.</summary>
    public Dictionary<string, Dictionary<string, int[]?>?> CellsJson() => Cells.ToDictionary(
        c => c.Key.ToString(System.Globalization.CultureInfo.InvariantCulture),
        c => (Dictionary<string, int[]?>?)c.Value.ToDictionary(k => k.Key, k => (int[]?)[k.Value.C, k.Value.R], StringComparer.Ordinal));

    /// <summary>
    /// The things of the home screen now (<paramref name="keys"/>, in their own order) arranged as the person left them: the person's folders with the apps in them
    /// that are still there (an app in a folder is on no page), their pages without what is no longer there and without empty pages, what is new at the end of the
    /// first page, and what they took off the screen. A folder stays when its apps are gone (the person deletes it). Always at least one page.
    /// </summary>
    /// <param name="keys">Everything there is, in the order of the home screen as it comes.</param>
    /// <param name="offScreen">
    /// What starts off the screen (the parts of MatOS of the dock, the engines): while the person never put it anywhere it is in <see cref="ArrangedHome.Spare"/>,
    /// in the drawer All apps, instead of joining the first page. Once placed (a page, a folder, taken off the screen) it is the person's like anything else.
    /// </param>
    public ArrangedHome Arrange(IReadOnlyList<string> keys, IReadOnlyCollection<string>? offScreen = null)
    {
        var present = new HashSet<string>(keys, StringComparer.Ordinal);
        var placed = new HashSet<string>(StringComparer.Ordinal);
        var folders = Folders
            .Where(f => !present.Contains(f.Key))
            .Select(f => f with { Items = f.Items.Where(k => present.Contains(k) && placed.Add(k)).ToList() })
            .ToList();
        present.UnionWith(folders.Select(f => f.Key));

        var hidden = Hidden.Where(k => present.Contains(k) && placed.Add(k)).ToList();
        var pages = Pages
            .Select(p => p.Where(k => present.Contains(k) && placed.Add(k)).ToList())
            .Where(p => p.Count > 0)
            .ToList();

        var added = keys.Concat(folders.Select(f => f.Key)).Where(placed.Add).ToList();
        var spare = offScreen is null ? [] : added.Where(offScreen.Contains).ToList();
        added.RemoveAll(spare.Contains);
        if (pages.Count == 0)
        {
            pages.Add(added);
        }
        else
        {
            pages[0].AddRange(added);
        }

        return new ArrangedHome(pages.Select(p => (IReadOnlyList<string>)p).ToList(), hidden) { Folders = folders, Spare = spare };
    }

    /// <summary>
    /// The dock: the person's apps that are still there (<paramref name="dockable"/>), in their order, or the dock as it comes (<paramref name="asItComes"/>) when they
    /// never changed it.
    /// </summary>
    public IReadOnlyList<string> DockOr(IReadOnlyList<string> asItComes, IReadOnlyCollection<string> dockable)
        => (Dock ?? asItComes).Where(dockable.Contains).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>
    /// A dock that keeps <paramref name="key"/> (MatOS itself, which cannot leave the home screen): as it is when the key is there or on a page or in a folder
    /// (<paramref name="placed"/>), else with the key first (a dock the person arranged before it existed gets it too).
    /// </summary>
    public static IReadOnlyList<string> Keeping(IReadOnlyList<string> dock, string key, bool placed)
        => placed || dock.Contains(key, StringComparer.Ordinal) ? dock : [key, .. dock];

    /// <summary>
    /// The layout as it is, or, for a person who never placed anything (no pages), the home screen as it comes: <paramref name="pages"/>, with the sizes, the dock,
    /// the folders and what they took off the screen kept. The person's own arrangement is never replaced.
    /// </summary>
    public HomeLayout OrDefault(IReadOnlyList<IReadOnlyList<string>> pages) => Pages.Count > 0 ? this : this with { Pages = pages };

    /// <summary>The size of a widget: the one the person chose when the widget offers it, else its own.</summary>
    public string SizeOf(string key, IReadOnlyCollection<string> offered, string fallback)
        => Sizes.TryGetValue(key, out var size) && offered.Contains(size) ? size : fallback;

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9:/._-]{0,159}$")]
    private static partial Regex KeyPattern();

    /// <summary>
    /// The JSON of a layout: <c>{"pages": [["w:today", "a:matdo", "f:k3x9"], [...]], "hidden": ["w:docker"], "sizes": {"w:today": "wide"}, "dock": ["s:store", "a:matdo"],
    /// "folders": [{"key": "f:k3x9", "name": "Work", "items": ["a:matdrive", "a:matboard"]}]}</c>; <c>dock</c> null or missing is the dock as it comes.
    /// </summary>
    public sealed class Stored
    {
        public List<List<string>?>? Pages { get; set; }

        public List<string>? Hidden { get; set; }

        public Dictionary<string, string>? Sizes { get; set; }

        public List<string>? Dock { get; set; }

        public List<StoredFolder?>? Folders { get; set; }

        /// <summary>The cells per number of columns: <c>{"8": {"a:matdo": [2, 0]}, "4": {...}}</c>; missing is none (a layout of before free positioning).</summary>
        public Dictionary<string, Dictionary<string, int[]?>?>? Cells { get; set; }
    }

    /// <summary>A folder in the JSON of a layout.</summary>
    public sealed class StoredFolder
    {
        public string? Key { get; set; }

        public string? Name { get; set; }

        public List<string>? Items { get; set; }
    }
}

/// <summary>A cell of a page of the home screen: its column and its row from 0 (the row over all the screens of the page).</summary>
public readonly record struct GridCell(int C, int R);

/// <summary>A folder the person made on the home screen: its key (<c>f:&lt;id&gt;</c>, its place on a page), its name and the keys of the apps in it, in order.</summary>
public sealed record HomeFolder(string Key, string Name, IReadOnlyList<string> Items);

/// <summary>
/// The home screen as the person arranged it: the keys of each page in order, the keys they took off the screen, their folders with what is in them, and what
/// waits off the screen because it starts there (<see cref="Spare"/>).
/// </summary>
public sealed record ArrangedHome(IReadOnlyList<IReadOnlyList<string>> Pages, IReadOnlyList<string> Hidden)
{
    public IReadOnlyList<HomeFolder> Folders { get; init; } = [];

    /// <summary>What starts off the screen and the person never placed (in the order of the keys): only in the drawer All apps (and the dock, if it is kept there).</summary>
    public IReadOnlyList<string> Spare { get; init; } = [];
}
