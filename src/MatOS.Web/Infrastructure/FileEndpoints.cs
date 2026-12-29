using System.Text.Json.Serialization;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Nodes;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The file manager over HTTP (docs/ARCHITECTURE.md "The file manager"), for js/files.js; administrators only, every change with the anti-forgery token of the page.
/// Every path is taken apart by <see cref="VolumePaths"/> here and checked again by MatDock where the files are. Reading answers JSON or the bytes of a file; quick
/// changes answer at once, long ones with the job that does them (<c>{job}</c>, the page follows <c>/api/jobs/{id}/log</c>).
/// Every call names the computer of its volumes with <c>?node=&lt;id&gt;</c> (MatDock's environment, docs/ARCHITECTURE.md "Nodes"; none: this machine): a node
/// that is not online is not asked (409 with the reason), and a copy or a move stays on one computer.
/// The app on a phone has the same endpoints at <c>/api/apps/v1/files</c>, signed in by the key of its device (<see cref="AppApi"/>): <see cref="MapFiles"/> is both.
/// </summary>
public static class FileEndpoints
{
    private const string Base = "/api/files";

    /// <summary>The largest picture the preview shows inline (a bigger one is downloaded).</summary>
    public const long MaxImageBytes = 25L * 1024 * 1024;

    public sealed record ItemBody(string? Volume, string? Path);

    public sealed record FolderBody(string? Volume, string? Folder, string? Name);

    public sealed record RenameBody(string? Volume, string? Path, string? Name);

    /// <summary>What to copy or move and where; <c>toNode</c> names another computer (<c>0</c> is this machine, a number a node), none the computer of <c>?node=</c>.</summary>
    public sealed record TransferBody(List<ItemBody>? Items, string? ToVolume, string? ToFolder, bool Move, string? ToNode = null);

    public sealed record DeleteBody(string? Volume, List<string>? Paths, bool Forever);

    public sealed record BinBody(string? Volume, List<string>? Ids);

    /// <summary>Why something was not done: <c>error</c> for the page, the same sentence as <c>message</c> for the app (every refusal of its interface has one).</summary>
    public sealed record FileRefusal(string Error)
    {
        public string Message => Error;
    }

    /// <summary>The endpoints of the page Files: the cookie of an administrator, and the anti-forgery token of the page with every change.</summary>
    public static void MapFilesApi(this WebApplication app)
        => MapFiles(app.MapGroup(Base).RequireAuthorization("AdminOnly").AddEndpointFilter(async (context, next) =>
            HttpMethods.IsGet(context.HttpContext.Request.Method) || await ValidAsync(context.HttpContext)
                ? await next(context)
                : Results.BadRequest(new FileRefusal("The page is too old: open it again."))));

