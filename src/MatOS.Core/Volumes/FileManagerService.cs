using System.Text.Json.Nodes;
using MatOS.Core.Engines;
using MatOS.Core.Jobs;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Volumes;

/// <summary>A volume as the file manager shows it at the left: the volume, whether deleting goes to a bin, whether it can be written, and a warning.</summary>
public sealed record FileRoot(VolumeView Volume, bool HasBin, bool Writable, string? Warning)
{
    public string Name => Volume.Name;
}

/// <summary>One thing to copy, move or delete: a path of a volume.</summary>
public sealed record FileItem(string Volume, string Path);

/// <summary>What became of one part of an upload: the file is complete (<see cref="Done"/>), how long it is now, or why it was refused.</summary>
public sealed record UploadPart(bool Done, long Size, string? Error);

/// <summary>
/// The file manager (docs/ARCHITECTURE.md "The file manager"): the volumes and their files through MatDock (apiVersion 11), the bin of a volume of MatOS, uploads in
/// parts, copying and moving within a volume and between volumes, a zip, a search. Quick work answers at once; what may take long (between volumes, deleting a
/// folder for good, emptying a bin) runs as a job (<see cref="FileJobs"/>). Every path is taken apart by <see cref="VolumePaths"/> first; MatDock checks it again where
/// the files are. Failures come back as plain reasons.
/// </summary>
public sealed class FileManagerService
{
    /// <summary>The size of one part of an upload the page sends.</summary>
    public const long PartBytes = 16L * 1024 * 1024;

    /// <summary>The largest file an upload takes.</summary>
    public const long MaxFileBytes = 64L * 1024 * 1024 * 1024;

    /// <summary>The ending of a file while its upload is not complete.</summary>
    public const string PartialSuffix = ".matos-upload";

    private readonly MatDockClient _client;
    private readonly MatDockEngine _engine;
    private readonly VolumeService _volumes;
    private readonly IMemoryCache _cache;

    private readonly ILogger<FileManagerService> _logger;

    public FileManagerService(MatDockClient client, MatDockEngine engine, VolumeService volumes, IMemoryCache cache, ILogger<FileManagerService>? logger = null)
    {
        _logger = logger ?? NullLogger<FileManagerService>.Instance;
        _client = client;
        _engine = engine;
        _volumes = volumes;
        _cache = cache;
    }

    /// <summary>Whether the file manager can work: MatDock answers with the API of the file manager.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue("files:available", out bool known))
        {
            return known;
        }

