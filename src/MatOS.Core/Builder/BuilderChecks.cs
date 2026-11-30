using System.Text.RegularExpressions;

namespace MatOS.Core.Builder;

/// <summary>
/// The checks of a source tree the AI wrote, before anything is stored or built (docs/ARCHITECTURE.md "The App Builder"): every path stays in the tree, the files are
/// text of a sensible size, no secret is written into the code, the files MatOS gives are not overwritten, and the Dockerfile asks for nothing but a build.
/// </summary>
public static partial class BuilderChecks
{
    public const int MaxFiles = 200;
    public const int MaxFileBytes = 256 * 1024;
    public const int MaxTreeBytes = 3 * 1024 * 1024;
    public const int MaxPathLength = 200;

    /// <summary>The folder MatOS fills with the files of MatUi when the look is MatUi (never written by the AI).</summary>
    public const string MatUiFolder = "matui";

    /// <summary>The files every tree has.</summary>
    public const string Dockerfile = "Dockerfile";

    public const string Icon = "icon.svg";

    /// <summary>Why a path cannot be a file of the tree, or null: relative, forward slashes, plain names, not in a folder MatOS fills, not a folder of Git.</summary>
    public static string? PathProblem(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > MaxPathLength)
        {
            return $"The path \"{Short(path)}\" is empty or too long.";
        }

        if (path.StartsWith('/') || path.Contains('\\', StringComparison.Ordinal) || path.Contains(':', StringComparison.Ordinal) || path.EndsWith('/'))
        {
            return $"The path \"{Short(path)}\" must be relative, with forward slashes.";
        }

        var segments = path.Split('/');
        if (segments.Length > 12 || segments.Any(s => s.Length == 0 || s is "." or ".." || !Segment().IsMatch(s)))
        {
            return $"The path \"{Short(path)}\" has a part that is not a plain name.";
        }

        if (segments[0].Equals(MatUiFolder, StringComparison.OrdinalIgnoreCase))
        {
            return $"The folder {MatUiFolder}/ is filled by MatOS with the files of MatUi: \"{Short(path)}\" cannot be written there.";
        }

        if (segments.Any(s => s.Equals(".git", StringComparison.OrdinalIgnoreCase) || s.Equals(".env", StringComparison.OrdinalIgnoreCase)))
        {
            return $"\"{Short(path)}\" is not a file of the source (Git's folder or a file of secrets).";
        }