    /// <summary>The endpoints themselves, for a group that says who may call them.</summary>
    public static void MapFiles(RouteGroupBuilder api)
    {
        // The places as the view "Apps" of Files groups them, and the computers to switch between (none when there is only this one).
        api.MapGet("/places", async (long? node, FileManagerService files, VolumeService volumes, NodeService nodes, CancellationToken ct) =>
        {
            if (!await files.IsAvailableAsync(ct))
            {
                return Unavailable();
            }

            var computers = FileGroups.Computers(await nodes.ChoicesAsync(ct), node).Select(c => new { node = c.Node, name = c.Name, online = c.Online, status = c.Status, current = c.Current });
            if (await volumes.NodeProblemAsync(node, ct) is { } problem)
            {
                return Results.Json(new { computers, problem, groups = Array.Empty<object>() });
            }

            return Results.Json(new
            {
                computers,
                groups = FileGroups.ByApp(await files.RootsAsync(ct, node)).Select(g => new
                {
                    key = g.Key,
                    kind = g.Kind.ToString().ToLowerInvariant(),
                    name = g.Name,
                    app = g.App?.Id,
                    places = g.Places.Select(place => RootDto(place.Root)),
                }),
            });
        });

        api.MapGet("/roots", async (long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!await files.IsAvailableAsync(ct))
            {
                return Unavailable();
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            return Results.Json((await files.RootsAsync(ct, node)).Select(RootDto));
        });

        api.MapGet("/list", async (string? volume, string? path, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(volume) || VolumePaths.Normalize(path) is not { } folder || FileBin.IsInBin(folder))
            {
                return Results.BadRequest(new FileRefusal("Not a folder of a volume."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            try
            {
                var root = await files.RootAsync(volume!, ct, node);
                if (root is null)
                {
                    return Results.NotFound(new FileRefusal("The volume does not exist (any more)."));
                }

                var entries = await files.ListAsync(volume!, folder, ct, node);
                return entries is null
                    ? Results.NotFound(new FileRefusal("This folder does not exist (any more)."))
                    : Results.Json(new { volume, path = folder, node, root = RootDto(root), entries = entries.Select(EntryDto) });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new FileRefusal(VolumeService.Reason(ex)), statusCode: StatusCodes.Status502BadGateway);
            }
        });

        api.MapGet("/search", async (string? volume, string? path, string? q, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(volume) || VolumePaths.Normalize(path) is not { } folder || string.IsNullOrWhiteSpace(q) || q.Length > 100)
            {
                return Results.BadRequest(new FileRefusal("Type what to look for (at most 100 characters)."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            try
            {
                var (entries, more) = await files.SearchAsync(volume!, folder, q.Trim(), ct, node);
                return Results.Json(new { volume, path = folder, more, entries = entries.Select(EntryDto) });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new FileRefusal(VolumeService.Reason(ex)), statusCode: StatusCodes.Status502BadGateway);
            }
        });

        api.MapGet("/text", async (string? volume, string? path, long? node, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(volume) || VolumePaths.Normalize(path) is not { Length: > 0 } file)
            {
                return Results.BadRequest(new FileRefusal("Not a file of a volume."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            try
            {
                var (text, truncated, binary) = await volumes.ReadTextAsync(volume!, file, ct, node);
                return Results.Json(new { text = binary ? null : text, truncated, binary });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new FileRefusal(VolumeService.Reason(ex)), statusCode: StatusCodes.Status502BadGateway);
            }
        });

        // The bytes of a file: ?inline=true shows a picture, a PDF, a video or a sound in the page (never run as a page of MatOS), else an attachment. A Range
        // (a video that seeks) is passed on to MatDock.
        api.MapGet("/file", async (HttpContext http, string? volume, string? path, bool? inline, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(volume) || VolumePaths.Normalize(path) is not { Length: > 0 } file)
            {
                return Results.NotFound(new FileRefusal("This file does not exist (any more)."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            VolumeEntry? entry;
            try
            {
                entry = await volumes.StatAsync(volume!, file, ct, node);
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new FileRefusal(VolumeService.Reason(ex)), statusCode: StatusCodes.Status403Forbidden);
            }

            if (entry is not { IsFolder: false })
            {
                return Results.NotFound(new FileRefusal("This file does not exist (any more)."));
            }

            var type = inline == true ? VolumePaths.InlineType(entry.Name) : null;
            if (type is not null && VolumePaths.PreviewOf(entry.Name) == FilePreview.Image && entry.Size > MaxImageBytes)
            {
                type = null;
            }

            var range = http.Request.Headers.Range.ToString();
            var download = await files.DownloadAsync(volume!, file, string.IsNullOrEmpty(range) ? null : range, ct, node);
            http.Response.RegisterForDispose(download);
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.AcceptRanges = "bytes";
            // A picture or a sound can never run as a page; a PDF needs the browser's viewer, which a sandbox stops: it gets a policy that allows nothing else.
            http.Response.Headers.ContentSecurityPolicy = type == "application/pdf"
                ? "default-src 'none'; object-src 'self'; style-src 'unsafe-inline'; img-src 'self' data:"
                : "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; media-src 'self'; sandbox";
            if (download.Partial)
            {
                http.Response.StatusCode = StatusCodes.Status206PartialContent;
                http.Response.Headers.ContentRange = download.ContentRange;
            }

            http.Response.ContentType = type ?? "application/octet-stream";
            if (download.Length is { } length)
            {
                http.Response.ContentLength = length;
            }

            http.Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = AsciiName(entry.Name), DispositionType = type is null ? "attachment" : "inline" }
                + "; filename*=UTF-8''" + Uri.EscapeDataString(entry.Name);
            await download.Body.CopyToAsync(http.Response.Body, ct);
            return Results.Empty;
        });

        // Files and folders of one folder as a zip, made as it streams.
        api.MapGet("/zip", async (HttpContext http, string? volume, [FromQuery] string[]? path, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            var paths = (path ?? []).Select(VolumePaths.Normalize).ToList();
            if (!VolumePaths.IsVolumeName(volume) || paths.Count == 0 || paths.Any(p => string.IsNullOrEmpty(p) || FileBin.IsInBin(p!))
                || paths.Select(p => VolumePaths.Parent(p!)).Distinct().Count() != 1)
            {
                return Results.BadRequest(new FileRefusal("Choose files and folders of one folder."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            EngineZip zip;
            try
            {
                zip = new EngineZip(await files.ZipAsync(volume!, paths!, ct, node));
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new FileRefusal(VolumeService.Reason(ex)), statusCode: StatusCodes.Status502BadGateway);
            }

            http.Response.RegisterForDispose(zip.Download);
            var name = (paths.Count == 1 ? VolumePaths.Leaf(paths[0]!) : VolumePaths.Parent(paths[0]!) is { Length: > 0 } parent ? VolumePaths.Leaf(parent) : volume!) + ".zip";
            http.Response.ContentType = "application/zip";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            http.Response.Headers.ContentDisposition = new System.Net.Mime.ContentDisposition { FileName = AsciiName(name), DispositionType = "attachment" }
                + "; filename*=UTF-8''" + Uri.EscapeDataString(name);
            await zip.Download.Body.CopyToAsync(http.Response.Body, ct);
            return Results.Empty;
        });

        // One part of an upload (the page sends a file in parts of FileManagerService.PartBytes): ?offset of this part, ?total of the file.
        api.MapPut("/upload", async (HttpContext http, string? volume, string? path, long? offset, long? total, bool? overwrite, long? node,
            FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(volume) || VolumePaths.Normalize(path) is not { Length: > 0 } file || FileBin.IsInBin(file)
                || VolumePaths.Name(VolumePaths.Leaf(file)) is null || http.Request.ContentLength is not { } length || length > FileManagerService.PartBytes)
            {
                return Results.BadRequest(new FileRefusal("Not a name a file can have, or the part is too large."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            var part = await files.UploadPartAsync(volume!, file, offset ?? 0, total ?? length, overwrite == true, http.Request.Body, length, ct, node);
            return part.Error is null
                ? Results.Json(new { done = part.Done, size = part.Size })
                : Results.Json(new FileRefusal(part.Error), statusCode: part.Error.Contains("is there", StringComparison.Ordinal) ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest);
        }).WithMetadata(new RequestSizeLimitAttribute(FileManagerService.PartBytes + 1024 * 1024));

        api.MapPost("/folder", async (FolderBody body, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(body.Volume) || VolumePaths.Normalize(body.Folder) is not { } folder || FileBin.IsInBin(folder))
            {
                return Results.BadRequest(new FileRefusal("Not a folder of a volume."));
            }

            return await NodeRefusalAsync(node, volumes, ct) ?? Answer(await files.MakeFolderAsync(body.Volume!, folder, body.Name ?? string.Empty, ct, node));
        });

        api.MapPost("/rename", async (RenameBody body, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(body.Volume) || VolumePaths.Normalize(body.Path) is not { Length: > 0 } path || FileBin.IsInBin(path))
            {
                return Results.BadRequest(new FileRefusal("Choose what to rename."));
            }

            return await NodeRefusalAsync(node, volumes, ct) ?? Answer(await files.RenameAsync(body.Volume!, path, body.Name ?? string.Empty, ct, node));
        });

        // Copy or move: within one volume at once (a rename, or a copy of files); between volumes and a copy of a folder as a job, on the computer of ?node=. To another
        // computer (toNode) always as a job: MatOS carries the bytes from the one to the other (FileManagerService.RunAcrossAsync).
        api.MapPost("/transfer", async (TransferBody body, long? node, FileManagerService files, VolumeService volumes, JobService jobs,
            CancellationToken ct) =>
        {
            var items = (body.Items ?? []).Select(i => VolumePaths.IsVolumeName(i.Volume) && VolumePaths.Normalize(i.Path) is { Length: > 0 } p && !FileBin.IsInBin(p) ? new FileItem(i.Volume!, p) : null).ToList();
            if (items.Count == 0 || items.Count > 1000 || items.Any(i => i is null) || !VolumePaths.IsVolumeName(body.ToVolume)
                || VolumePaths.Normalize(body.ToFolder) is not { } toFolder || FileBin.IsInBin(toFolder))
            {
                return Results.BadRequest(new FileRefusal("Choose what to copy or move, and where."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            var chosen = items.Select(i => i!).ToList();
            if (ComputerOf(body.ToNode, node) is not { } across)
            {
                return Results.BadRequest(new FileRefusal("Choose a computer to copy or move to."));
            }

            if (across.Other)
            {
                return await AcrossAsync(body, chosen, toFolder, node, across.Node, files, volumes, jobs, ct);
            }

            if (chosen.Any(i => i.Volume == body.ToVolume && VolumePaths.IsInside(toFolder, i.Path)))
            {
                return Results.BadRequest(new FileRefusal("A folder cannot go into itself."));
            }

            var roots = new Dictionary<string, FileRoot?>(StringComparer.Ordinal);
            foreach (var name in chosen.Select(i => i.Volume).Append(body.ToVolume!).Distinct(StringComparer.Ordinal))
            {
                roots[name] = await files.RootAsync(name, ct, node);
            }

            if (roots.Values.Any(r => r is null))
            {
                return Results.NotFound(new FileRefusal("A volume does not exist (any more) on this computer: files are copied and moved between volumes of one computer only."));
            }

            if (!roots[body.ToVolume!]!.Writable || (body.Move && chosen.Any(i => !roots[i.Volume]!.Writable)))
            {
                return Results.BadRequest(new FileRefusal("A read-only share cannot be changed."));
            }

            // A folder is known by the page's list: the job decides by the volumes and asks MatDock for a folder only when it copies within one.
            var folders = new HashSet<string>(StringComparer.Ordinal);
            if (!body.Move && chosen.All(i => i.Volume == body.ToVolume))
            {
                foreach (var item in chosen)
                {
                    if ((await files.ListAsync(item.Volume, VolumePaths.Parent(item.Path), ct, node))?.FirstOrDefault(e => e.Path == item.Path) is { IsFolder: true })
                    {
                        folders.Add(item.Path);
                    }
                }
            }

            if (FileManagerService.NeedsJob(chosen, body.ToVolume!, body.Move, i => folders.Contains(i.Path)))
            {
                var title = $"{(body.Move ? "Move" : "Copy")} {(chosen.Count == 1 ? VolumePaths.Leaf(chosen[0].Path) : $"{chosen.Count} items")} to {body.ToVolume}/{toFolder}{await OnAsync(node, volumes, ct)}";
                var job = await jobs.EnqueueAsync(JobKind.Files, title, null, FileJobs.Transfer(chosen, body.ToVolume!, toFolder, body.Move, node), ct);
                return Results.Json(new { job });
            }

            var problems = await files.MoveOrCopyAsync(body.ToVolume!, chosen.Select(i => i.Path).ToList(), toFolder, body.Move, ct, node);
            return Results.Json(new { done = true, problems });
        });

        // Delete: into the bin of a volume of MatOS (a rename, at once), or for good: files at once, a folder as a job.
        api.MapPost("/delete", async (DeleteBody body, long? node, FileManagerService files, VolumeService volumes, JobService jobs, CancellationToken ct) =>
        {
            var paths = (body.Paths ?? []).Select(VolumePaths.Normalize).ToList();
            if (!VolumePaths.IsVolumeName(body.Volume) || paths.Count == 0 || paths.Count > 1000 || paths.Any(p => string.IsNullOrEmpty(p) || FileBin.IsInBin(p!)))
            {
                return Results.BadRequest(new FileRefusal("Choose what to delete."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            var root = await files.RootAsync(body.Volume!, ct, node);
            if (root is null || !root.Writable)
            {
                return Results.BadRequest(new FileRefusal(root is null ? "The volume does not exist (any more)." : "A read-only share cannot be changed."));
            }

            var chosen = paths.Select(p => p!).ToList();
            if (root.HasBin && !body.Forever)
            {
                var problems = await files.ToBinAsync(body.Volume!, chosen, ct, node);
                return Results.Json(new { done = true, bin = true, problems });
            }

            var anyFolder = false;
            foreach (var path in chosen)
            {
                anyFolder |= await volumes.StatAsync(body.Volume!, path, ct, node) is { IsFolder: true };
            }

            if (anyFolder || chosen.Count > 20)
            {
                var job = await jobs.EnqueueAsync(JobKind.Files, $"Delete {(chosen.Count == 1 ? VolumePaths.Leaf(chosen[0]) : $"{chosen.Count} items")} of {body.Volume}{await OnAsync(node, volumes, ct)}", null,
                    FileJobs.Delete(body.Volume!, chosen, node), ct);
                return Results.Json(new { job });
            }

            var failed = new List<string>();
            foreach (var path in chosen)
            {
                if (await volumes.DeleteFileAsync(body.Volume!, path, ct, node) is { } error)
                {
                    failed.Add($"{VolumePaths.Leaf(path)}: {error}");
                }
            }

            return Results.Json(new { done = true, problems = failed });
        });

        api.MapGet("/bin", async (string? volume, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(volume))
            {
                return Results.BadRequest(new FileRefusal("Not a volume."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            try
            {
                var items = await files.BinAsync(volume!, ct, node);
                return Results.Json(new
                {
                    volume,
                    items = items.Select(i => new { id = i.Id, name = i.Name, folder = i.IsFolder, size = i.Size, deletedAt = i.DeletedAt, origin = i.Origin }),
                });
            }
            catch (InvalidOperationException ex)
            {
                return Results.Json(new FileRefusal(VolumeService.Reason(ex)), statusCode: StatusCodes.Status502BadGateway);
            }
        });

        api.MapPost("/bin/restore", async (BinBody body, long? node, FileManagerService files, VolumeService volumes, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(body.Volume) || body.Ids is not { Count: > 0 } ids || ids.Any(id => FileBin.ParseId(id) is null))
            {
                return Results.BadRequest(new FileRefusal("Choose what to put back."));
            }

            return await NodeRefusalAsync(node, volumes, ct) ?? Results.Json(new { done = true, problems = await files.RestoreAsync(body.Volume!, ids, ct, node) });
        });

        api.MapPost("/bin/empty", async (BinBody body, long? node, VolumeService volumes, JobService jobs, CancellationToken ct) =>
        {
            if (!VolumePaths.IsVolumeName(body.Volume) || (body.Ids is { } ids && ids.Any(id => FileBin.ParseId(id) is null)))
            {
                return Results.BadRequest(new FileRefusal("Not a bin."));
            }

            if (await NodeRefusalAsync(node, volumes, ct) is { } refused)
            {
                return refused;
            }

            var on = await OnAsync(node, volumes, ct);
            var job = await jobs.EnqueueAsync(JobKind.Files, body.Ids is null ? $"Empty the bin of {body.Volume}{on}" : $"Delete {body.Ids.Count} of the bin of {body.Volume}{on} for good", null,
                FileJobs.EmptyBin(body.Volume!, body.Ids, node), ct);
            return Results.Json(new { job });
        });
    }

    /// <summary>
    /// The answer when the volumes of <paramref name="node"/> cannot be asked for (MatDock does not know it, or it is not online: a VM that is down would keep the
    /// request waiting for SSH); null for this machine and a node that is online.
    /// </summary>
    private static async Task<IResult?> NodeRefusalAsync(long? node, VolumeService volumes, CancellationToken ct)
        => await volumes.NodeProblemAsync(node, ct) is { } problem ? Results.Json(new FileRefusal(problem), statusCode: StatusCodes.Status409Conflict) : null;

    /// <summary>" on &lt;node&gt;" for the title of a job on a node, empty on this machine.</summary>
    /// <summary>
    /// The computer <c>toNode</c> names (<c>0</c> this machine, a number a node) and whether it is another than that of <c>?node=</c>; none named is the same one.
    /// Null when it is no computer at all.
    /// </summary>
    public static (bool Other, long? Node)? ComputerOf(string? toNode, long? node)
    {
        var text = toNode?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return (false, node);
        }

        if (!long.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id))
        {
            return null;
        }

        long? to = id == 0 ? null : id;
        return (to != node, to);
    }

    /// <summary>Copy or move to another computer: both computers online, the volumes there, the target writable, then a job.</summary>
    private static async Task<IResult> AcrossAsync(TransferBody body, List<FileItem> chosen, string toFolder, long? node, long? toNode, FileManagerService files,
        VolumeService volumes, JobService jobs, CancellationToken ct)
    {
        if (await NodeRefusalAsync(toNode, volumes, ct) is { } refused)
        {
            return refused;
        }

        foreach (var name in chosen.Select(i => i.Volume).Distinct(StringComparer.Ordinal))
        {
            if (await files.RootAsync(name, ct, node) is not { } from)
            {
                return Results.NotFound(new FileRefusal($"The volume {name} does not exist (any more)."));
            }

            if (body.Move && !from.Writable)
            {
                return Results.BadRequest(new FileRefusal("A read-only share cannot be changed: copy it instead."));
            }
        }

        if (await files.RootAsync(body.ToVolume!, ct, toNode) is not { } to)
        {
            return Results.NotFound(new FileRefusal($"The volume {body.ToVolume} does not exist (any more) on that computer."));
        }

        if (!to.Writable)
        {
            return Results.BadRequest(new FileRefusal("A read-only share cannot be changed."));
        }

        var title = $"{(body.Move ? "Move" : "Copy")} {(chosen.Count == 1 ? VolumePaths.Leaf(chosen[0].Path) : $"{chosen.Count} items")}{await OnAsync(node, volumes, ct)} to {body.ToVolume}/{toFolder}"
                    + (toNode is null ? " on this machine" : await OnAsync(toNode, volumes, ct));
        var job = await jobs.EnqueueAsync(JobKind.Files, title, null, FileJobs.TransferAcross(chosen, node, body.ToVolume!, toFolder, toNode, body.Move), ct);
        return Results.Json(new { job });
    }

    private static async Task<string> OnAsync(long? node, VolumeService volumes, CancellationToken ct)
        => await volumes.NodeNameAsync(node, ct) is { } name ? " on " + name : string.Empty;

    private static IResult Unavailable()
        => Results.Json(new FileRefusal("Files cannot be shown right now: MatDock does not answer or is not up to date (Settings, Engines)."), statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult Answer(string? error) => error is null ? Results.Json(new { done = true }) : Results.Json(new FileRefusal(error), statusCode: StatusCodes.Status409Conflict);

    private static object RootDto(FileRoot r) => new
    {
        name = r.Name,
        kind = r.Volume.Kind.ToString().ToLowerInvariant(),
        label = r.Volume.KindLabel,
        description = r.Volume.Description,
        app = r.Volume.Owner?.Name,
        stack = r.Volume.Stack,
        group = FileGroups.KeyOf(r.Volume),
        shortName = FileGroups.ShortName(r.Name, r.Volume.Stack),
        ours = r.Volume.Ours,
        share = r.Volume.IsShare,
        hasBin = r.HasBin,
        writable = r.Writable,
        warning = r.Warning,
        node = r.Volume.Node,
    };

    private static object EntryDto(VolumeEntry e) => new
    {
        name = e.Name,
        path = e.Path,
        folder = e.IsFolder,
        size = e.Size,
        modified = e.Modified,
        preview = e.IsFolder ? "none" : e.Preview.ToString().ToLowerInvariant(),
    };

    /// <summary>The name of a file in the old form of the header (ASCII only); the full name goes into <c>filename*</c>.</summary>
    private static string AsciiName(string name)
    {
        var ascii = new string(name.Select(c => c is >= ' ' and < (char)127 && c != '"' && c != '\\' ? c : '_').ToArray());
        return ascii.Length == 0 ? "file" : ascii;
    }

    private static async Task<bool> ValidAsync(HttpContext http)
    {
        try
        {
            await http.RequestServices.GetRequiredService<IAntiforgery>().ValidateRequestAsync(http);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }

    /// <summary>The answer of a zip, kept to dispose of it with the response.</summary>
    private sealed record EngineZip(MatOS.Core.Engines.EngineDownload Download);
}
