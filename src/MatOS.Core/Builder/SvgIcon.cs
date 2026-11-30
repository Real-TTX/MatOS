using System.Xml;

namespace MatOS.Core.Builder;

/// <summary>
/// The check of the icon a built app brings (<c>icon.svg</c>): MatOS shows it on the home screen and in its lists, so it must be a picture and nothing else. No
/// script, no handler of an event, no element that embeds another document, no reference outside the file (only <c>#id</c>), no document type. MatOS also serves it
/// with a policy that forbids everything but the picture (MatOS.Web BuilderEndpoints), and only as an <c>img</c>.
/// </summary>
public static class SvgIcon
{
    public const int MaxBytes = 64 * 1024;

    private static readonly HashSet<string> ForbiddenElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "script", "foreignObject", "iframe", "embed", "object", "image", "audio", "video", "canvas", "handler", "listener", "set", "animate", "animateMotion",
        "animateTransform", "discard", "a",
    };

    /// <summary>Why <paramref name="svg"/> cannot be an icon, or null when it can.</summary>
    public static string? Problem(string? svg)
    {
        if (string.IsNullOrWhiteSpace(svg))
        {
            return "It is empty.";
        }

        if (System.Text.Encoding.UTF8.GetByteCount(svg) > MaxBytes)
        {
            return $"It is larger than {MaxBytes / 1024} KB.";
        }

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
        try
        {
            using var reader = XmlReader.Create(new StringReader(svg), settings);
            var first = true;
            while (reader.Read())
            {
                if (reader.NodeType != XmlNodeType.Element)
                {
                    continue;
                }

                if (first)
                {
                    first = false;
                    if (reader.LocalName != "svg")
                    {
                        return "Its first element is not <svg>.";
                    }
                }

                if (ForbiddenElements.Contains(reader.LocalName))
                {
                    return $"It has a <{reader.LocalName}> element.";
                }

                if (reader.LocalName.Equals("style", StringComparison.OrdinalIgnoreCase))
                {
                    var css = reader.ReadInnerXml();
                    if (UnsafeCss(css))
                    {
                        return "Its <style> refers to something outside the file.";
                    }

                    continue;
                }

                if (!reader.HasAttributes)
                {
                    continue;
                }

                while (reader.MoveToNextAttribute())
                {
                    var name = reader.LocalName;
                    var value = reader.Value.Trim();
                    if (name.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                    {
                        return $"It has the handler {reader.Name}.";
                    }

                    if (name.Equals("href", StringComparison.OrdinalIgnoreCase) && !value.StartsWith('#'))
                    {
                        return "It refers to something outside the file.";
                    }

                    if (value.Contains("javascript:", StringComparison.OrdinalIgnoreCase) || UnsafeCss(value))
                    {
                        return $"Its attribute {reader.Name} refers to something outside the file.";
                    }
                }

                reader.MoveToElement();
            }

            return first ? "It has no <svg> element." : null;
        }
        catch (XmlException ex)
        {
            return "It is not valid SVG: " + ex.Message;
        }
    }

    /// <summary>A <c>url(...)</c> that is not a reference inside the file, or an <c>@import</c>.</summary>
    private static bool UnsafeCss(string css)
    {
        if (css.Contains("@import", StringComparison.OrdinalIgnoreCase) || css.Contains("expression(", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var at = 0;
        while ((at = css.IndexOf("url(", at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var inner = css[(at + 4)..].TrimStart().TrimStart('\'', '"');
            if (!inner.StartsWith('#'))
            {
                return true;
            }

            at += 4;
        }

        return false;
    }
}
