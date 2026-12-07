using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Nodes;
using MatOS.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Volumes;

/// <summary>
/// What a volume is: a folder of Docker on this machine, a network share, a folder of this machine the person names (<see cref="Folder"/>: MatDock's kind
/// <c>folder</c>, a bind of the local driver, apiVersion 13), or something else (another driver).
/// </summary>
public enum VolumeKind
{
    Local,
    Smb,
    Nfs,
    Other,
    Folder,
}

/// <summary>
/// One volume as the pages show it (docs/ARCHITECTURE.md "Volumes and the file explorer"): what MatDock says of it, the app it belongs to and the apps that use it.
/// A password of a share is never here, only <see cref="HasPassword"/>.
/// </summary>
public sealed record VolumeView(
    string Name,
    VolumeKind Kind,
    string? Description,
    bool Ours,
    string? ManagedBy,
    InstalledApp? Owner,
    IReadOnlyList<string> Users,
    IReadOnlyList<string> Containers,
    long? SizeBytes,
    string? CreatedAt,
    string? Host,
    string? Share,
    string? Path,
    string? Username,
    string? Domain,
    string? Version,
    bool HasPassword,
    bool ReadOnly,
    string? Options,
    string? Stack = null)
{
    public bool InUse => Containers.Count > 0;

    /// <summary>The node the volume is on (MatDock's environment, docs/ARCHITECTURE.md "Nodes"); null is this machine.</summary>
    public long? Node { get; init; }

    /// <summary>The name of the node the volume is on, for the pages; null on this machine.</summary>
    public string? NodeName { get; init; }

    /// <summary>Where the files are, in one line (no secret in it).</summary>
    public string Address => Kind switch
    {
        VolumeKind.Smb => $@"\\{Host}\{Share}{(string.IsNullOrEmpty(Path) ? "" : "\\" + Path.Replace('/', '\\'))}",
        VolumeKind.Nfs => $"{Host}:/{Path}",
        VolumeKind.Folder => $"{Path} on {Computer(NodeName)}",
        VolumeKind.Local => Node is null ? "This machine" : NodeName ?? $"Node {Node}",
        _ => "Another driver",
    };

    public string KindLabel => LabelOf(Kind, NodeName);

    public static string LabelOf(VolumeKind kind) => LabelOf(kind, null);

    /// <summary>The kind in words; <paramref name="nodeName"/> names the computer of a local volume or a folder (null: this machine).</summary>
    public static string LabelOf(VolumeKind kind, string? nodeName) => kind switch
    {
        VolumeKind.Local => $"On {Computer(nodeName)}",
        VolumeKind.Smb => "Network share (SMB)",
        VolumeKind.Nfs => "Network share (NFS)",
        VolumeKind.Folder => $"A folder of {Computer(nodeName)}",
        _ => "Other",
    };

    /// <summary>The computer in a sentence: <c>this machine</c>, or the name of a node.</summary>
    public static string Computer(string? nodeName) => string.IsNullOrEmpty(nodeName) ? "this machine" : nodeName;

    /// <summary>A network share: its settings can change (MatDock makes it again), its files live elsewhere.</summary>
    public bool IsShare => Kind is VolumeKind.Smb or VolumeKind.Nfs;

    /// <summary>A folder of this machine the person named: its files are where they were, a volume only points there.</summary>
    public bool IsFolder => Kind == VolumeKind.Folder;
}