        return null;
    }

    /// <summary>The tree after an answer: the files before, the answer's files written over them, its deletes removed. Problems with paths are collected, those files left out.</summary>
    public static Dictionary<string, string> Apply(IReadOnlyDictionary<string, string> before, BuilderAnswer answer, List<string> problems)
    {
        var tree = new Dictionary<string, string>(before, StringComparer.Ordinal);
        foreach (var path in answer.Deletes)
        {
            if (PathProblem(path) is { } problem)
            {
                problems.Add(problem);
                continue;
            }

            tree.Remove(path);
        }

        foreach (var (path, content) in answer.Files)
        {
            if (PathProblem(path) is { } problem)
            {
                problems.Add(problem);
                continue;
            }

            tree[path] = content;
        }

        return tree;
    }

    /// <summary>The problems of a whole tree that stop it from being built; empty when it may be built.</summary>
    public static IReadOnlyList<string> Check(IReadOnlyDictionary<string, string> tree)
    {
        var problems = new List<string>();
        if (tree.Count > MaxFiles)
        {
            problems.Add($"The source has {tree.Count} files; at most {MaxFiles} are kept.");
        }

        long total = 0;
        foreach (var (path, content) in tree)
        {
            if (PathProblem(path) is { } problem)
            {
                problems.Add(problem);
            }

            var bytes = System.Text.Encoding.UTF8.GetByteCount(content);
            total += bytes;
            if (bytes > MaxFileBytes)
            {
                problems.Add($"{path} is {bytes / 1024} KB; a file may have at most {MaxFileBytes / 1024} KB.");
            }

            if (content.Contains('\0', StringComparison.Ordinal))
            {
                problems.Add($"{path} is not text.");
            }

            if (SecretIn(content) is { } secret)
            {
                problems.Add($"{path} holds what looks like a secret ({secret}). Secrets come from the environment, never from the code.");
            }
        }

        if (total > MaxTreeBytes)
        {
            problems.Add($"The source has {total / 1024} KB; at most {MaxTreeBytes / 1024} KB are kept.");
        }

        if (!tree.TryGetValue(Dockerfile, out var dockerfile))
        {
            problems.Add("There is no Dockerfile at the top of the source.");
        }
        else
        {
            problems.AddRange(DockerfileProblems(dockerfile));
        }

        if (!tree.TryGetValue(Icon, out var icon))
        {
            problems.Add("There is no icon.svg at the top of the source.");
        }
        else if (SvgIcon.Problem(icon) is { } iconProblem)
        {
            problems.Add("icon.svg: " + iconProblem);
        }

        return problems;
    }

    /// <summary>
    /// What a Dockerfile must not ask for: more rights for a step of the build (<c>security.insecure</c>, a privileged step), the host's network, the Docker socket, an
    /// SSH agent or a file outside the source. A build gets the source and the internet, nothing else.
    /// </summary>
    public static IReadOnlyList<string> DockerfileProblems(string dockerfile)
    {
        var problems = new List<string>();
        var text = dockerfile.ToLowerInvariant();
        if (!FromLine().IsMatch(dockerfile))
        {
            problems.Add("The Dockerfile has no FROM line.");
        }

        if (text.Contains("security=insecure", StringComparison.Ordinal) || text.Contains("security.insecure", StringComparison.Ordinal) || text.Contains("--privileged", StringComparison.Ordinal))
        {
            problems.Add("The Dockerfile asks for a privileged step.");
        }

        if (text.Contains("network=host", StringComparison.Ordinal))
        {
            problems.Add("The Dockerfile asks for the network of the host.");
        }

        if (text.Contains("docker.sock", StringComparison.Ordinal))
        {
            problems.Add("The Dockerfile names the Docker socket.");
        }

        if (text.Contains("type=ssh", StringComparison.Ordinal))
        {
            problems.Add("The Dockerfile asks for an SSH agent.");
        }

        if (AddFromOutside().IsMatch(dockerfile))
        {
            problems.Add("The Dockerfile copies from outside the source (a path with ..).");
        }

        return problems;
    }

    /// <summary>The kind of secret a text holds, or null: a private key, or a key of a well-known service written out.</summary>
    public static string? SecretIn(string content)
    {
        if (content.Contains("-----BEGIN", StringComparison.Ordinal) && content.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
        {
            return "a private key";
        }

        return KnownKey().Match(content) is { Success: true } match ? "a key starting with " + match.Value[..Math.Min(4, match.Value.Length)] : null;
    }

    private static string Short(string? path) => path is null ? string.Empty : path.Length > 60 ? path[..60] + "…" : path;

    [GeneratedRegex("^[A-Za-z0-9_@+.][A-Za-z0-9._@+ -]*$")]
    private static partial Regex Segment();

    [GeneratedRegex(@"^\s*FROM\s+\S+", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex FromLine();

    [GeneratedRegex(@"^\s*(ADD|COPY)\b[^\n]*\s\.\./", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex AddFromOutside();

    // OpenAI and Anthropic keys, GitHub tokens, AWS access keys, Slack tokens, Google API keys.
    [GeneratedRegex(@"\b(sk-(?:ant-|proj-)?[A-Za-z0-9_-]{24,}|gh[pousr]_[A-Za-z0-9]{30,}|AKIA[0-9A-Z]{16}|xox[baprs]-[A-Za-z0-9-]{20,}|AIza[0-9A-Za-z_-]{35})")]
    private static partial Regex KnownKey();
}
