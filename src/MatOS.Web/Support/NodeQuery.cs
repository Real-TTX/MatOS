using System.Globalization;
using MatOS.Core.Volumes;
using MatOS.Web.Controls;

namespace MatOS.Web.Support;

/// <summary>
/// The computer of a page of Files or of the volumes (docs/ARCHITECTURE.md "Nodes"): an extra <c>node=&lt;id&gt;</c> in the address, as on the Task Manager; none is
/// this machine. Every link between these pages keeps it, so a volume of a node is never looked for on this machine.
/// </summary>
public static class NodeQuery
{
    /// <summary><paramref name="path"/> with <c>node=&lt;id&gt;</c> added (after <c>?</c> or <c>&amp;</c>); unchanged for this machine.</summary>
    public static string With(string path, long? node)
        => node is { } id ? path + (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") + "node=" + id.ToString(CultureInfo.InvariantCulture) : path;

    /// <summary>A tab per computer for <paramref name="path"/> (this machine first, a node that is not online marked); null without nodes.</summary>
    public static TabBarModel? Tabs(IReadOnlyList<FileComputer> computers, string path)
        => computers.Count == 0 ? null : new TabBarModel
        {
            Tabs = computers.Select(c => new TabItem { Title = c.Name, Href = With(path, c.Node), Active = c.Current, Badge = c.Online ? null : "offline" }).ToList(),
        };
}
