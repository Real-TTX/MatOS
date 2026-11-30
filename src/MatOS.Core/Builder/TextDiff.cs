namespace MatOS.Core.Builder;

/// <summary>How a file changed from one version to the next.</summary>
public enum FileChangeKind
{
    Added,
    Removed,
    Changed,
}

/// <summary>One line of a hunk: <c>' '</c> the same, <c>'+'</c> added, <c>'-'</c> removed.</summary>
public sealed record DiffLine(char Kind, string Text, int? OldNumber, int? NewNumber);

/// <summary>A run of changed lines with the lines around it.</summary>
public sealed record DiffHunk(IReadOnlyList<DiffLine> Lines);

/// <summary>A file that differs between two versions: its hunks, or none when it is too big to compare line by line (<see cref="TooBig"/>).</summary>
public sealed record FileChange(string Path, FileChangeKind Kind, int Added, int Removed, IReadOnlyList<DiffHunk> Hunks, bool TooBig);

/// <summary>
/// The difference of two versions of a built app, file by file and line by line (the page of a version). The lines both have at the start and at the end are
/// skipped; the middle is compared by the longest common subsequence, unless it is too big, then it counts as replaced.
/// </summary>
public static class TextDiff
{
    /// <summary>The middle of a file is compared line by line up to this many cells (old lines times new lines).</summary>
    public const long MaxCells = 4_000_000;

    public const int Context = 3;

    public static IReadOnlyList<FileChange> Compare(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
    {
        var changes = new List<FileChange>();
        foreach (var path in before.Keys.Union(after.Keys).Order(StringComparer.Ordinal))
        {
            var had = before.TryGetValue(path, out var old);
            var has = after.TryGetValue(path, out var now);
            if (had && has && old == now)
            {
                continue;
            }

            var kind = !had ? FileChangeKind.Added : !has ? FileChangeKind.Removed : FileChangeKind.Changed;
            changes.Add(Of(path, kind, old ?? string.Empty, now ?? string.Empty));
        }

        return changes;
    }

    public static FileChange Of(string path, FileChangeKind kind, string old, string now)
    {
        var a = Lines(old);
        var b = Lines(now);
        var script = Script(a, b, out var tooBig);
        var added = script.Count(l => l.Kind == '+');
        var removed = script.Count(l => l.Kind == '-');
        return new FileChange(path, kind, added, removed, Hunks(script), tooBig);
    }

    public static string[] Lines(string text)
    {
        if (text.Length == 0)
        {
            return [];
        }

        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    /// <summary>Every line of both, in order, marked as the same, removed or added.</summary>
    public static List<DiffLine> Script(string[] a, string[] b, out bool tooBig)
    {
        tooBig = false;
        var start = 0;
        while (start < a.Length && start < b.Length && a[start] == b[start])
        {
            start++;
        }

        var endA = a.Length;
        var endB = b.Length;
        while (endA > start && endB > start && a[endA - 1] == b[endB - 1])
        {
            endA--;
            endB--;
        }

        var script = new List<DiffLine>();
        for (var i = 0; i < start; i++)
        {
            script.Add(new DiffLine(' ', a[i], i + 1, i + 1));
        }

        var n = endA - start;
        var m = endB - start;
        if ((long)n * m > MaxCells)
        {
            tooBig = true;
            for (var i = start; i < endA; i++)
            {
                script.Add(new DiffLine('-', a[i], i + 1, null));
            }

            for (var j = start; j < endB; j++)
            {
                script.Add(new DiffLine('+', b[j], null, j + 1));
            }
        }
        else
        {
            // The lengths of the longest common subsequence of the suffixes, then one walk from the front.
            var lcs = new int[n + 1, m + 1];
            for (var i = n - 1; i >= 0; i--)
            {
                for (var j = m - 1; j >= 0; j--)
                {
                    lcs[i, j] = a[start + i] == b[start + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);
                }
            }

            int x = 0, y = 0;
            while (x < n || y < m)
            {
                if (x < n && y < m && a[start + x] == b[start + y])
                {
                    script.Add(new DiffLine(' ', a[start + x], start + x + 1, start + y + 1));
                    x++;
                    y++;
                }
                else if (y < m && (x == n || lcs[x, y + 1] >= lcs[x + 1, y]))
                {
                    script.Add(new DiffLine('+', b[start + y], null, start + y + 1));
                    y++;
                }
                else
                {
                    script.Add(new DiffLine('-', a[start + x], start + x + 1, null));
                    x++;
                }
            }
        }

        for (int i = endA, j = endB; i < a.Length; i++, j++)
        {
            script.Add(new DiffLine(' ', a[i], i + 1, j + 1));
        }

        return script;
    }

    /// <summary>The changed lines with <see cref="Context"/> lines around them; changes close to each other are one hunk.</summary>
    public static IReadOnlyList<DiffHunk> Hunks(IReadOnlyList<DiffLine> script)
    {
        var hunks = new List<DiffHunk>();
        var changed = Enumerable.Range(0, script.Count).Where(i => script[i].Kind != ' ').ToList();
        var k = 0;
        while (k < changed.Count)
        {
            var from = Math.Max(0, changed[k] - Context);
            var to = Math.Min(script.Count - 1, changed[k] + Context);
            while (k + 1 < changed.Count && changed[k + 1] - Context <= to + 1)
            {
                k++;
                to = Math.Min(script.Count - 1, changed[k] + Context);
            }

            hunks.Add(new DiffHunk(script.Skip(from).Take(to - from + 1).ToList()));
            k++;
        }

        return hunks;
    }
}
