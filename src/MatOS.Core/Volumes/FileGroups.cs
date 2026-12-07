using MatOS.Core.Entities;
using MatOS.Core.Nodes;

namespace MatOS.Core.Volumes;

/// <summary>What a group of the view "Apps" of Files is: MatOS's own volumes, the volumes of an app, those of a compose project no app owns, or the rest.</summary>
public enum FileGroupKind
{
    MatOS,
    App,
    Stack,
    Other,
}

/// <summary>One volume in the view "Apps" of Files: the volume and its name without the name of its compose project.</summary>
public sealed record FilePlace(FileRoot Root, string ShortName)
{
    public string Name => Root.Name;
}

/// <summary>
/// One group of the view "Apps" of Files (docs/ARCHITECTURE.md "The file manager"): <see cref="Key"/> is stable (<c>matos</c>, <c>stack:&lt;project&gt;</c>,
/// <c>other</c>), <see cref="App"/> is the installed app when the group is one.
/// </summary>
public sealed record FileGroup(string Key, FileGroupKind Kind, string Name, InstalledApp? App, IReadOnlyList<FilePlace> Places);

/// <summary>
/// The two views of Files (docs/ARCHITECTURE.md "The file manager"): "Volumes" lists every volume by its name; "Apps" groups them by the compose project Docker
/// labelled them with (<c>com.docker.compose.project</c>, which MatDock answers as <c>stack</c>), never by guessing from the name, and cuts the name of the project
/// off a volume's name only when it is there (<c>myapp_data</c> of the project <c>myapp</c> is <c>data</c>). Pure.
/// </summary>
public static class FileGroups
{
    public const string MatOSKey = "matos";

    public const string OtherKey = "other";

    /// <summary>The name of a volume without the name of its compose project: <c>&lt;stack&gt;_</c> cut off when the name starts with it and something follows.</summary>
    public static string ShortName(string volume, string? stack)
        => !string.IsNullOrEmpty(stack) && volume.Length > stack.Length + 1 && volume.StartsWith(stack + "_", StringComparison.Ordinal)
            ? volume[(stack.Length + 1)..]
            : volume;

    /// <summary>The key of the group a volume is in (<see cref="ByApp"/>).</summary>
    public static string KeyOf(VolumeView volume)
        => volume.Stack is { Length: > 0 } stack ? "stack:" + stack : volume.Ours ? MatOSKey : OtherKey;

    /// <summary>
    /// The view "Apps": a group per compose project (named after its app when one is installed, else after the project), MatOS's own volumes without a project
    /// (its local volumes and the shares) first, the volumes of no project and not MatOS's last. Apps by name, then the projects no app owns; a group's volumes
    /// by their short name.
    /// </summary>
    public static List<FileGroup> ByApp(IEnumerable<FileRoot> roots)
    {
        var groups = roots
            .GroupBy(r => KeyOf(r.Volume), StringComparer.Ordinal)
            .Select(g =>
            {
                var first = g.First().Volume;
                var app = g.Select(r => r.Volume.Owner).FirstOrDefault(o => o is not null);
                var kind = g.Key == MatOSKey ? FileGroupKind.MatOS : g.Key == OtherKey ? FileGroupKind.Other : app is not null ? FileGroupKind.App : FileGroupKind.Stack;
                var name = kind switch
                {
                    FileGroupKind.MatOS => "MatOS",
                    FileGroupKind.Other => "Other volumes",
                    FileGroupKind.App => app!.Name,
                    _ => first.Stack!,
                };
                var places = g
                    .Select(r => new FilePlace(r, ShortName(r.Name, r.Volume.Stack)))
                    .OrderBy(p => p.ShortName, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(p => p.Name, StringComparer.Ordinal)
                    .ToList();
                return new FileGroup(g.Key, kind, name, app, places);
            });

        return groups
            .OrderBy(g => g.Kind)
            .ThenBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>The view "Volumes": every volume by its whole name, MatOS's own first.</summary>
    public static List<FileRoot> ByVolume(IEnumerable<FileRoot> roots)
        => roots
            .OrderBy(r => r.Volume.Ours ? 0 : 1)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The computers Files switches between (docs/ARCHITECTURE.md "The file manager", "Nodes"): <i>This machine</i> first, then every other node by its name; one
    /// that is not online is listed with its state but never asked. Empty when there is no node besides this machine (then Files shows no switcher).
    /// <paramref name="current"/> is the node shown (null: this machine); a node that is not in the list counts as this machine.
    /// </summary>
    public static List<FileComputer> Computers(IEnumerable<NodeInfo> nodes, long? current)
    {
        var list = nodes.Where(n => n.IsLocal || n.Host is not null).ToList();
        if (!list.Any(n => !n.IsLocal))
        {
            return [];
        }

        var shown = current is { } id && list.Any(n => !n.IsLocal && n.Id == id) ? current : null;
        return list
            .OrderBy(n => n.IsLocal ? 0 : 1)
            .ThenBy(n => n.Name, StringComparer.OrdinalIgnoreCase)
            .Select(n => new FileComputer(n.AppNodeId, n.DisplayName, n.IsLocal || n.IsOnline, n.IsLocal ? "Online" : n.StatusText, n.AppNodeId == shown))
            .ToList();
    }
}

/// <summary>
/// One computer of Files' switcher: this machine (<see cref="Node"/> null) or a node. <see cref="Online"/> false: listed with its state, its volumes are not asked.
/// </summary>
public sealed record FileComputer(long? Node, string Name, bool Online, string Status, bool Current)
{
    /// <summary>The start of Files on this computer.</summary>
    public string Href => Node is { } id ? "/Files?node=" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "/Files";
}
