using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace MatOS.Core.Volumes;

/// <summary>One thing in the bin of a volume: where it came from and when it was deleted.</summary>
public sealed record BinItem(string Id, string Name, bool IsFolder, long Size, DateTime DeletedAt, string? Parent)
{
    /// <summary>Where it lies in the bin.</summary>
    public string Path => FileBin.ItemPath(Id, Name);

    /// <summary>Where a restore puts it (the top of the volume when the place it came from is not known).</summary>
    public string Origin => VolumePaths.Combine(Parent ?? string.Empty, Name);
}

/// <summary>
/// The bin of the file manager (docs/ARCHITECTURE.md "Volumes and the file explorer"): what is deleted in a volume of MatOS goes to the hidden folder
/// <see cref="Folder"/> at its top, each thing in a folder of its own, <c>&lt;time&gt;-&lt;random&gt;~&lt;the folder it came from&gt;</c> (base64url, so a restore
/// knows the place without a second file). A volume of an app has no bin (a folder the app does not know could confuse it): there a delete is final and asked
/// for twice. Pure: the paths, the names and the rules.
/// </summary>
public static partial class FileBin
{
    /// <summary>The folder of the bin at the top of a volume.</summary>
    public const string Folder = ".matos-bin";

    /// <summary>A folder it came from longer than this (as base64url) is not kept: the thing comes back to the top of the volume.</summary>
    private const int MaxEncodedParent = 180;

    [GeneratedRegex(@"^(?<time>\d{8}T\d{6}Z)-(?<rand>[0-9a-f]{6})(~(?<parent>[A-Za-z0-9_-]*))?$")]
    private static partial Regex IdRegex();

    /// <summary>Whether deleting in <paramref name="volume"/> goes to its bin: a volume of MatOS that can be written.</summary>
    public static bool HasBin(VolumeView volume) => volume.Ours && volume.Owner is null && !volume.ReadOnly;

    /// <summary>A path in the bin or the bin itself: the file manager shows it only as the bin.</summary>
    public static bool IsInBin(string path) => path == Folder || path.StartsWith(Folder + "/", StringComparison.Ordinal);

    /// <summary>The name of the folder of one deleted thing: when, a random part, and the folder it came from.</summary>
    public static string NewId(DateTime utcNow, string parent)
    {
        var id = utcNow.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3));
        var encoded = Base64Url(parent);
        return encoded.Length <= MaxEncodedParent ? id + "~" + encoded : id;
    }

    /// <summary>When a thing was deleted and where it came from (null when not known), by the name of its folder; null when it is no folder of the bin.</summary>
    public static (DateTime DeletedAt, string? Parent)? ParseId(string id)
    {
        var match = IdRegex().Match(id);
        if (!match.Success || !DateTime.TryParseExact(match.Groups["time"].Value, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var at))
        {
            return null;
        }

        if (!match.Groups["parent"].Success)
        {
            return (at, null);
        }

        try
        {
            var parent = VolumePaths.Normalize(Encoding.UTF8.GetString(FromBase64Url(match.Groups["parent"].Value)));
            return (at, parent is null || IsInBin(parent) ? null : parent);
        }
        catch (FormatException)
        {
            return (at, null);
        }
    }

    /// <summary>The folder of one deleted thing.</summary>
    public static string ItemFolder(string id) => Folder + "/" + id;

    /// <summary>Where a deleted thing lies.</summary>
    public static string ItemPath(string id, string name) => ItemFolder(id) + "/" + name;

    /// <summary>A name that is free in a folder: the name itself, else <c>photo (2).jpg</c>, <c>photo (3).jpg</c>, ... (for a restore or a copy onto a name that is taken).</summary>
    public static string FreeName(string name, IReadOnlyCollection<string> taken)
    {
        if (!taken.Contains(name))
        {
            return name;
        }

        var dot = name.LastIndexOf('.');
        var (stem, ext) = dot > 0 ? (name[..dot], name[dot..]) : (name, string.Empty);
        for (var i = 2; ; i++)
        {
            var candidate = $"{stem} ({i}){ext}";
            if (!taken.Contains(candidate))
            {
                return candidate;
            }
        }
    }

    private static string Base64Url(string text)
        => Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(s.PadRight(s.Length + ((4 - (s.Length % 4)) % 4), '='));
    }
}