        var available = false;
        if (await _engine.IsAvailableAsync(ct))
        {
            try
            {
                available = await _client.GetStatusAsync(ct) is { ApiVersion: >= MatDockClient.FilesApiVersion };
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "MatDock did not say whether it has the file manager");
                available = false;
            }
        }

        _cache.Set("files:available", available, TimeSpan.FromSeconds(available ? 60 : 10));
        return available;
    }

    /// <summary>The volumes at the left: MatOS's own first (the shares among them), then those of the apps.</summary>
    public async Task<List<FileRoot>> RootsAsync(CancellationToken ct = default, long? node = null)
        => (await _volumes.ListAsync(sizes: false, ct, node: node)).Where(v => v.Kind != VolumeKind.Other || v.Ours).Select(Root).ToList();

    /// <summary>One volume of the file manager, or null.</summary>
    public async Task<FileRoot?> RootAsync(string volume, CancellationToken ct = default, long? node = null)
        => await _volumes.GetAsync(volume, size: false, ct, node) is { } v ? Root(v) : null;

    public static FileRoot Root(VolumeView v)
    {
        string? warning = null;
        if (v.ReadOnly)
        {
            warning = "This share is read-only: its files can be opened and copied, not changed.";
        }
        else if (v.Owner is { } app)
        {
            warning = $"This volume belongs to {app.Name}: a change of its files may stop the app from working. A deleted file is gone for good (no bin here).";
        }
        else if (!v.Ours)
        {
            warning = "MatOS did not make this volume. A deleted file is gone for good (no bin here).";
        }

        return new FileRoot(v, FileBin.HasBin(v), !v.ReadOnly, warning);
    }

    /// <summary>The entries of a folder (the bin of the volume is not among them); null when there is no such folder.</summary>
    public async Task<List<VolumeEntry>?> ListAsync(string volume, string path, CancellationToken ct = default, long? node = null)
    {
        var entries = await _volumes.ListFilesAsync(volume, path, ct, node);
        return path.Length == 0 ? entries?.Where(e => e.Name != FileBin.Folder).ToList() : entries;
    }

    /// <summary>The entries below a folder whose names hold <paramref name="query"/> (never those in the bin), and whether there are more.</summary>
    public async Task<(List<VolumeEntry> Entries, bool More)> SearchAsync(string volume, string path, string query, CancellationToken ct = default, long? node = null)
    {
        var answer = await _client.SearchFilesAsync(volume, path, query, ct, node);
        var entries = (answer?["entries"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(e => e["path"]?.GetValue<string>() is { Length: > 0 } p && VolumePaths.Normalize(p) is { Length: > 0 } safe && !FileBin.IsInBin(safe)
                ? new VolumeEntry(VolumePaths.Leaf(safe), safe, e["isDirectory"]?.GetValue<bool>() == true, e["size"]?.GetValue<long>() ?? 0, e["modified"]?.GetValue<long>() ?? 0)
                : null)
            .OfType<VolumeEntry>()
            .ToList();
        return (entries, answer?["more"]?.GetValue<bool>() == true);
    }

    public Task<string?> MakeFolderAsync(string volume, string folder, string name, CancellationToken ct = default, long? node = null)
        => VolumePaths.Name(name) is { } clean ? _volumes.MakeFolderAsync(volume, VolumePaths.Combine(folder, clean), ct, node) : Task.FromResult<string?>(NameRule);

    /// <summary>Renames in its folder; never over a name that is there.</summary>
    public async Task<string?> RenameAsync(string volume, string path, string name, CancellationToken ct = default, long? node = null)
    {
        if (VolumePaths.Name(name) is not { } clean)
        {
            return NameRule;
        }

        var target = VolumePaths.Combine(VolumePaths.Parent(path), clean);
        return target == path ? null : await _volumes.MoveAsync(volume, path, target, ct, node);
    }

    /// <summary>
    /// Moves or copies things of one volume into a folder of the same volume, at once (MatDock renames, or copies a file). A name that is taken in the folder gets a
    /// number (<c>photo (2).jpg</c>). Folders to copy and anything between volumes go to <see cref="RunTransferAsync"/> instead (<see cref="NeedsJob"/>).
    /// </summary>
    public async Task<List<string>> MoveOrCopyAsync(string volume, IReadOnlyList<string> paths, string toFolder, bool move, CancellationToken ct = default, long? node = null)
    {
        var problems = new List<string>();
        var taken = (await ListAsync(volume, toFolder, ct, node) ?? []).Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var path in paths)
        {
            var name = VolumePaths.Leaf(path);
            if (move && VolumePaths.Parent(path) == toFolder)
            {
                continue;
            }

            if (VolumePaths.IsInside(toFolder, path))
            {
                problems.Add($"{name}: a folder cannot go into itself.");
                continue;
            }

            var target = VolumePaths.Combine(toFolder, FileBin.FreeName(name, taken));
            taken.Add(VolumePaths.Leaf(target));
            var error = move ? await _volumes.MoveAsync(volume, path, target, ct, node) : await Try(() => _client.CopyFileAsync(volume, path, target, ct, node));
            if (error is not null)
            {
                problems.Add($"{name}: {error}");
            }
        }

        return problems;
    }

    /// <summary>Whether a copy or move runs as a job: between volumes, or a copy of a folder (it may be large).</summary>
    public static bool NeedsJob(IReadOnlyList<FileItem> items, string toVolume, bool move, Func<FileItem, bool> isFolder)
        => items.Any(i => i.Volume != toVolume) || (!move && items.Any(isFolder));

    /// <summary>
    /// Copies or moves things (of any volume of one computer, <paramref name="node"/>) into a folder of <paramref name="toVolume"/> there; for a job. A name that is
    /// taken gets a number. Volumes of two computers never meet: the page offers only the volumes of the computer it shows.
    /// </summary>
    public async Task RunTransferAsync(IReadOnlyList<FileItem> items, string toVolume, string toFolder, bool move, Action<string> log, CancellationToken ct = default, long? node = null)
    {
        var taken = (await ListAsync(toVolume, toFolder, ct, node) ?? throw new InvalidOperationException("The target folder does not exist (any more)."))
            .Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var failed = 0;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var name = VolumePaths.Leaf(item.Path);
            var target = VolumePaths.Combine(toFolder, FileBin.FreeName(name, taken));
            taken.Add(VolumePaths.Leaf(target));
            log($"({i + 1}/{items.Count}) {(move ? "Moving" : "Copying")} {item.Volume}/{item.Path} to {toVolume}/{target} ...");
            var error = item.Volume == toVolume && move
                ? await _volumes.MoveAsync(toVolume, item.Path, target, ct, node)
                : await Try(() => _client.TransferAsync(item.Volume, item.Path, toVolume, target, move, ct, node));
            if (error is null)
            {
                log("  done.");
            }
            else
            {
                failed++;
                log($"  not {(move ? "moved" : "copied")}: {error}");
            }
        }

        if (failed > 0)
        {
            throw new InvalidOperationException($"{failed} of {items.Count} could not be {(move ? "moved" : "copied")}.");
        }

        log(items.Count == 1 ? "Done." : $"All {items.Count} are done.");
    }

    /// <summary>
    /// Copies or moves things of one computer (<paramref name="fromNode"/>) into a folder of a volume of another (<paramref name="toNode"/>; null is this machine);
    /// for a job (docs/ARCHITECTURE.md "The file manager", "Nodes"). MatDock's transfer mounts both volumes on one computer, so here MatOS carries the bytes: each
    /// file is read from the one and written in parts into the other (<see cref="UploadPartAsync"/>), a folder with everything in it. A name that is taken gets a
    /// free one, as within a computer. A move removes the thing on the old computer only when all of it arrived.
    /// </summary>
    public async Task RunAcrossAsync(IReadOnlyList<FileItem> items, long? fromNode, string toVolume, string toFolder, long? toNode, bool move, Action<string> log,
        CancellationToken ct = default)
    {
        var taken = (await ListAsync(toVolume, toFolder, ct, toNode) ?? throw new InvalidOperationException("The target folder does not exist (any more)."))
            .Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
        var failed = 0;
        var copied = new AcrossCount();
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var entry = await _volumes.StatAsync(item.Volume, item.Path, ct, fromNode);
            var target = VolumePaths.Combine(toFolder, FileBin.FreeName(VolumePaths.Leaf(item.Path), taken));
            taken.Add(VolumePaths.Leaf(target));
            log($"({i + 1}/{items.Count}) {(move ? "Moving" : "Copying")} {item.Volume}/{item.Path} to {toVolume}/{target} on the other computer ...");
            var error = entry is null
                ? "it is not there (any more)."
                : await CopyAcrossAsync(item.Volume, entry, fromNode, toVolume, target, toNode, copied, ct);
            if (error is null && move && await _volumes.DeleteFileAsync(item.Volume, item.Path, ct, fromNode) is { } left)
            {
                error = $"it was copied, but it could not be removed where it was: {left}";
            }

            if (error is null)
            {
                log("  done.");
            }
            else
            {
                failed++;
                log($"  not {(move ? "moved" : "copied")}: {error}");
            }
        }

        log($"{copied.Files} file{(copied.Files == 1 ? string.Empty : "s")} ({FormatBytes(copied.Bytes)}) went to the other computer.");
        if (failed > 0)
        {
            throw new InvalidOperationException($"{failed} of {items.Count} could not be {(move ? "moved" : "copied")}.");
        }

        log(items.Count == 1 ? "Done." : $"All {items.Count} are done.");
    }

    /// <summary>What went from one computer to the other so far.</summary>
    private sealed class AcrossCount
    {
        public int Files { get; set; }

        public long Bytes { get; set; }
    }

    /// <summary>One thing to another computer: a folder made there and everything in it, or a file in parts. The reason it failed, or null.</summary>
    private async Task<string?> CopyAcrossAsync(string fromVolume, VolumeEntry entry, long? fromNode, string toVolume, string target, long? toNode, AcrossCount count,
        CancellationToken ct)
    {
        if (!entry.IsFolder)
        {
            return await CopyFileAcrossAsync(fromVolume, entry, fromNode, toVolume, target, toNode, count, ct);
        }

        if (await _volumes.MakeFolderAsync(toVolume, target, ct, toNode) is { } notMade)
        {
            return notMade;
        }

        if (await _volumes.ListFilesAsync(fromVolume, entry.Path, ct, fromNode) is not { } inside)
        {
            return $"the folder {entry.Path} could not be read.";
        }

        foreach (var child in inside.Where(c => !(c.IsFolder && FileBin.IsInBin(c.Path)) && !c.Name.EndsWith(PartialSuffix, StringComparison.Ordinal)))
        {
            if (await CopyAcrossAsync(fromVolume, child, fromNode, toVolume, VolumePaths.Combine(target, child.Name), toNode, count, ct) is { } error)
            {
                return error.StartsWith(child.Path, StringComparison.Ordinal) ? error : $"{child.Path}: {error}";
            }
        }

        return null;
    }

    /// <summary>A file read from one computer and written in parts of <see cref="PartBytes"/> into the other. The reason it failed, or null.</summary>
    private async Task<string?> CopyFileAcrossAsync(string fromVolume, VolumeEntry entry, long? fromNode, string toVolume, string target, long? toNode, AcrossCount count,
        CancellationToken ct)
    {
        try
        {
            using var download = await _client.DownloadFileAsync(fromVolume, entry.Path, null, ct, fromNode);
            var total = download.Length ?? entry.Size;
            if (total > MaxFileBytes)
            {
                return $"a file of more than {MaxFileBytes / (1024L * 1024 * 1024)} GB is not copied.";
            }

            if (total == 0)
            {
                var empty = await UploadPartAsync(toVolume, target, 0, 0, overwrite: false, Stream.Null, 0, ct, toNode);
                count.Files++;
                return empty.Error;
            }

            var buffer = new byte[(int)Math.Min(PartBytes, total)];
            long offset = 0;
            while (offset < total)
            {
                var want = (int)Math.Min(buffer.Length, total - offset);
                var read = 0;
                while (read < want && await download.Body.ReadAsync(buffer.AsMemory(read, want - read), ct) is var n and > 0)
                {
                    read += n;
                }

                if (read < want)
                {
                    await _volumes.DeleteFileAsync(toVolume, PartialPath(target), ct, toNode);
                    return "the file got shorter while it was copied.";
                }

                using var part = new MemoryStream(buffer, 0, read, writable: false);
                var answer = await UploadPartAsync(toVolume, target, offset, total, overwrite: false, part, read, ct, toNode);
                if (answer.Error is { } error)
                {
                    return error;
                }

                offset += read;
            }

            count.Files++;
            count.Bytes += total;
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "A file of the volume {Volume} could not be copied to another computer", fromVolume);
            return VolumeService.Reason(ex);
        }
    }

    private static string FormatBytes(long bytes)
        => bytes switch
        {
            < 1024 => $"{bytes} B",
            < 1024L * 1024 => $"{bytes / 1024.0:0.#} KB",
            < 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024):0.#} MB",
            _ => $"{bytes / (1024.0 * 1024 * 1024):0.##} GB",
        };

    // ---------------------------------------------------------------- uploads in parts

    /// <summary>
    /// One part of an upload: the first part (<paramref name="offset"/> 0) starts the file under a name of its own (<see cref="PartialSuffix"/>), the next ones are
    /// added to its end, and the last one puts it in its place. A file that fits in one part is written in its place at once. A file of that name is replaced only when
    /// <paramref name="overwrite"/>; a part out of step (the file is not as long as <paramref name="offset"/>) is refused and the page starts again.
    /// </summary>
    public async Task<UploadPart> UploadPartAsync(string volume, string path, long offset, long total, bool overwrite, Stream content, long length, CancellationToken ct = default, long? node = null)
    {
        if (total < 0 || total > MaxFileBytes)
        {
            return new UploadPart(false, 0, $"A file of more than {MaxFileBytes / (1024L * 1024 * 1024)} GB is not taken.");
        }

        if (offset < 0 || length < 0 || offset + length > total)
        {
            return new UploadPart(false, 0, "The part does not fit the file.");
        }

        var partial = PartialPath(path);
        try
        {
            if (offset == 0)
            {
                if (await _volumes.StatAsync(volume, path, ct, node) is { } existing)
                {
                    if (existing.IsFolder)
                    {
                        return new UploadPart(false, 0, "A folder of that name is there.");
                    }

                    if (!overwrite)
                    {
                        return new UploadPart(false, 0, "A file of that name is there.");
                    }
                }

                if (length == total)
                {
                    var error = await _volumes.UploadAsync(volume, path, content, length, overwrite: true, ct, node);
                    return error is null ? new UploadPart(true, length, null) : new UploadPart(false, 0, error);
                }

                var started = await _volumes.UploadAsync(volume, partial, content, length, overwrite: true, ct, node);
                return started is null ? new UploadPart(false, length, null) : new UploadPart(false, 0, started);
            }

            var size = await _client.AppendFileAsync(volume, partial, content, length, ct, node);
            if (size != offset + length)
            {
                await _volumes.DeleteFileAsync(volume, partial, ct, node);
                return new UploadPart(false, 0, "The upload got out of step: start it again.");
            }

            if (size < total)
            {
                return new UploadPart(false, size.Value, null);
            }

            if (overwrite && await _volumes.StatAsync(volume, path, ct, node) is { IsFolder: false })
            {
                await _volumes.DeleteFileAsync(volume, path, ct, node);
            }

            var placed = await _volumes.MoveAsync(volume, partial, path, ct, node);
            return placed is null ? new UploadPart(true, size.Value, null) : new UploadPart(false, 0, placed);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "A part of an upload into the volume {Volume} was refused", volume);
            return new UploadPart(false, 0, VolumeService.Reason(ex));
        }
    }

    /// <summary>Where a file lies while its upload is not complete: <c>.name.matos-upload</c> in the same folder.</summary>
    public static string PartialPath(string path) => VolumePaths.Combine(VolumePaths.Parent(path), "." + VolumePaths.Leaf(path) + PartialSuffix);

    // ---------------------------------------------------------------- the bin

    /// <summary>What is in the bin of a volume, the newest first.</summary>
    public async Task<List<BinItem>> BinAsync(string volume, CancellationToken ct = default, long? node = null)
    {
        var folders = await _volumes.ListFilesAsync(volume, FileBin.Folder, ct, node) ?? [];
        var result = new List<BinItem>();
        foreach (var folder in folders.Where(f => f.IsFolder))
        {
            if (FileBin.ParseId(folder.Name) is not { } id)
            {
                continue;
            }

            var inside = await _volumes.ListFilesAsync(volume, folder.Path, ct, node) ?? [];
            if (inside.FirstOrDefault() is { } thing)
            {
                result.Add(new BinItem(folder.Name, thing.Name, thing.IsFolder, thing.Size, id.DeletedAt, id.Parent));
            }
        }

        return result.OrderByDescending(i => i.DeletedAt).ToList();
    }

    /// <summary>Puts things of a volume of MatOS into its bin (a rename, quick). Returns the reasons of those that were not.</summary>
    public async Task<List<string>> ToBinAsync(string volume, IReadOnlyList<string> paths, CancellationToken ct = default, long? node = null)
    {
        var problems = new List<string>();
        foreach (var path in paths)
        {
            var id = FileBin.NewId(DateTime.UtcNow, VolumePaths.Parent(path));
            // The folder of the thing in the bin first (and the bin with it): a move makes no folder.
            var error = await _volumes.MakeFolderAsync(volume, FileBin.ItemFolder(id), ct, node)
                ?? await _volumes.MoveAsync(volume, path, FileBin.ItemPath(id, VolumePaths.Leaf(path)), ct, node);
            if (error is not null)
            {
                await _volumes.DeleteFileAsync(volume, FileBin.ItemFolder(id), ct, node);
            }

            if (error is not null)
            {
                problems.Add($"{VolumePaths.Leaf(path)}: {error}");
            }
        }

        return problems;
    }

    /// <summary>Puts things of the bin back where they came from (a name that is taken there gets a number; a folder that is gone is made again).</summary>
    public async Task<List<string>> RestoreAsync(string volume, IReadOnlyList<string> ids, CancellationToken ct = default, long? node = null)
    {
        var problems = new List<string>();
        var items = (await BinAsync(volume, ct, node)).Where(i => ids.Contains(i.Id, StringComparer.Ordinal)).ToList();
        foreach (var item in items)
        {
            var parent = item.Parent ?? string.Empty;
            var taken = (await ListAsync(volume, parent, ct, node))?.Select(e => e.Name).ToHashSet(StringComparer.Ordinal);
            if (taken is null && parent.Length > 0)
            {
                // The folder it came from is gone: make it again.
                await Try(() => _client.MakeFolderAsync(volume, parent, ct, node));
                taken = [];
            }

            var target = VolumePaths.Combine(parent, FileBin.FreeName(item.Name, taken ?? []));
            var error = await _volumes.MoveAsync(volume, item.Path, target, ct, node);
            if (error is null)
            {
                await _volumes.DeleteFileAsync(volume, FileBin.ItemFolder(item.Id), ct, node);
            }
            else
            {
                problems.Add($"{item.Name}: {error}");
            }
        }

        return problems;
    }

    /// <summary>Deletes things for good (a job when a folder is among them): files and folders of a volume, or things of the bin.</summary>
    public async Task RunDeleteAsync(string volume, IReadOnlyList<string> paths, Action<string> log, CancellationToken ct = default, long? node = null)
    {
        var failed = 0;
        foreach (var path in paths)
        {
            log($"Deleting {volume}/{path} ...");
            if (await _volumes.DeleteFileAsync(volume, path, ct, node) is { } error)
            {
                failed++;
                log($"  not deleted: {error}");
            }
        }

        if (failed > 0)
        {
            throw new InvalidOperationException($"{failed} of {paths.Count} could not be deleted.");
        }

        log("Done.");
    }

    /// <summary>Empties the bin of a volume (or only the things named).</summary>
    public async Task RunEmptyBinAsync(string volume, IReadOnlyList<string>? ids, Action<string> log, CancellationToken ct = default, long? node = null)
    {
        var items = await BinAsync(volume, ct, node);
        var chosen = ids is null ? items : items.Where(i => ids.Contains(i.Id, StringComparer.Ordinal)).ToList();
        log(chosen.Count == 0 ? "The bin is empty." : $"Deleting {chosen.Count} thing{(chosen.Count == 1 ? string.Empty : "s")} of the bin of {volume} for good ...");
        await RunDeleteAsync(volume, chosen.Select(i => FileBin.ItemFolder(i.Id)).ToList(), log, ct, node);
    }

    // ---------------------------------------------------------------- reading

    public Task<EngineDownload> DownloadAsync(string volume, string path, string? range, CancellationToken ct = default, long? node = null) => _client.DownloadFileAsync(volume, path, range, ct, node);

    public Task<EngineDownload> ZipAsync(string volume, IReadOnlyList<string> paths, CancellationToken ct = default, long? node = null) => _client.ArchiveAsync(volume, paths, ct, node);

    private const string NameRule = "A name is one word or more, without / \\ or :.";

    private async Task<string?> Try(Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "MatDock refused a change of the file manager");
            return VolumeService.Reason(ex);
        }
    }
}

