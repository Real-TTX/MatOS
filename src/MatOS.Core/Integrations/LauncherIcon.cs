using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace MatOS.Core.Integrations;

/// <summary>A picture an app serves: its media type and its bytes.</summary>
public sealed record LauncherPicture(string Type, byte[] Bytes);

/// <summary>
/// The picture of a launcher as the home screen needs it: filling its square to the edge, because the home screen rounds the corners itself. An app serves the
/// icon it also uses as its favicon: a rounded tile with a transparent margin around it (Matthix.Apps docs/ICONS.md, "Kachel"). Inside another rounded tile
/// that margin reads as a frame, a black one in the dark theme. <see cref="Fill"/> cuts the drawing to its tile and takes the tile's own corners off.
/// </summary>
public static class LauncherIcon
{
    /// <summary>The largest picture taken from an app.</summary>
    public const int MaxBytes = 512 * 1024;

    /// <summary>A tile smaller than this part of the picture is a shape of the motif, not its background.</summary>
    private const double SmallestTile = 0.6;

    /// <summary>The SVG cut to its tile; the text as it came when it has none (or cannot be read).</summary>
    public static string Fill(string svg)
    {
        XDocument document;
        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (XmlException)
        {
            return svg;
        }

        if (document.Root is not { Name.LocalName: "svg" } root || ViewBox(root) is not { } box || FirstDrawn(root) is not { Name.LocalName: "rect" } tile)
        {
            return svg;
        }

        var x = Number(tile, "x") ?? 0;
        var y = Number(tile, "y") ?? 0;
        if (Number(tile, "width") is not { } w || Number(tile, "height") is not { } h || !IsTile(tile, box, x, y, w, h))
        {
            return svg;
        }

        tile.SetAttributeValue("rx", null);
        tile.SetAttributeValue("ry", null);
        root.SetAttributeValue("viewBox", string.Create(CultureInfo.InvariantCulture, $"{x} {y} {w} {h}"));
        return document.ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>A filled square in the middle of the picture that is its background: as wide as it is high, the same margin on both sides.</summary>
    private static bool IsTile(XElement rect, (double X, double Y, double W, double H) box, double x, double y, double w, double h)
    {
        var slack = box.W * 0.02;
        return w > 0 && Math.Abs(w - h) <= slack && w >= box.W * SmallestTile && w <= box.W + slack
            && Math.Abs((x - box.X) - (box.X + box.W - x - w)) <= slack
            && Math.Abs((y - box.Y) - (box.Y + box.H - y - h)) <= slack
            && rect.Attribute("fill")?.Value is not "none" && rect.Attribute("transform") is null
            && (Number(rect, "opacity") ?? 1) >= 1 && (Number(rect, "fill-opacity") ?? 1) >= 1;
    }

    private static XElement? FirstDrawn(XElement root)
        => root.Elements().FirstOrDefault(e => e.Name.LocalName is not ("defs" or "title" or "desc" or "metadata" or "style" or "linearGradient" or "radialGradient"));

    private static (double X, double Y, double W, double H)? ViewBox(XElement root)
    {
        var parts = (root.Attribute("viewBox")?.Value ?? string.Empty).Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var n = parts.Select(p => double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN).ToArray();
        return n.Length == 4 && n.All(double.IsFinite) && n[2] > 0 && n[3] > 0 ? (n[0], n[1], n[2], n[3]) : null;
    }

    private static double? Number(XElement element, string name)
        => double.TryParse(element.Attribute(name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : null;
}
