using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Volumes;

namespace MatOS.Web.Support;

/// <summary>
/// Where an app keeps its data (docs/ARCHITECTURE.md "Volumes and the file explorer") for <c>_DataFolders</c>: every volume the app makes (the data folders of its
/// entry and every other volume of its compose file), what is chosen now (by its key; empty is the app's own new volume), the volumes each can go on, and the
/// extra mounts the person added. Used by the install form and by the app's page Data folders. An app on another node (<see cref="NodeName"/>) chooses among the
/// volumes of its node (docs/ARCHITECTURE.md "Nodes"): the choices are of that node, a new share or folder is made there.
/// </summary>
public sealed record DataFoldersView(
    CatalogApp App,
    IReadOnlyDictionary<string, string?> Values,
    IReadOnlyList<VolumeView> Choices,
    IReadOnlyList<MountInput> Mounts,
    string? NodeName = null,
    bool CanMakeFolders = false)
{
    /// <summary>The computer the volumes are on, in a sentence: <c>this machine</c> or the node's name.</summary>
    public string Here => VolumeView.Computer(NodeName);

    /// <summary>The value of a choice that opens the form of a new network share (the page's script; without it the server says to make the share first).</summary>
    public const string NewShare = "+new-share";

    /// <summary>The value of a choice that opens the same form for a folder of this machine (MatDock apiVersion 13).</summary>
    public const string NewFolder = "+new-folder";

    /// <summary>A choice that is a form to fill first, not a volume.</summary>
    public static bool IsNew(string? value) => value is NewShare or NewFolder;

    public IReadOnlyList<CatalogFolder> Folders => App.Folders;

    /// <summary>The services a further folder can be added to: the web service first.</summary>
    public IReadOnlyList<string> Services
        => (App.ServiceNames.Count > 0 ? App.ServiceNames : App.Ui?.Service is { } ui ? [ui] : [])
            .OrderBy(s => s == App.Ui?.Service ? 0 : 1).ToList();

    /// <summary>The volumes of MatOS among the choices (local and shares).</summary>
    public IEnumerable<VolumeView> Ours => Choices.Where(v => v.Ours);

    /// <summary>The other volumes of this machine no app owns.</summary>
    public IEnumerable<VolumeView> Others => Choices.Where(v => !v.Ours);

    /// <summary>The services and paths a folder is mounted at (<c>/storage/photos (web)</c>).</summary>
    public static string MountsOf(CatalogFolder folder)
        => string.Join(", ", folder.Mounts.Select(m => m.Split(':', 2) is { Length: 2 } p ? $"{p[1]} ({p[0]})" : m));

    /// <summary>One line on a volume for the list of choices.</summary>
    public static string Label(VolumeView volume)
        => volume.Name + (volume.IsShare || volume.IsFolder ? $" – {volume.Address}" : $" – on {VolumeView.Computer(volume.NodeName)}") + (volume.ReadOnly ? ", read-only" : string.Empty)
           + (string.IsNullOrEmpty(volume.Description) ? string.Empty : $" ({volume.Description})");

    /// <summary>The hint under a folder: what it is for, where it is inside the app, and a word on a database.</summary>
    public static string Hint(CatalogFolder folder)
        => (folder.Purpose is null ? string.Empty : folder.Purpose + " ") + $"Inside the app: {MountsOf(folder)}" + (folder.ReadOnly ? ", read-only." : ".")
           + (folder.WantsLocalDisk ? " Keep a database on this machine: on a network share it is slow or breaks." : string.Empty);

    /// <summary>The rows of the further folders: the ones there are, and one empty row to add another.</summary>
    public IReadOnlyList<MountInput> Rows => Mounts.Append(new MountInput { Service = Services.FirstOrDefault() }).ToList();
}

/// <summary>
/// The dialog of a new share or folder (_NewShareDialog): whether MatDock makes folder volumes, and the computer it is made on (<see cref="Node"/>, null: this machine).
/// </summary>
public sealed record NewShareDialogView(bool CanMakeFolders, long? Node = null, string? NodeName = null)
{
    /// <summary>That computer in a sentence: <c>this machine</c> or the node's name.</summary>
    public string Here => VolumeView.Computer(NodeName);
}

/// <summary>One row of the further folders of the form: a volume at a path of a service, read-only or not. An empty row is no mount.</summary>
public sealed class MountInput
{
    public string? Service { get; set; }
    public string? Volume { get; set; }
    public string? Path { get; set; }
    public bool ReadOnly { get; set; }

    public bool IsEmpty => string.IsNullOrWhiteSpace(Volume) && string.IsNullOrWhiteSpace(Path);

    public static MountInput From(AppMount mount) => new() { Service = mount.Service, Volume = mount.Volume, Path = mount.Path, ReadOnly = mount.ReadOnly };

    /// <summary>
    /// The value of <see cref="AppMounts.Key"/> for the rows of a form, or the reasons it cannot be one: a row with a volume needs a path and the other way round; a
    /// row that is empty is left out. The rules of a mount are <see cref="AppMounts.Validate"/>'s (the install and the save check them).
    /// </summary>
    public static (string Value, List<string> Errors) Format(IEnumerable<MountInput>? rows, string? defaultService)
    {
        var errors = new List<string>();
        var mounts = new List<AppMount>();
        foreach (var row in rows ?? [])
        {
            if (row.IsEmpty)
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(row.Volume) || DataFoldersView.IsNew(row.Volume))
            {
                errors.Add($"Further folder {row.Path}: choose the volume it shows.");
                continue;
            }

            if (string.IsNullOrWhiteSpace(row.Path))
            {
                errors.Add($"Further folder {row.Volume}: say where the app finds it (a folder like /mnt/photos).");
                continue;
            }

            var path = AppMounts.NormalizePath(row.Path) ?? row.Path.Trim();
            if (path.Contains('|') || path.Contains(';'))
            {
                errors.Add($"'{row.Path}' is not a folder inside the app.");
                continue;
            }

            mounts.Add(new AppMount((row.Service ?? defaultService ?? string.Empty).Trim(), row.Volume.Trim(), path, row.ReadOnly));
        }

        return (AppMounts.Format(mounts), errors);
    }
}
