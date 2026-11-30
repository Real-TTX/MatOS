using System.Text;
using System.Text.Json;

namespace MatOS.Core.Builder;

/// <summary>
/// The person's side of a call to the AI (the system side is <see cref="BuilderInstructions"/>): the description of a new app, the app as it is with the change asked
/// for, or the files with the problems of a build that failed. The files are sent in the same blocks the AI answers in.
/// </summary>
public static class BuilderPrompts
{
    /// <summary>The end of <c>docker build</c>'s output that goes back to the AI (the compiler's errors are at the end).</summary>
    public const int MaxBuildLines = 80;

    public static string New(string description, string name, BuilderSwitches switches)
    {
        var text = new StringBuilder();
        if (name.Length > 0)
        {
            text.Append("The app is called: ").Append(name).Append("\n\n");
        }

        text.Append("What the person wants:\n\n").Append(description.Trim()).Append('\n');
        AppendSwitches(text, switches);
        return text.ToString();
    }

    public static string Change(BuilderManifest manifest, IReadOnlyDictionary<string, string> tree, string request, BuilderSwitches switches)
    {
        var text = new StringBuilder("The app as it is now:\n\n");
        AppendTree(text, manifest, tree);
        AppendSwitches(text, switches);
        text.Append("\nThe change the person asks for:\n\n").Append(request.Trim()).Append('\n');
        return text.ToString();
    }

    public static string Fix(BuilderManifest? manifest, IReadOnlyDictionary<string, string> tree, IReadOnlyList<string> problems, string? buildOutput, string request)
    {
        var text = new StringBuilder("What the person asked for:\n\n").Append(request.Trim()).Append("\n\n");
        if (problems.Count > 0)
        {
            text.Append("MatOS refused the source:\n\n");
            foreach (var problem in problems)
            {
                text.Append("- ").Append(problem).Append('\n');
            }

            text.Append('\n');
        }

        if (!string.IsNullOrWhiteSpace(buildOutput))
        {
            text.Append("The end of the output of docker build:\n\n```\n").Append(Tail(buildOutput, MaxBuildLines)).Append("\n```\n\n");
        }

        text.Append("The source now:\n\n");
        AppendTree(text, manifest, tree);
        return text.ToString();
    }

    /// <summary>The last <paramref name="lines"/> lines of a text.</summary>
    public static string Tail(string text, int lines)
    {
        var all = text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd().Split('\n');
        return string.Join('\n', all.Length <= lines ? all : all[^lines..]);
    }

    private static void AppendTree(StringBuilder text, BuilderManifest? manifest, IReadOnlyDictionary<string, string> tree)
    {
        if (manifest is not null)
        {
            text.Append(BuilderOutput.ManifestStart).Append('\n').Append(JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }))
                .Append('\n').Append(BuilderOutput.ManifestEnd).Append("\n\n");
        }

        foreach (var (path, content) in tree.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            text.Append(BuilderOutput.FileStart).Append(path).Append('\n').Append(content);
            if (!content.EndsWith('\n'))
            {
                text.Append('\n');
            }

            text.Append(BuilderOutput.FileEnd).Append("\n\n");
        }
    }

    private static void AppendSwitches(StringBuilder text, BuilderSwitches switches)
    {
        var labels = switches.Labels();
        text.Append("\nWhat the person switched on of the Mattiverse family: ")
            .Append(labels.Count == 0 ? "nothing (a plain app that does everything itself)" : string.Join(", ", labels))
            .Append(". Follow the sections of the instructions for each of them.\n");
    }
}