/// <summary>What the form of a volume saves. A blank <see cref="Password"/> keeps the stored one.</summary>
public sealed class VolumeInput
{
    public string Name { get; set; } = string.Empty;
    public VolumeKind Kind { get; set; } = VolumeKind.Local;
    public string? Description { get; set; }
    public string? Host { get; set; }
    public string? Share { get; set; }
    public string? Path { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? Domain { get; set; }
    public string? Version { get; set; }
    public bool ReadOnly { get; set; }
    public string? Options { get; set; }
}

/// <summary>One entry of a folder in the explorer.</summary>
public sealed record VolumeEntry(string Name, string Path, bool IsFolder, long Size, long Modified = 0)
{
    public FilePreview Preview => IsFolder ? FilePreview.None : VolumePaths.PreviewOf(Name);
}

/// <summary>
/// The volumes of MatOS and their files (docs/ARCHITECTURE.md "Volumes and the file explorer"). MatDock owns them (the rule "read and change through the
/// engines"): MatOS lists the volumes of its apps and its own, makes local volumes and network shares (SMB, NFS) with its mark, tests and changes a share and
/// removes one of its own that nothing uses; the explorer reads and writes the files through MatDock, which keeps every path inside the volume.
/// Failures come back as plain reasons.
/// </summary>
public sealed class VolumeService
{
    private readonly MatDockClient _client;
    private readonly MatDockEngine _engine;
    private readonly MatOSDbContext _db;
    private readonly CatalogService _catalog;
    private readonly ISecretProtector _protector;
    private readonly IMemoryCache _cache;
    private readonly string _prefix;
    private readonly NodeService _nodes;
    private readonly ILogger<VolumeService> _logger;

    public VolumeService(MatDockClient client, MatDockEngine engine, MatOSDbContext db, CatalogService catalog, ISecretProtector protector, IMemoryCache cache,
        Microsoft.Extensions.Options.IOptions<Configuration.MatOSOptions> options, NodeService nodes, ILogger<VolumeService> logger)
    {
        _logger = logger;
        _nodes = nodes;
        _prefix = options.Value.ProjectPrefix;
        _client = client;
        _engine = engine;
        _db = db;
        _catalog = catalog;
        _protector = protector;
        _cache = cache;
    }

    /// <summary>Whether volumes can be used now: MatDock answers with the volumes of its API (apiVersion 9).</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue("volumes:available", out bool known))
        {
            return known;
        }

        var available = false;
        if (await _engine.IsAvailableAsync(ct))
        {
            try
            {
                available = await _client.GetStatusAsync(ct) is { ApiVersion: >= MatDockClient.VolumesApiVersion };
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "MatDock did not say whether it has volumes");
                available = false;
            }
        }

