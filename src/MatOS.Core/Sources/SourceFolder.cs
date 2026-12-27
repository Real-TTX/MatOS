using System.Text.RegularExpressions;
using MatOS.Core.Catalog;

namespace MatOS.Core.Sources;

/// <summary>What the catalog needs to know of an app source: its id (the folder), its name (the pill), official or not, and the folder of its entries.</summary>
public sealed record CatalogSourceInfo(long Id, string Name, bool Official, string? Path);

/// <summary>Something wrong with one file of a source (an entry that does not parse, is refused or conflicts): listed on the source, never a crash.</summary>
public sealed record SourceProblem(string File, string Message);

/// <summary>The entries a source offers and what is wrong with the others.</summary>
public sealed class SourceScan
{
    public List<CatalogApp> Apps { get; } = new();

    public List<SourceProblem> Problems { get; } = new();
}

/// <summary>What the catalog made of a source: the ids of its apps in the store and the problems of its files (with the conflicts of ids).</summary>
public sealed record SourceReport(long SourceId, IReadOnlyList<string> AppIds, IReadOnlyList<SourceProblem> Problems);

/// <summary>
/// The files of a fetched app source (docs/CATALOG.md "App sources"): one app (<c>matos.yml</c> in the folder) or many (<c>*.yml</c> in the folder and
/// <c>*/matos.yml</c> one level down), each parsed with <see cref="CatalogParser"/>; their icons and pictures are files of the repository relative to the entry,
/// served at <see cref="UrlPrefix"/>. Pure apart from reading the folder.
/// </summary>
public static partial class SourceFolder
{
    /// <summary>The one entry of a repository with one app.</summary>
    public const string SingleEntry = "matos.yml";

    /// <summary>Where MatOS serves the pictures of a source (MatOS.Web SourceEndpoints): <c>/store/source/&lt;id&gt;/&lt;path in the repository&gt;</c>.</summary>
    public const string UrlPrefix = "/store/source/";

    /// <summary>The largest entry read (a compose file with its block is a few kilobytes).</summary>
    public const int MaxEntryBytes = 512 * 1024;

    /// <summary>
    /// The most the entries of one source may be together: more than a thousand ordinary ones (the built-in catalog is 51 in 170 KB). They are read while the store, the
    /// home screen and every page of an app wait for the catalog: without a limit a repository of the largest size a fetch takes would hold them for minutes.
    /// </summary>
    public const long MaxSourceBytes = 4L * 1024 * 1024;

    /// <summary>The kinds of picture a source may serve: the icon and the screenshots.</summary>
    public static readonly IReadOnlyList<string> PictureExtensions = [".svg", ".png", ".webp", ".jpg", ".jpeg", ".gif"];

    /// <summary>The files a fetch keeps of a repository: the entries and their pictures, nothing else.</summary>
    public static bool IsKept(string path)
    {
        var extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return extension is ".yml" or ".yaml" || PictureExtensions.Contains(extension);
    }

    /// <summary>
    /// A picture of the repository as an entry may name it: relative to the entry, forward slashes, svg, png, webp, jpg or gif (<c>../icons/wiki.svg</c> is
    /// fine; whether it stays inside the repository is checked against the folder).
    /// </summary>
    public static bool IsRelativeFile(string? path)
        => path is { Length: > 0 and <= 300 } && RelativeRegex().IsMatch(path) && PictureExtensions.Contains(System.IO.Path.GetExtension(path).ToLowerInvariant());

