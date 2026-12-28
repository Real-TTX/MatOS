using System.Text.RegularExpressions;
using MatOS.Core.Catalog;
using MatOS.Core.Volumes;

namespace MatOS.Core.Apps;

/// <summary>
/// A mount the person added to an app (docs/ARCHITECTURE.md "Volumes and the file explorer"): a volume of this machine (a network share of the NAS, for example) at a
/// path of their choosing in one of the app's services, read-only or not. It is not in the catalog entry: MatOS adds it to the compose file as an external volume.
/// </summary>
public sealed record AppMount(string Service, string Volume, string Path, bool ReadOnly)
{
    /// <summary>The compose volume that stands for it in the written file (<c>matos-mount-1</c>, counted from 1 in the order of the list).</summary>
    public static string Alias(int index) => $"matos-mount-{index + 1}";

    /// <summary>One line in plain words: <c>photos-nas at web:/mnt/photos, read-only</c>.</summary>
    public string Describe() => $"{Volume} at {Service}:{Path}{(ReadOnly ? ", read-only" : string.Empty)}";
}

/// <summary>
/// The extra mounts of an app, kept in the variable <see cref="Key"/> with its other variables and in its <c>.env</c> (so a stack taken back keeps them):
/// <c>service|volume|/path|ro</c> (or <c>rw</c>), separated by <c>;</c>. The characters of a path are few on purpose: nothing a mount, YAML or the <c>.env</c> reads.
/// </summary>
public static partial class AppMounts
{
    /// <summary>The variable that keeps the extra mounts.</summary>
    public const string Key = "MATOS_MOUNTS";

    /// <summary>The most extra mounts an app may have.</summary>
    public const int Max = 20;

    [GeneratedRegex(@"^/[A-Za-z0-9._@+ -]+(/[A-Za-z0-9._@+ -]+)*$")]
    private static partial Regex PathRegex();

    // Places a volume must never cover: the system of the container.
    private static readonly string[] Forbidden = ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/proc", "/root", "/run", "/sbin", "/sys", "/usr", "/var", "/var/run", "/var/lib", "/tmp", "/opt", "/srv", "/home", "/mnt", "/media"];

    private static readonly string[] ForbiddenTrees = ["/proc", "/sys", "/dev", "/run", "/var/run", "/boot"];

    /// <summary>The mounts of the variable's value (an entry that cannot be read is left out; <see cref="Validate"/> says why).</summary>
    public static List<AppMount> Parse(string? value)
    {
        var result = new List<AppMount>();
        foreach (var raw in (value ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = raw.Split('|');
            if (parts.Length == 4 && parts[0].Length > 0 && parts[1].Length > 0 && parts[2].Length > 0 && parts[3] is "ro" or "rw")
            {
                result.Add(new AppMount(parts[0].Trim(), parts[1].Trim(), parts[2].Trim(), parts[3] == "ro"));
            }
        }

        return result;
    }

    /// <summary>The value of the variable for <paramref name="mounts"/> (empty when there are none).</summary>
    public static string Format(IEnumerable<AppMount> mounts)
        => string.Join(';', mounts.Select(m => $"{m.Service}|{m.Volume}|{NormalizePath(m.Path) ?? m.Path}|{(m.ReadOnly ? "ro" : "rw")}"));

    /// <summary>A path inside a container in its plain form (no trailing slash, no doubled one), or null when it cannot be one.</summary>
    public static string? NormalizePath(string? path)
    {
        var text = path?.Trim();
        if (string.IsNullOrEmpty(text) || !text.StartsWith('/'))
        {
            return null;
        }

        var segments = text.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0 || segments.Any(s => s is "." or ".."))
        {
            return null;
        }

        var normal = "/" + string.Join('/', segments);
        return normal.Length <= 255 && PathRegex().IsMatch(normal) ? normal : null;
    }

    /// <summary>
    /// What is wrong with the mounts of an app: a service it does not have, a name that is not a volume, a path that is not a plain absolute path or covers the
    /// system of the container, two mounts at one place or one at a place the app already mounts. Empty when they are fine.
    /// </summary>
    /// <param name="had">
    /// The mounts the app has: they may stay where they are when the entry mounts a data folder there since (a newer entry, or MatOS reads more in it). The volume of the
    /// person wins there (<see cref="ComposeRenderer"/>), or the app would start on an empty one.
    /// </param>
    public static List<string> Validate(CatalogApp app, IReadOnlyList<AppMount> mounts, IReadOnlyList<AppMount>? had = null)
    {
        var errors = new List<string>();
        if (mounts.Count > Max)
        {
            errors.Add($"An app takes at most {Max} more folders.");
        }

        var services = app.ServiceNames.Count > 0 ? app.ServiceNames : app.Ui?.Service is { } ui ? [ui] : [];
        var taken = app.Folders.SelectMany(f => f.Mounts).ToHashSet(StringComparer.Ordinal);
        taken.ExceptWith((had ?? []).Select(m => $"{m.Service}:{NormalizePath(m.Path)}"));
        foreach (var mount in mounts)
        {
            var path = NormalizePath(mount.Path);
            if (!services.Contains(mount.Service, StringComparer.Ordinal))
            {
                errors.Add($"{app.Name} has no part called {mount.Service}.");
            }

            if (!VolumePaths.IsVolumeName(mount.Volume))
            {
                errors.Add($"'{mount.Volume}' is not the name of a volume.");
            }

            if (path is null)
            {
                errors.Add($"'{mount.Path}' is not a folder inside the app: it starts with / and holds letters, digits, spaces and . _ - @ + only.");
                continue;
            }

            if (path == "/" || Forbidden.Contains(path, StringComparer.Ordinal) || ForbiddenTrees.Any(t => path.StartsWith(t + "/", StringComparison.Ordinal)))
            {
                errors.Add($"{path} belongs to the system of the app: choose a folder of its own, /mnt/photos for example.");
                continue;
            }

            if (!taken.Add($"{mount.Service}:{path}"))
            {
                errors.Add($"{mount.Service}:{path} is used twice.");
            }
        }

        return errors;
    }

    /// <summary>The names of the volumes the mounts use.</summary>
    public static IEnumerable<string> Volumes(IEnumerable<AppMount> mounts) => mounts.Select(m => m.Volume).Distinct(StringComparer.Ordinal);
}
