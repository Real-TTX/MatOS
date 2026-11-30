namespace MatOS.Installer;

/// <summary>
/// The user's <c>.wslconfig</c> (an INI file for every WSL distribution): mirrored networking set in the section <c>[wsl2]</c> without touching anything else, and taken back by the
/// uninstall when the installer set it.
/// </summary>
public static class WslConfigFile
{
    private const string Section = "wsl2";
    private const string Key = "networkingMode";
    private const string Value = "mirrored";
    private const string Mark = "# networkingMode set by the MatOS installer (its uninstall takes it back)";

    /// <summary>The file with <c>networkingMode=mirrored</c> in <c>[wsl2]</c>, and whether it changed (null text: there is no file).</summary>
    public static (string Text, bool Changed) WithMirrored(string? text)
    {
        var lines = Lines(text);
        var (start, end) = FindSection(lines);
        if (start < 0)
        {
            if (lines.Count > 0 && lines[^1].Trim().Length > 0)
            {
                lines.Add(string.Empty);
            }

            lines.Add($"[{Section}]");
            lines.Add(Mark);
            lines.Add($"{Key}={Value}");
            return (Join(lines), true);
        }

        for (var i = start + 1; i < end; i++)
        {
            if (KeyOf(lines[i]) is { } key && key.Equals(Key, StringComparison.OrdinalIgnoreCase))
            {
                if (ValueOf(lines[i]).Equals(Value, StringComparison.OrdinalIgnoreCase))
                {
                    return (text ?? string.Empty, false);
                }

                lines[i] = $"{Key}={Value}";
                lines.Insert(i, Mark);
                return (Join(lines), true);
            }
        }

        lines.Insert(start + 1, $"{Key}={Value}");
        lines.Insert(start + 1, Mark);
        return (Join(lines), true);
    }

    /// <summary>The file without what <see cref="WithMirrored"/> added (the line under the mark and the mark; an empty section is removed); null when nothing is left.</summary>
    public static string? WithoutMirrored(string? text)
    {
        var lines = Lines(text);
        var mark = lines.FindIndex(l => l.Trim() == Mark);
        if (mark < 0)
        {
            return text;
        }

        lines.RemoveAt(mark);
        if (mark < lines.Count && KeyOf(lines[mark]) is { } key && key.Equals(Key, StringComparison.OrdinalIgnoreCase))
        {
            lines.RemoveAt(mark);
        }

        var (start, end) = FindSection(lines);
        if (start >= 0 && lines.Skip(start + 1).Take(end - start - 1).All(l => l.Trim().Length == 0))
        {
            lines.RemoveRange(start, end - start);
        }

        while (lines.Count > 0 && lines[^1].Trim().Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines.Count == 0 ? null : Join(lines);
    }

    private static List<string> Lines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }

    private static string Join(List<string> lines) => string.Join("\r\n", lines) + "\r\n";

    private static (int Start, int End) FindSection(List<string> lines)
    {
        var start = lines.FindIndex(l => l.Trim().Equals($"[{Section}]", StringComparison.OrdinalIgnoreCase));
        if (start < 0)
        {
            return (-1, -1);
        }

        var end = lines.FindIndex(start + 1, l => l.TrimStart().StartsWith('['));
        return (start, end < 0 ? lines.Count : end);
    }

    private static string? KeyOf(string line)
    {
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || trimmed[0] is '#' or ';')
        {
            return null;
        }

        var equals = trimmed.IndexOf('=', StringComparison.Ordinal);
        return equals <= 0 ? null : trimmed[..equals].Trim();
    }

    private static string ValueOf(string line)
    {
        var equals = line.IndexOf('=', StringComparison.Ordinal);
        return equals < 0 ? string.Empty : line[(equals + 1)..].Trim();
    }
}