    /// <summary>
    /// The folder of the entries as the person typed it, made plain: no slashes at the ends, forward slashes, no <c>.</c> or <c>..</c>. Null = the root; an
    /// <paramref name="error"/> for a path that leaves the repository.
    /// </summary>
    public static string? NormalizePath(string? path, out string? error)
    {
        error = null;
        var value = path?.Trim().Replace('\\', '/').Trim('/') ?? string.Empty;
        if (value.Length == 0)
        {
            return null;
        }

        var segments = value.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s is "." or ".." || !SegmentRegex().IsMatch(s)))
        {
            error = "The folder is a path inside the repository, like apps or catalog/apps (letters, digits, dots, dashes, underscores; no ..).";
            return null;
        }

        return string.Join('/', segments);
    }

    /// <summary>The address MatOS serves a file of a source at (each part of the path escaped).</summary>
    public static string UrlOf(long sourceId, string relativePath)
        => UrlPrefix + sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture) + "/" + string.Join('/', relativePath.Split('/').Select(Uri.EscapeDataString));

    /// <summary>
    /// Reads the entries of a source from <paramref name="repoRoot"/> (the files of its last good fetch). Nothing fetched yet is an empty scan. An entry is
    /// refused when it is an engine (<c>core: true</c>), marked as the App Builder's (<c>madeHere</c>, an id <c>made-…</c>) or, for a source that is not the
    /// official one, when it is not an app (a role of an engine) or names a provisioner; its apps are <c>third-party</c> unless the source is the official one.
    /// The entries are read in the order of their names up to <see cref="MaxSourceBytes"/> together.
    /// </summary>
    public static SourceScan Scan(CatalogSourceInfo source, string repoRoot)
    {
        var scan = new SourceScan();
        if (!Directory.Exists(repoRoot))
        {
            return scan;
        }

        var root = System.IO.Path.GetFullPath(repoRoot);
        var folder = source.Path is null ? root : System.IO.Path.GetFullPath(System.IO.Path.Combine(root, source.Path));
        if (!Inside(root, folder) || !Directory.Exists(folder))
        {
            scan.Problems.Add(new SourceProblem(source.Path ?? "/", $"The folder {source.Path} is not in the repository."));
            return scan;
        }

        var single = System.IO.Path.Combine(folder, SingleEntry);
        var files = File.Exists(single)
            ? [single]
            : Directory.EnumerateFiles(folder, "*.yml").Order(StringComparer.Ordinal)
                .Concat(Directory.EnumerateDirectories(folder).Order(StringComparer.Ordinal).Select(d => System.IO.Path.Combine(d, SingleEntry)).Where(File.Exists))
                .ToList();

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var read = 0L;
        foreach (var file in files)
        {
            var relative = Relative(root, file);
            var info = new FileInfo(file);
            if (info.Length > MaxEntryBytes)
            {
                scan.Problems.Add(new SourceProblem(relative, "The file is larger than an entry can be (512 KB)."));
                continue;
            }

            var yaml = File.ReadAllText(file);
            // A folder of many entries may hold other YAML (a workflow, a config): only a file with the block of an entry is one.
            if (!System.IO.Path.GetFileName(file).Equals(SingleEntry, StringComparison.Ordinal) && !BlockRegex().IsMatch(yaml))
            {
                continue;
            }

            read += info.Length;
            if (read > MaxSourceBytes)
            {
                scan.Problems.Add(new SourceProblem(relative, "The entries of a source can be 4 MB together: this one and those after it are not offered."));
                break;
            }

            CatalogApp app;
            try
            {
                app = CatalogParser.Parse(yaml, relative, filesBesideEntry: true);
            }
            catch (FormatException ex)
            {
                scan.Problems.Add(new SourceProblem(relative, StripSource(ex.Message, relative)));
                continue;
            }

            if (Refusal(app, source) is { } refused)
            {
                scan.Problems.Add(new SourceProblem(relative, refused));
                continue;
            }

            if (!seen.Add(app.Id))
            {
                scan.Problems.Add(new SourceProblem(relative, $"The id {app.Id} is in this source twice: the first entry is used."));
                continue;
            }

            app.BuiltIn = false;
            app.SourceId = source.Id;
            app.SourceName = source.Name;
            if (!source.Official)
            {
                app.State = AppStates.ThirdParty;
                app.StateDefaulted = false;
            }

            var entryFolder = System.IO.Path.GetDirectoryName(file)!;
            ResolvePictures(app, source, root, entryFolder, relative, scan.Problems);
            scan.Apps.Add(app);
        }

        return scan;
    }

    /// <summary>Why an entry of a source is not taken, or null.</summary>
    public static string? Refusal(CatalogApp app, CatalogSourceInfo source)
    {
        if (app.Core)
        {
            return "core: true is for the engines of MatOS: a source cannot add or replace one.";
        }

        if (app.MadeHere || app.Id.StartsWith(Builder.BuiltEntry.IdPrefix, StringComparison.Ordinal))
        {
            return $"The ids {Builder.BuiltEntry.IdPrefix}… and madeHere are the App Builder's.";
        }

        if (source.Official)
        {
            return null;
        }

        if (app.Role != AppRoles.App)
        {
            return $"role: {app.Role} is the role of an engine; a source offers apps (role: app).";
        }

        if (!string.IsNullOrEmpty(app.Provision))
        {
            return "provision connects an engine of MatOS: a source cannot name one.";
        }

        return null;
    }

    /// <summary>
    /// Adds the apps of a scanned source to the catalog, in the order of the sources: an id that is already there (built in, the owner's own file, an earlier
    /// source) stays as it is and the source's entry is listed as a conflict. Returns the ids it added.
    /// </summary>
    public static List<string> Merge(IDictionary<string, CatalogApp> apps, SourceScan scan)
    {
        var added = new List<string>();
        foreach (var app in scan.Apps)
        {
            if (apps.TryGetValue(app.Id, out var holder))
            {
                scan.Problems.Add(new SourceProblem(app.Source, $"The id {app.Id} is already {HolderOf(holder)}: that one stays, this entry is not offered."));
                continue;
            }

            apps[app.Id] = app;
            added.Add(app.Id);
        }

        return added;
    }

    private static string HolderOf(CatalogApp app)
        => app.SourceName is { } name ? $"an app of the source {name}"
            : app.Core ? "an engine of MatOS"
            : app.BuiltIn ? "an app of the built-in catalog"
            : "an app of your own catalog (/data/catalog)";

    /// <summary>The icon and the pictures of an entry: files beside it in the repository, served by MatOS; one that is missing is left out and listed.</summary>
    private static void ResolvePictures(CatalogApp app, CatalogSourceInfo source, string root, string entryFolder, string relative, List<SourceProblem> problems)
    {
        string? Resolve(string path, string what)
        {
            // First: a path with a character no file name has (a NUL) is one the file system answers with an exception.
            if (!IsRelativeFile(path))
            {
                problems.Add(new SourceProblem(relative, $"The {what} {path} is not a picture (svg, png, webp, jpg, gif) of the repository."));
                return null;
            }

            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(entryFolder, path));
            if (!Inside(root, full) || !File.Exists(full))
            {
                problems.Add(new SourceProblem(relative, $"The {what} {path} is not in the repository."));
                return null;
            }

            return UrlOf(source.Id, Relative(root, full));
        }

        if (app.Icon is { Length: > 0 } icon && !icon.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && !icon.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            app.Icon = Resolve(icon.TrimStart('/'), "icon");
        }

        var kept = new List<CatalogScreenshot>();
        foreach (var shot in app.Screenshots)
        {
            if (shot.Src.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                kept.Add(shot);
            }
            else if (Resolve(shot.Src, "picture") is { } url)
            {
                shot.Src = url;
                kept.Add(shot);
            }
        }

        app.Screenshots = kept;
    }

    private static bool Inside(string root, string path)
        => path.Equals(root, StringComparison.Ordinal) || path.StartsWith(root.TrimEnd(System.IO.Path.DirectorySeparatorChar) + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal);

    private static string Relative(string root, string path) => System.IO.Path.GetRelativePath(root, path).Replace('\\', '/');

    /// <summary>The parser's message starts with the file; the source's list names the file already.</summary>
    private static string StripSource(string message, string file)
        => message.StartsWith(file + ": ", StringComparison.Ordinal) ? message[(file.Length + 2)..] : message;

    [GeneratedRegex(@"^[A-Za-z0-9_.][A-Za-z0-9_. -]*(/[A-Za-z0-9_.][A-Za-z0-9_. -]*)*$")]
    private static partial Regex RelativeRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*$")]
    private static partial Regex SegmentRegex();

    [GeneratedRegex(@"^x-(matos|mattiverse):", RegexOptions.Multiline)]
    private static partial Regex BlockRegex();
}
