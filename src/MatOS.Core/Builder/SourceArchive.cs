using System.IO.Compression;
using System.Text;

namespace MatOS.Core.Builder;

/// <summary>
/// A version of a built app as one zip (<c>versions/&lt;n&gt;.zip</c> in the app's source volume): the whole tree, the files in the order of their paths, with one fixed
/// time, so the same tree is the same zip. Text only (UTF-8).
/// </summary>
public static class SourceArchive
{
    private static readonly DateTimeOffset FixedTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static byte[] Write(IReadOnlyDictionary<string, string> tree)
    {
        using var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (path, content) in tree.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
                entry.LastWriteTime = FixedTime;
                using var stream = entry.Open();
                var bytes = Encoding.UTF8.GetBytes(content);
                stream.Write(bytes, 0, bytes.Length);
            }
        }

        return memory.ToArray();
    }

    /// <summary>The tree of a zip. Entries whose path is no path of a tree (<see cref="BuilderChecks.PathProblem"/>) and folders are left out.</summary>
    public static Dictionary<string, string> Read(byte[] zip) => Read(new MemoryStream(zip));

    public static Dictionary<string, string> Read(Stream zip)
    {
        var tree = new Dictionary<string, string>(StringComparer.Ordinal);
        using var archive = new ZipArchive(zip, ZipArchiveMode.Read);
        long total = 0;
        foreach (var entry in archive.Entries)
        {
            if (entry.FullName.EndsWith('/') || BuilderChecks.PathProblem(entry.FullName) is not null || entry.Length > BuilderChecks.MaxFileBytes)
            {
                continue;
            }

            total += entry.Length;
            if (total > BuilderChecks.MaxTreeBytes)
            {
                break;
            }

            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8);
            tree[entry.FullName] = reader.ReadToEnd();
        }

        return tree;
    }
}
