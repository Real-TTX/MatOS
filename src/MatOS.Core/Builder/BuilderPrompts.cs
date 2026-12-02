using System.Text;
using System.Text.Json;

namespace MatOS.Core.Builder;

/// <summary>
/// The person's side of a call to the AI (the system side is <see cref="BuilderInstructions"/>): the description of a new app (with the plan and the answers when it was
/// planned first), the app as it is with the conversation so far and the change asked for, a question about it, a plan, or the files with what failed. The files are
/// sent in the same blocks the AI answers in.
/// </summary>
public static class BuilderPrompts
{
    /// <summary>The end of <c>docker build</c>'s output that goes back to the AI (the compiler's errors are at the end).</summary>
    public const int MaxBuildLines = 80;

    /// <summary>The end of an app's log that goes to the AI (the log of the installed app, or of its start in the smoke test).</summary>
    public const int MaxLogLines = 120;

    public static string New(string description, string name, BuilderSwitches switches, string? context = null)
    {
        var text = new StringBuilder();
        if (name.Length > 0)
        {
            text.Append("The app is called: ").Append(name).Append("\n\n");
        }

        text.Append("What the person wants:\n\n").Append(description.Trim()).Append('\n');
        if (!string.IsNullOrWhiteSpace(context))
        {
            text.Append('\n').Append(context.Trim()).Append('\n');
        }

        AppendSwitches(text, switches);
        return text.ToString();
    }

    public static string Change(BuilderManifest manifest, IReadOnlyDictionary<string, string> tree, string request, BuilderSwitches switches, string? history = null, string? context = null)
    {
        var text = new StringBuilder("The app as it is now:\n\n");
        AppendTree(text, manifest, tree);
        AppendSwitches(text, switches);
        AppendHistory(text, history);
        text.Append("\nThe change the person asks for:\n\n").Append(request.Trim()).Append('\n');
        if (!string.IsNullOrWhiteSpace(context))
        {
            text.Append('\n').Append(context.Trim()).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>A question about the app (or about the idea of it, before anything was built).</summary>
    public static string Ask(BuilderManifest? manifest, IReadOnlyDictionary<string, string> tree, string description, BuilderSwitches switches, string? history, string question)
    {
        var text = new StringBuilder();
        if (manifest is not null && tree.Count > 0)
        {
            text.Append("The app as it is now:\n\n");
            AppendTree(text, manifest, tree);
        }
        else
        {
            text.Append("Nothing is built yet. The app as the person described it:\n\n").Append(description.Trim()).Append('\n');
        }

        AppendSwitches(text, switches);
        AppendHistory(text, history);
        text.Append("\nThe person asks:\n\n").Append(question.Trim()).Append('\n');
        return text.ToString();
    }

    /// <summary>A new app, to be planned with the person before anything is written.</summary>
    public static string Plan(string description, string name, string stack, BuilderSwitches switches)
    {
        var text = new StringBuilder();
        if (name.Length > 0)
        {
            text.Append("The app is called: ").Append(name).Append("\n\n");
        }

        text.Append("What the person wants:\n\n").Append(description.Trim()).Append('\n');
        text.Append("\nThe stack: ").Append(stack == BuilderStacks.Auto ? "the person leaves it to you." : BuilderStacks.Label(stack) + " (the person chose it).").Append('\n');
        AppendSwitches(text, switches);
        return text.ToString();
    }

    /// <summary>The plan of the AI and the person's answers, given with the description when the first version is written.</summary>
    public static string PlanContext(string plan, string answers)
    {
        var text = new StringBuilder("You planned the app with the person first. Your plan:\n\n").Append(plan.Trim()).Append('\n');
        if (answers.Length > 0)
        {
            text.Append("\nTheir answers to your questions:\n\n").Append(answers.TrimEnd()).Append('\n');
        }

        text.Append("\nBuild what you planned, with their answers.\n");
        return text.ToString();
    }

    /// <summary>The end of the log of the installed app, given with a change asked for from it.</summary>
    public static string LogContext(string log)
        => "The end of the log of the installed app:\n\n```\n" + Tail(log, MaxLogLines) + "\n```\n";

    /// <summary>What failed, and the source now. <paramref name="buildOutput"/> is <c>docker build</c>'s output, <paramref name="startLog"/> the app's log when MatOS started it.</summary>
    public static string Fix(BuilderManifest? manifest, IReadOnlyDictionary<string, string> tree, IReadOnlyList<string> problems, string? buildOutput, string request, string? startLog = null)
    {
        var text = new StringBuilder("What the person asked for:\n\n").Append(request.Trim()).Append("\n\n");
        if (problems.Count > 0)
        {
            text.Append(buildOutput is null && startLog is null ? "MatOS refused the source:\n\n" : "What failed:\n\n");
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

        if (!string.IsNullOrWhiteSpace(startLog))
        {
            text.Append("The log of the app when MatOS started it:\n\n```\n").Append(Tail(startLog, MaxLogLines)).Append("\n```\n\n");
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

    private static void AppendHistory(StringBuilder text, string? history)
    {
        if (!string.IsNullOrWhiteSpace(history))
        {
            text.Append("\nThe conversation so far (oldest first):\n\n").Append(history.Trim()).Append('\n');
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