        _cache.Set("volumes:available", available, TimeSpan.FromSeconds(available ? 60 : 10));
        return available;
    }

    /// <summary>Whether MatDock makes a volume of a folder of this machine (apiVersion 13): only then is "A folder of this machine" offered.</summary>
    public async Task<bool> CanMakeFoldersAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue("volumes:folders", out bool known))
        {
            return known;
        }

        var can = false;
        if (await IsAvailableAsync(ct))
        {
            try
            {
                can = await _client.GetStatusAsync(ct) is { ApiVersion: >= MatDockClient.FolderVolumesApiVersion };
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "MatDock did not say whether it makes folder volumes");
            }
        }

        _cache.Set("volumes:folders", can, TimeSpan.FromSeconds(can ? 60 : 10));
        return can;
    }

    /// <summary>
    /// Why the volumes of <paramref name="node"/> cannot be asked for now, or null (this machine always can): MatDock does not know the node, or it is not online,
    /// so a VM that is down never slows a page (MatDock would wait for SSH). docs/ARCHITECTURE.md "Nodes".
    /// </summary>
    public async Task<string?> NodeProblemAsync(long? node, CancellationToken ct = default)
    {
        if (node is null)
        {
            return null;
        }

        var found = await _nodes.FindAsync(node, ct);
        return found is null ? "MatDock does not know this node (any more)."
            : !found.IsOnline ? OfflineReason(found.Name, found.StatusText)
            : null;
    }

    /// <summary>What the pages say of a node that is not online: its volumes and files are not asked for.</summary>
    public static string OfflineReason(string node, string status)
        => $"{node} is not online ({status}): its volumes and files cannot be reached now. Settings, Nodes tests its connection.";

    /// <summary>The name of a node for the pages (null for this machine).</summary>
    public async Task<string?> NodeNameAsync(long? node, CancellationToken ct = default)
        => node is null ? null : await _nodes.NameOfAsync(node, ct);

    /// <summary>The installed apps on <paramref name="node"/> (null: this machine): the only ones a volume there can belong to or be chosen by.</summary>
    public static List<InstalledApp> AppsOn(IEnumerable<InstalledApp> apps, long? node) => apps.Where(a => a.NodeId == node).ToList();

    /// <summary>
    /// The volumes of this machine (or of <paramref name="node"/>) that concern MatOS: its own, those of its apps, and those its apps use. <paramref name="sizes"/>
    /// asks for the sizes (MatDock reads the disk); <paramref name="all"/> lists every other volume of the host too. Only the apps on that computer own a volume there.
    /// </summary>
    public async Task<List<VolumeView>> ListAsync(bool sizes, CancellationToken ct = default, bool all = false, long? node = null)
    {
        var apps = AppsOn(await _db.InstalledApps.AsNoTracking().ToListAsync(ct), node);
        var nodeName = await NodeNameAsync(node, ct);
        var volumes = (await _client.ListVolumesAsync(sizes, ct, node)).OfType<JsonObject>().Select(v => Parse(v, apps) with { Node = node, NodeName = nodeName }).ToList();
        return volumes
            .Where(v => all || v.Ours || v.Owner is not null || v.Containers.Any(c => AppOf(c, apps) is not null))
            .OrderBy(v => v.Owner is null ? 0 : 1)
            .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>One volume (of this machine or of <paramref name="node"/>), or null.</summary>
    public async Task<VolumeView?> GetAsync(string name, bool size, CancellationToken ct = default, long? node = null)
    {
        if (!VolumePaths.IsVolumeName(name))
        {
            return null;
        }

        var json = await _client.GetVolumeAsync(name, size, ct, node);
        return json is null ? null : Parse(json, AppsOn(await _db.InstalledApps.AsNoTracking().ToListAsync(ct), node)) with { Node = node, NodeName = await NodeNameAsync(node, ct) };
    }

    /// <summary>
    /// The volumes a data folder or an extra mount of an app may be put on: MatOS's own volumes (local or a share) first, then the volumes of this machine that no
    /// installed app owns (left over from an app that was removed, or made outside MatOS). The volumes of other apps are not offered: removing that app would
    /// take them along (copy one into a volume of MatOS first, on the page of the volume). The app's own volume is the default and not in this list. An app on
    /// another node chooses among the volumes of its node only (<paramref name="node"/>); an offline node offers none.
    /// </summary>
    public async Task<List<VolumeView>> ChoicesAsync(CancellationToken ct = default, long? node = null)
    {
        if (!await IsAvailableAsync(ct) || await NodeProblemAsync(node, ct) is not null)
        {
            return [];
        }

        try
        {
            return Choices(await ListAsync(sizes: false, ct, all: true, node), _prefix);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The volumes to choose from could not be listed");
            return [];
        }
    }

    /// <summary>
    /// The volumes a data folder may be put on (<see cref="ChoicesAsync"/>), from a list of all: MatOS's own that no app owns, then those an app of MatOS left behind
    /// (their compose project starts with <paramref name="prefix"/>, and the app is gone). Every other volume of the host (another project, an anonymous one) is not offered.
    /// </summary>
    public static List<VolumeView> Choices(IEnumerable<VolumeView> all, string prefix)
        => all.Where(v => v.Kind != VolumeKind.Other && v.Owner is null
                && (v.Ours || (v.ManagedBy is null && v.Stack is { } stack && stack.StartsWith(prefix + "-", StringComparison.Ordinal))))
            .OrderBy(v => v.Ours ? 0 : 1)
            .ThenBy(v => v.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Where <paramref name="app"/> keeps its data (the tab Storage of its page): every data folder on its own volume (<c>&lt;project&gt;_&lt;volume&gt;</c>) or the
    /// one chosen, then the further folders; each with its size and, when MatDock tells it (apiVersion 13), the free space of its disk. Everything is asked on the
    /// app's node (docs/ARCHITECTURE.md "Nodes"); a node that is not online is not asked (the rows have no volume then).
    /// </summary>
    public async Task<List<AppStorageRow>> StorageOfAsync(InstalledApp app, CatalogApp catalog, CancellationToken ct = default)
    {
        var values = AppVariables.Deserialize(catalog, app.VariablesJson, _protector);
        var reachable = await NodeProblemAsync(app.NodeId, ct) is null;
        var space = reachable && await CanMakeFoldersAsync(ct);
        var rows = new List<AppStorageRow>();
        async Task Add(CatalogFolder? folder, AppMount? mount, string name, bool own)
        {
            VolumeView? volume = null;
            (long Total, long Free)? disk = null;
            try
            {
                volume = reachable ? await GetAsync(name, size: true, ct, app.NodeId) : null;
                if (volume is not null && space)
                {
                    disk = await _client.GetVolumeSpaceAsync(name, ct, app.NodeId);
                }
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "The volume {Volume} of {App} could not be read", name, app.Slug);
            }

            rows.Add(new AppStorageRow(folder, mount, name, own, volume, disk?.Free, disk?.Total));
        }

        foreach (var folder in catalog.Folders)
        {
            var chosen = values.GetValueOrDefault(folder.Key);
            await Add(folder, null, string.IsNullOrEmpty(chosen) ? $"{app.ProjectName}_{folder.Volume}" : chosen, string.IsNullOrEmpty(chosen));
        }

        foreach (var mount in AppVariables.Mounts(values))
        {
            await Add(null, mount, mount.Volume, own: false);
        }

        return rows;
    }

    /// <summary>Whether a volume can be given to an app as it is (<see cref="Choices"/>); another one is copied first.</summary>
    public bool CanChoose(VolumeView volume) => Choices([volume], _prefix).Count == 1;

    /// <summary>The apps whose data folders or extra mounts are put on <paramref name="volume"/> of <paramref name="node"/> (their choice, whether they run or not).</summary>
    public async Task<List<InstalledApp>> AppsChoosingAsync(string volume, CancellationToken ct = default, long? node = null)
        => (await ChoicesByVolumeAsync(ct, node)).TryGetValue(volume, out var uses) ? uses.Select(u => u.App).DistinctBy(a => a.Id).ToList() : [];

    /// <summary>
    /// Which app put what on which volume (docs/ARCHITECTURE.md "Volumes and the file explorer"): the name of the volume → the apps with the data folder or the
    /// extra mount they keep there. Only the apps of <paramref name="node"/> (null: this machine): a volume of the same name on another computer is another volume.
    /// </summary>
    public async Task<Dictionary<string, List<VolumeUse>>> ChoicesByVolumeAsync(CancellationToken ct = default, long? node = null)
    {
        var result = new Dictionary<string, List<VolumeUse>>(StringComparer.Ordinal);
        foreach (var app in AppsOn(await _db.InstalledApps.AsNoTracking().ToListAsync(ct), node))
        {
            var catalog = _catalog.Get(app.CatalogId);
            if (catalog is null)
            {
                continue;
            }

            var variables = AppVariables.Deserialize(catalog, app.VariablesJson, _protector);
            foreach (var use in Uses(app, catalog, variables))
            {
                if (!result.TryGetValue(use.Volume, out var list))
                {
                    result[use.Volume] = list = [];
                }

                list.Add(use);
            }
        }

        return result;
    }

    /// <summary>What an app keeps on volumes of its choice: each chosen data folder and each extra mount.</summary>
    public static IEnumerable<VolumeUse> Uses(InstalledApp app, CatalogApp catalog, IReadOnlyDictionary<string, string> variables)
    {
        foreach (var (folder, volume) in AppVariables.Folders(catalog, variables))
        {
            var name = catalog.Folders.FirstOrDefault(f => f.Volume == folder)?.Name ?? folder;
            yield return new VolumeUse(app, volume, name, folder, null);
        }

        foreach (var mount in AppVariables.Mounts(variables))
        {
            yield return new VolumeUse(app, mount.Volume, $"{mount.Service}:{mount.Path}{(mount.ReadOnly ? " (read-only)" : string.Empty)}", null, mount);
        }
    }
    /// <summary>A rule of the form, before MatDock is asked: the name of a new volume, what the kind needs. Null when it is fine.</summary>
    public static string? Validate(VolumeInput input, bool isEdit)
    {
        if (!isEdit && !VolumePaths.IsOwnName(input.Name?.Trim()))
        {
            return "The name is lowercase letters, digits and . _ - (it starts with a letter or a digit, at most 63).";
        }

        if (input.Description is { Length: > 200 })
        {
            return "The description is at most 200 characters.";
        }

        switch (input.Kind)
        {
            case VolumeKind.Smb:
                if (string.IsNullOrWhiteSpace(input.Host) || string.IsNullOrWhiteSpace(input.Share))
                {
                    return "A network share needs the server and the name of the share.";
                }

                foreach (var value in new[] { input.Username, input.Password, input.Domain })
                {
                    if (value is not null && value.Contains(','))
                    {
                        return "User, password and domain must not contain a comma (a mount of a share cannot take it).";
                    }
                }

                break;
            case VolumeKind.Nfs:
                if (string.IsNullOrWhiteSpace(input.Host) || string.IsNullOrWhiteSpace(input.Path))
                {
                    return "An NFS share needs the server and the exported path.";
                }

                break;
            case VolumeKind.Folder:
                if (FolderProblem(input.Path) is { } folderProblem)
                {
                    return folderProblem;
                }

                if (input.ReadOnly)
                {
                    return "A folder of this machine is not read-only itself: say read-only where an app uses it.";
                }

                break;
            case VolumeKind.Local:
                break;
            default:
                return "Choose a volume on this machine, a folder of this machine, an SMB share or an NFS share.";
        }

        return null;
    }

    /// <summary>The places of this machine an app never gets as a folder: the system and Docker's own (MatDock refuses them too).</summary>
    public static readonly IReadOnlyList<string> SystemFolders =
        ["/bin", "/boot", "/dev", "/etc", "/lib", "/lib32", "/lib64", "/libx32", "/proc", "/root", "/run", "/sbin", "/snap", "/sys", "/usr", "/var/lib/containerd", "/var/lib/docker", "/var/run", "/var/snap/docker"];

    /// <summary>
    /// What is wrong with <paramref name="path"/> as a folder of this machine, or null: an absolute path without <c>..</c>, a comma, a quote or a control character,
    /// not <c>/</c> and not in a place of the system (<see cref="SystemFolders"/>). MatDock checks it again and tries it before it keeps the volume.
    /// </summary>
    public static string? FolderProblem(string? path)
    {
        var p = path?.Trim() ?? string.Empty;
        if (p.Length == 0)
        {
            return "Say which folder of this machine it is (/srv/photos, for example).";
        }

        if (!p.StartsWith('/') || p.Length > 255 || p.Any(c => char.IsControl(c) || c is ',' or '"' or '\'' or '\\') || p.Contains("//", StringComparison.Ordinal)
            || p.Split('/').Any(part => part is "." or ".."))
        {
            return "A folder of this machine is a path like /srv/photos: it starts with /, without .., a comma or a quote.";
        }

        var clean = p.TrimEnd('/');
        if (clean.Length == 0)
        {
            return "The whole disk of this machine cannot be a volume: choose a folder in it.";
        }

        if (SystemFolders.FirstOrDefault(f => clean == f || clean.StartsWith(f + "/", StringComparison.Ordinal)) is { } system)
        {
            return $"{system} belongs to the system of this machine: choose a folder of your own (/srv, /mnt, /home, /data …).";
        }

        // A folder that holds a place of the system (/var holds /var/lib/docker) would give the app that place too.
        if (SystemFolders.FirstOrDefault(f => f.StartsWith(clean + "/", StringComparison.Ordinal)) is { } inside)
        {
            return $"{clean} holds {inside}, a place of the system: choose a folder of your own (/srv, /mnt, /home, /data …).";
        }

        return null;
    }

    /// <summary>Makes a new volume with MatOS's mark, on this machine or on <paramref name="node"/>. Returns the reason it was refused, or null.</summary>
    public async Task<string?> CreateAsync(VolumeInput input, CancellationToken ct = default, long? node = null)
    {
        if (Validate(input, isEdit: false) is { } problem)
        {
            return problem;
        }

        try
        {
            var body = ToBody(input);
            body["name"] = input.Name.Trim();
            await _client.CreateVolumeAsync(body, ct, node);
            _logger.LogInformation("Made the volume {Volume} ({Kind}) on {Node}", input.Name.Trim(), input.Kind, await NodeNameAsync(node, ct) ?? NodeService.ThisMachine);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The volume {Volume} could not be made", input.Name);
            return Reason(ex);
        }
    }

    /// <summary>Changes a share of MatOS (MatDock makes it again with the same name; nothing may use it meanwhile). Returns the reason it was refused, or null.</summary>
    public async Task<string?> ChangeAsync(VolumeInput input, CancellationToken ct = default, long? node = null)
    {
        var stored = await GetAsync(input.Name, size: false, ct, node);
        if (stored is null)
        {
            return "The volume does not exist any more.";
        }

        if (!stored.Ours || !(stored.IsShare || stored.IsFolder))
        {
            return $"Only a network share or a folder of MatOS is changed; a volume on {VolumeView.Computer(stored.NodeName)} keeps its settings.";
        }

        if (stored.InUse)
        {
            return $"It is used by {string.Join(", ", stored.Users)}: stop {(stored.Users.Count == 1 ? "it" : "them")} first, then change the share.";
        }

        input.Kind = stored.Kind;
        if (Validate(input, isEdit: true) is { } problem)
        {
            return problem;
        }

        try
        {
            await _client.ReplaceVolumeAsync(input.Name, ToBody(input), stored.ManagedBy ?? Owner.Name, ct, node);
            _logger.LogInformation("Changed the volume {Volume} ({Kind})", input.Name, input.Kind);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The volume {Volume} could not be changed", input.Name);
            return Reason(ex);
        }
    }

    /// <summary>Tests the form as it is (a blank password of a saved share is taken from it), on the computer the volume is made on.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(VolumeInput input, bool isEdit, CancellationToken ct = default, long? node = null)
    {
        if (input.Kind == VolumeKind.Local && !isEdit)
        {
            return (true, "A local volume needs no test.");
        }

        if (Validate(input, isEdit) is { } problem)
        {
            return (false, problem);
        }

        try
        {
            if (input.Kind == VolumeKind.Local)
            {
                return await _client.TestVolumeAsync(input.Name, ct, node);
            }

            var body = ToBody(input);
            body["name"] = isEdit ? input.Name : null;
            return await _client.TestVolumeInputAsync(body, ct, node);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The test of the volume {Volume} failed", input.Name);
            return (false, Reason(ex));
        }
    }

    /// <summary>Tests a saved volume: mounted in a helper, listed and written to.</summary>
    public async Task<(bool Ok, string Message)> TestAsync(string name, CancellationToken ct = default, long? node = null)
    {
        try
        {
            return await _client.TestVolumeAsync(name, ct, node);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The test of the volume {Volume} failed", name);
            return (false, Reason(ex));
        }
    }

    /// <summary>Removes a volume of MatOS: never one an app uses or has chosen for a data folder. Returns the reason it was refused, or null.</summary>
    public async Task<string?> DeleteAsync(string name, CancellationToken ct = default, long? node = null)
    {
        var stored = await GetAsync(name, size: false, ct, node);
        if (stored is null)
        {
            return "The volume does not exist any more.";
        }

        if (!stored.Ours)
        {
            return "MatOS did not make this volume: it is not removed here.";
        }

        if (stored.InUse)
        {
            return $"It is in use by {string.Join(", ", stored.Users)}.";
        }

        if (await AppsChoosingAsync(name, ct, node) is { Count: > 0 } choosing)
        {
            return $"{string.Join(", ", choosing.Select(a => a.Name))} keep{(choosing.Count == 1 ? "s" : "")} a data folder there: choose another place on the app's page first.";
        }

        try
        {
            await _client.DeleteVolumeAsync(name, ct, node);
            _logger.LogInformation("Removed the volume {Volume}", name);
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The volume {Volume} could not be removed", name);
            return Reason(ex);
        }
    }

    // ---------------------------------------------------------------- the files (of a volume of this machine, or of a node: node)

    /// <summary>The entries of a folder, folders first; null when there is no such folder. Throws <see cref="InvalidOperationException"/> with the reason otherwise.</summary>
    public async Task<List<VolumeEntry>?> ListFilesAsync(string volume, string path, CancellationToken ct = default, long? node = null)
    {
        var answer = await _client.ListFilesAsync(volume, path, ct, node);
        if (answer is null)
        {
            return null;
        }

        return (answer["entries"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(e => e["name"]?.GetValue<string>() is { Length: > 0 } name
                ? new VolumeEntry(name, VolumePaths.Combine(path, name), e["isDirectory"]?.GetValue<bool>() == true, e["size"]?.GetValue<long>() ?? 0, e["modified"]?.GetValue<long>() ?? 0)
                : null)
            .Where(e => e is not null)
            .Select(e => e!)
            .OrderByDescending(e => e.IsFolder)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>What is at a path: a folder or a file with its size; null when there is nothing.</summary>
    public async Task<VolumeEntry?> StatAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => await _client.StatFileAsync(volume, path, ct, node) is { } e
            ? new VolumeEntry(VolumePaths.Leaf(path), path, e["isDirectory"]?.GetValue<bool>() == true, e["size"]?.GetValue<long>() ?? 0, e["modified"]?.GetValue<long>() ?? 0)
            : null;

    /// <summary>The beginning of a text file for the preview: the text, whether it was cut, whether it is not text at all.</summary>
    public async Task<(string Text, bool Truncated, bool Binary)> ReadTextAsync(string volume, string path, CancellationToken ct = default, long? node = null)
    {
        var answer = await _client.ReadFileAsync(volume, path, ct, node);
        return (answer?["content"]?.GetValue<string>() ?? string.Empty, answer?["truncated"]?.GetValue<bool>() == true, answer?["isBinary"]?.GetValue<bool>() == true);
    }

    public Task<EngineDownload> DownloadAsync(string volume, string path, CancellationToken ct = default, long? node = null) => _client.DownloadFileAsync(volume, path, ct, node);

    /// <summary>Writes an upload; <paramref name="overwrite"/> false refuses a file that exists. Returns the reason it was refused, or null.</summary>
    public async Task<string?> UploadAsync(string volume, string path, Stream content, long length, bool overwrite, CancellationToken ct = default, long? node = null)
        => await Try(volume, "upload", () => _client.UploadFileAsync(volume, path, content, length, overwrite, ct, node));

    public Task<string?> MakeFolderAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => Try(volume, "new folder", () => _client.MakeFolderAsync(volume, path, ct, node));

    public Task<string?> MoveAsync(string volume, string from, string to, CancellationToken ct = default, long? node = null)
        => Try(volume, "move", () => _client.MoveFileAsync(volume, from, to, ct, node));

    public Task<string?> DeleteFileAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => Try(volume, "delete", () => _client.DeleteFileAsync(volume, path, ct, node));

    private async Task<string?> Try(string volume, string what, Func<Task> action)
    {
        try
        {
            await action();
            return null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The {Operation} in the volume {Volume} was refused", what, volume);
            return Reason(ex);
        }
    }

    // ---------------------------------------------------------------- the API's words

    /// <summary>A volume as MatDock answers it, with the app it belongs to (its compose project) and the apps whose containers mount it.</summary>
    public static VolumeView Parse(JsonObject v, IReadOnlyList<InstalledApp> apps)
    {
        string? Text(string key) => v[key] is JsonValue value && value.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;
        bool Flag(string key) => v[key] is JsonValue value && value.TryGetValue<bool>(out var b) && b;
        var name = Text("name") ?? string.Empty;
        var kind = Text("kind") switch
        {
            "smb" => VolumeKind.Smb,
            "nfs" => VolumeKind.Nfs,
            "folder" => VolumeKind.Folder,
            "local" => VolumeKind.Local,
            _ => VolumeKind.Other,
        };
        var managedBy = Text("managedBy");
        var stack = Text("stack");
        var containers = (v["containers"] as JsonArray ?? []).Select(c => c?.GetValue<string>()).Where(c => !string.IsNullOrEmpty(c)).Select(c => c!).ToList();
        var owner = stack is null ? null : apps.FirstOrDefault(a => string.Equals(a.ProjectName, stack, StringComparison.Ordinal));
        var users = containers
            .Select(c => AppOf(c, apps)?.Name ?? c)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        long? size = v["sizeBytes"] is JsonValue sv && sv.TryGetValue<long>(out var bytes) ? bytes : null;
        return new VolumeView(
            name,
            kind,
            Text("description"),
            Owner.IsOurs(managedBy),
            managedBy,
            owner,
            users,
            containers,
            size,
            Text("createdAt"),
            kind == VolumeKind.Nfs ? Text("nfsServer") : Text("smbHost"),
            Text("smbShare"),
            kind switch { VolumeKind.Nfs => Text("nfsPath"), VolumeKind.Folder => Text("folderPath"), _ => Text("smbPath") },
            Text("smbUsername"),
            Text("smbDomain"),
            kind == VolumeKind.Nfs ? Text("nfsVersion") : Text("smbVersion"),
            Flag("hasSmbPassword"),
            Flag("readOnly"),
            Text("extraOptions"),
            stack);
    }

    /// <summary>The app a container belongs to by its name (<c>&lt;project&gt;-&lt;service&gt;</c>; the longest project wins).</summary>
    public static InstalledApp? AppOf(string container, IReadOnlyList<InstalledApp> apps)
        => apps.Where(a => a.ProjectName.Length > 0 && container.StartsWith(a.ProjectName + "-", StringComparison.Ordinal))
            .OrderByDescending(a => a.ProjectName.Length)
            .FirstOrDefault();

    private static JsonObject ToBody(VolumeInput input)
    {
        var body = new JsonObject
        {
            ["kind"] = input.Kind.ToString().ToLowerInvariant(),
            ["description"] = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description.Trim(),
            ["readOnly"] = input.ReadOnly,
            ["options"] = string.IsNullOrWhiteSpace(input.Options) ? null : input.Options.Trim(),
        };
        if (input.Kind == VolumeKind.Smb)
        {
            body["smbHost"] = input.Host?.Trim();
            body["smbShare"] = input.Share?.Trim();
            body["smbPath"] = input.Path?.Trim();
            body["smbUsername"] = string.IsNullOrWhiteSpace(input.Username) ? null : input.Username.Trim();
            body["smbPassword"] = string.IsNullOrEmpty(input.Password) ? null : input.Password;
            body["smbDomain"] = string.IsNullOrWhiteSpace(input.Domain) ? null : input.Domain.Trim();
            body["smbVersion"] = string.IsNullOrWhiteSpace(input.Version) ? null : input.Version.Trim();
        }
        else if (input.Kind == VolumeKind.Folder)
        {
            body["folderPath"] = input.Path?.Trim().TrimEnd('/');
        }
        else if (input.Kind == VolumeKind.Nfs)
        {
            body["nfsServer"] = input.Host?.Trim();
            body["nfsPath"] = input.Path?.Trim();
            body["nfsVersion"] = string.IsNullOrWhiteSpace(input.Version) ? null : input.Version.Trim();
        }

        return body;
    }

    /// <summary>The engine's message without "MatDock answered HTTP 409:" in front.</summary>
    public static string Reason(InvalidOperationException ex)
    {
        var message = ex.Message;
        var colon = message.IndexOf("HTTP ", StringComparison.Ordinal) is var i && i >= 0 ? message.IndexOf(": ", i, StringComparison.Ordinal) : -1;
        return colon > 0 ? message[(colon + 2)..] : message;
    }
}

/// <summary>
/// One place of an app's data for the tab Storage of its page: a data folder (<see cref="Folder"/>) on its own volume or a chosen one, or a further folder
/// (<see cref="Mount"/>); the volume as MatDock knows it (null when it is not there yet), and the disk it is on (MatDock apiVersion 13).
/// </summary>
public sealed record AppStorageRow(CatalogFolder? Folder, AppMount? Mount, string VolumeName, bool Own, VolumeView? Volume, long? FreeBytes, long? TotalBytes)
{
    public string Title => Folder?.Name ?? $"Further folder {Mount?.Path}";
}

/// <summary>What an app keeps on a volume of its choice: a data folder (<see cref="Folder"/>, the compose volume) or an extra mount (<see cref="Mount"/>).</summary>
public sealed record VolumeUse(InstalledApp App, string Volume, string What, string? Folder, AppMount? Mount);