/// <summary>The jobs of the file manager: what may take long runs in the background, its progress in the log. Each on the computer of its volumes (<c>node</c>).</summary>
public static class FileJobs
{
    public static Func<JobContext, Task> Transfer(IReadOnlyList<FileItem> items, string toVolume, string toFolder, bool move, long? node = null)
        => ctx => ctx.Services.GetRequiredService<FileManagerService>().RunTransferAsync(items, toVolume, toFolder, move, ctx.Log, ctx.Cancellation, node);

    /// <summary>Copies or moves things from one computer to another (docs/ARCHITECTURE.md "The file manager").</summary>
    public static Func<JobContext, Task> TransferAcross(IReadOnlyList<FileItem> items, long? fromNode, string toVolume, string toFolder, long? toNode, bool move)
        => ctx => ctx.Services.GetRequiredService<FileManagerService>().RunAcrossAsync(items, fromNode, toVolume, toFolder, toNode, move, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> Delete(string volume, IReadOnlyList<string> paths, long? node = null)
        => ctx => ctx.Services.GetRequiredService<FileManagerService>().RunDeleteAsync(volume, paths, ctx.Log, ctx.Cancellation, node);

    public static Func<JobContext, Task> EmptyBin(string volume, IReadOnlyList<string>? ids, long? node = null)
        => ctx => ctx.Services.GetRequiredService<FileManagerService>().RunEmptyBinAsync(volume, ids, ctx.Log, ctx.Cancellation, node);
}
