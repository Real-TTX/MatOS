using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;

namespace MatOS.Core.Backups;

/// <summary>
/// A restore that can go back, as MatDock does it (its <c>VolumeSwapCommands</c>): the archive is unpacked into a hidden folder of the volume, then old and new
/// change places by renaming, and the old data goes only when every volume of the app has its new one. <see cref="Undo"/> works from whatever point was reached.
/// The arguments of <c>docker</c>; the folders are <c>.matdock-new-ID</c>, <c>.matdock-old-ID.part</c> (while the old data is moved) and <c>.matdock-old-ID</c>.
/// </summary>
public static class VolumeSwap
{
    // Every entry of the current folder, hidden ones too, but not the folders of a restore.
    private const string Entries = "for e in * .[!.]* ..?*; do { [ -e \"$e\" ] || [ -L \"$e\" ]; } || continue; case \"$e\" in .matdock-new-*|.matdock-old-*) continue;; esac; ";

    public static string NewId() => Guid.NewGuid().ToString("N")[..12];

    public static string[] Stage(string volume, string image, string id)
        => ["run", "--rm", "-i", "-v", $"{volume}:/to", image, "sh", "-c", Names(id) + "cd /to && mkdir \"$N\" && exec tar xzf - -C \"$N\""];

    public static string[] Swap(string volume, string image, string id)
        => Run(volume, image, id, "set -e; cd /to; [ -d \"$N\" ]; mkdir \"$O.part\"; " + Attributes(".", "$O.part")
            + Entries + "mv -- \"$e\" \"$O.part/\"; done; mv \"$O.part\" \"$O\"; "
            + "cd \"$N\"; " + Entries + "mv -- \"$e\" ../; done; cd /to; " + Attributes("$N", ".") + "rm -rf \"$N\"");

    public static string[] Undo(string volume, string image, string id)
        => Run(volume, image, id, "set -e; cd /to; if [ -d \"$O\" ]; then " + Entries + "rm -rf -- \"$e\"; done; mv \"$O\" \"$O.part\"; fi; "
            + "if [ -d \"$O.part\" ]; then cd \"$O.part\"; " + Entries + "mv -- \"$e\" ../; done; cd /to; " + Attributes("$O.part", ".") + "rmdir \"$O.part\"; fi; "
            + "rm -rf \"$N\"");

    public static string[] Finish(string volume, string image, string id)
        => Run(volume, image, id, "cd /to && rm -rf \"$O\" \"$O.part\" \"$N\"");

    /// <summary>What is wrong with a <c>.tar.gz</c>, or null: it is read to its end. <paramref name="sha256"/> is null in a backup of an older MatOS.</summary>
    public static async Task<string?> ProblemAsync(string file, long sizeBytes, string? sha256, CancellationToken ct = default)
    {
        if (!File.Exists(file))
        {
            return "is missing";
        }

        await using var input = File.OpenRead(file);
        if (sizeBytes > 0 && input.Length != sizeBytes)
        {
            return "is damaged: its size changed since the backup";
        }

        if (!string.IsNullOrEmpty(sha256))
        {
            var actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(input, ct));
            return string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase) ? null : "is damaged: its content changed since the backup";
        }

        try
        {
            // gzip carries a checksum of its own, but .NET takes the end of a cut file for the end of the data: the length gzip wrote last tells.
            if (input.Length < 18)
            {
                return "is damaged: it cannot be read to its end";
            }

            var length = new byte[4];
            input.Seek(-4, SeekOrigin.End);
            await input.ReadExactlyAsync(length, ct);
            input.Position = 0;
            uint read = 0;
            var buffer = new byte[81920];
            await using var gzip = new GZipStream(input, CompressionMode.Decompress);
            for (int n; (n = await gzip.ReadAsync(buffer, ct)) > 0;)
            {
                read = unchecked(read + (uint)n);
            }

            return read == BinaryPrimitives.ReadUInt32LittleEndian(length) ? null : "is damaged: it cannot be read to its end";
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
        {
            return "is damaged: it cannot be read to its end";
        }
    }

    private static string Attributes(string from, string to)
        => $"chown \"$(stat -c %u:%g \"{from}\")\" \"{to}\" 2>/dev/null || true; chmod \"$(stat -c %a \"{from}\")\" \"{to}\" 2>/dev/null || true; ";

    private static string[] Run(string volume, string image, string id, string script)
        => ["run", "--rm", "-v", $"{volume}:/to", image, "sh", "-c", Names(id) + script];

    private static string Names(string id)
        => id.Length == 12 && id.All(char.IsAsciiHexDigitLower)
            ? $"N=.matdock-new-{id}; O=.matdock-old-{id}; "
            : throw new ArgumentException($"Invalid restore id: '{id}'.", nameof(id));
}

/// <summary>
/// <c>restoring.json</c> in the backup folder of an app while it is restored: what to take back when MatOS is stopped in the middle
/// (<see cref="BackupService.SettleInterruptedAsync"/>).
/// </summary>
public sealed class RestoreMarker
{
    public const string FileName = "restoring.json";

    public string Id { get; set; } = string.Empty;

    /// <summary>The Docker volumes that were begun.</summary>
    public List<string> Volumes { get; set; } = [];

    /// <summary>Every volume has its new data: no way back, only the old data to remove.</summary>
    public bool Through { get; set; }

    /// <summary>The files of the app from before; null when it was not there.</summary>
    public string? Compose { get; set; }

    public string? Env { get; set; }
}
