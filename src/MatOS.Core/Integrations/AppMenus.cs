using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace MatOS.Core.Integrations;

/// <summary>One menu of a page in a window, shown in the status bar of the home screen while that window is in front (MatDesign docs/PLATFORM.md "The menus of the window in front").</summary>
public sealed record AppMenu(string Label, IReadOnlyList<AppMenuItem> Items);

/// <summary>
/// An entry of a menu: exactly one of a link (<see cref="Href"/>, a path of the app, opened in its window), a command the page handles (<see cref="Command"/>), a submenu
/// (<see cref="Items"/>, one level) or a line (<see cref="Separator"/>). <see cref="Checked"/> null is a plain item, true or false a check item.
/// </summary>
public sealed record AppMenuItem
{
    public string? Label { get; init; }
    public string? Href { get; init; }
    public string? Command { get; init; }
    public IReadOnlyList<AppMenuItem>? Items { get; init; }
    public bool Separator { get; init; }
    public bool Disabled { get; init; }
    public bool? Checked { get; init; }
    public bool Hidden { get; init; }
    public string? Shortcut { get; init; }

    public static AppMenuItem Link(string label, string href, bool? isChecked = null) => new() { Label = label, Href = href, Checked = isChecked };
    public static AppMenuItem Run(string label, string command) => new() { Label = label, Command = command };
    public static AppMenuItem Line { get; } = new() { Separator = true };
}

/// <summary>
/// The rules of the menus of a page (pure). The home screen (js/os.js, <c>cleanMenus</c>) applies the same ones to what a frame sends, and a test holds the numbers of both
/// together: at most <see cref="MaxMenus"/> menus, <see cref="MaxItems"/> entries in a menu and <see cref="MaxSubItems"/> in a submenu, one level of submenus, labels as
/// text and cut, a link only a path of the app, a command only of <see cref="CommandPattern"/>. What is wrong is left out, never refused as a whole.
/// </summary>
public static partial class AppMenus
{
    public const int MaxMenus = 8;
    public const int MaxItems = 40;
    public const int MaxSubItems = 20;
    public const int MaxMenuLabel = 40;
    public const int MaxItemLabel = 60;
    public const int MaxShortcut = 20;
    public const int MaxHref = 512;

    /// <summary>The characters of a command, also in the page (matui.js <c>AM_COMMAND</c>) and the home screen.</summary>
    public const string CommandPattern = "^[A-Za-z0-9._:-]{1,64}$";

    [GeneratedRegex(CommandPattern)]
    private static partial Regex CommandRegex();

    [GeneratedRegex(@"[\u0000-\u001F\u007F\\]")]
    private static partial Regex BadPathChar();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    /// <summary>A path of the app: one <c>/</c> at the start, not <c>//</c>, no backslash or control character (the address parser drops a tab: <c>/&lt;tab&gt;/host</c> is <c>//host</c>).</summary>
    public static bool IsOwnPath(string? path) =>
        path is { Length: > 0 and <= MaxHref } && path[0] == '/' && !path.StartsWith("//", StringComparison.Ordinal) && !BadPathChar().IsMatch(path);

    public static bool IsCommand(string? command) => command is not null && CommandRegex().IsMatch(command);

    /// <summary>Text for a label: white space folded, trimmed, cut to <paramref name="max"/> characters (null when nothing is left).</summary>
    public static string? Text(string? text, int max)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var folded = Spaces().Replace(text, " ").Trim();
        return folded.Length <= max ? folded : folded[..max].TrimEnd();
    }

    /// <summary>The menus as the home screen draws them: the rules above applied, hidden entries and empty menus left out, lines only between entries.</summary>
    public static IReadOnlyList<AppMenu> Clean(IEnumerable<AppMenu>? menus)
    {
        var result = new List<AppMenu>();
        foreach (var menu in menus ?? [])
        {
            if (result.Count == MaxMenus)
            {
                break;
            }

            var label = Text(menu?.Label, MaxMenuLabel);
            var items = label is null ? [] : CleanItems(menu!.Items, MaxItems, submenu: true);
            if (items.Count > 0)
            {
                result.Add(new AppMenu(label!, items));
            }
        }

        return result;
    }

    private static List<AppMenuItem> CleanItems(IReadOnlyList<AppMenuItem>? items, int max, bool submenu)
    {
        var result = new List<AppMenuItem>();
        foreach (var item in items ?? [])
        {
            if (result.Count == max)
            {
                break;
            }

            if (item is null || item.Hidden)
            {
                continue;
            }

            if (item.Separator)
            {
                if (result.Count > 0 && !result[^1].Separator)
                {
                    result.Add(AppMenuItem.Line);
                }

                continue;
            }

            var label = Text(item.Label, MaxItemLabel);
            if (label is null)
            {
                continue;
            }

            var clean = new AppMenuItem { Label = label, Disabled = item.Disabled, Checked = item.Checked, Shortcut = Text(item.Shortcut, MaxShortcut) };
            if (item.Href is not null)
            {
                clean = IsOwnPath(item.Href) ? clean with { Href = item.Href } : null;
            }
            else if (item.Command is not null)
            {
                clean = IsCommand(item.Command) ? clean with { Command = item.Command } : null;
            }
            else if (item.Items is not null && submenu)
            {
                var sub = CleanItems(item.Items, MaxSubItems, submenu: false);
                clean = sub.Count > 0 ? clean with { Items = sub, Checked = null, Shortcut = null } : null;
            }
            else
            {
                clean = null;
            }

            if (clean is not null)
            {
                result.Add(clean);
            }
        }

        while (result.Count > 0 && result[^1].Separator)
        {
            result.RemoveAt(result.Count - 1);
        }

        return result;
    }

    /// <summary>
    /// The JSON of the declaration (<c>&lt;template data-app-menu&gt;</c>): <c>{"menus": [...]}</c> in camelCase without empty fields. The default encoder writes
    /// <c>&lt;</c>, <c>&gt;</c> and <c>&amp;</c> as <c><</c> and so on, so the text can stand in the template as it is.
    /// </summary>
    public static string ToJson(IEnumerable<AppMenu> menus) => JsonSerializer.Serialize(new { menus = Clean(menus) }, Json);
}
