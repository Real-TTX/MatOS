using System.Text.RegularExpressions;

namespace MatOS.Core.Builder;

/// <summary>
/// MatUi as MatOS has it (its copy in <c>wwwroot/matui</c>, rule CODE-03): the four files the App Builder puts beside the source of an app whose look is MatUi, the
/// version (the first line of <c>matui.css</c>) and the names of the sprite's icons, which the instructions list (a name that is not there draws nothing).
/// </summary>
public sealed partial class BuilderToolkit
{
    public static readonly IReadOnlyList<string> Files = ["matui.css", "matui.js", "matui.boot.js", "matui-icons.svg"];

    private readonly Lazy<(string Version, IReadOnlyList<string> Icons)> _facts;

    public BuilderToolkit(string folder)
    {
        Folder = folder;
        _facts = new Lazy<(string, IReadOnlyList<string>)>(Read);
    }

    /// <summary>The folder with the files.</summary>
    public string Folder { get; }

    public bool Available => Files.All(f => File.Exists(Path.Combine(Folder, f)));

    /// <summary>"MatUi 0.2.0", or "MatUi" when the first line does not say.</summary>
    public string Version => _facts.Value.Version;

    public IReadOnlyList<string> Icons => _facts.Value.Icons;

    /// <summary>Copies the four files into <paramref name="target"/> (the folder <c>matui/</c> of a build).</summary>
    public void CopyTo(string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Files)
        {
            File.Copy(Path.Combine(Folder, file), Path.Combine(target, file), overwrite: true);
        }
    }

    /// <summary>The version named in the first line of <c>matui.css</c> (<c>/* MatUi 0.2.0 (…</c>).</summary>
    public static string VersionOf(string? firstLine)
        => firstLine is not null && VersionPattern().Match(firstLine) is { Success: true } match ? "MatUi " + match.Groups[1].Value : "MatUi";

    /// <summary>The names of the icons of a sprite (<c>&lt;symbol id="mat-i-NAME"</c>), in order.</summary>
    public static IReadOnlyList<string> IconsOf(string sprite)
        => IconPattern().Matches(sprite).Select(m => m.Groups[1].Value).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    private (string, IReadOnlyList<string>) Read()
    {
        var css = Path.Combine(Folder, "matui.css");
        var sprite = Path.Combine(Folder, "matui-icons.svg");
        var version = File.Exists(css) ? VersionOf(File.ReadLines(css).FirstOrDefault()) : "MatUi";
        var icons = File.Exists(sprite) ? IconsOf(File.ReadAllText(sprite)) : [];
        return (version, icons);
    }

    [GeneratedRegex(@"MatUi\s+(\d+\.\d+\.\d+)")]
    private static partial Regex VersionPattern();

    [GeneratedRegex("<symbol\\s+id=\"mat-i-([a-z0-9-]+)\"")]
    private static partial Regex IconPattern();
}
