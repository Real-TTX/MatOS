using System.Text;

namespace MatOS.Core.Builder;

/// <summary>
/// What the AI is asked to do: write a new app, change one, fix what failed, change one from the log of the installed app — or talk: answer a question about it,
/// or plan a new one with the person before anything is written.
/// </summary>
public enum BuilderTask
{
    New,
    Change,
    Fix,
    Ask,
    Plan,
    Log,
}

/// <summary>What the instructions are put together from: the task, the app's slug, the stack (asked for, or the one the app has), the switches, and the toolkit MatOS has.</summary>
public sealed record InstructionInput(BuilderTask Task, string Slug, string Stack, BuilderSwitches Switches, string MatUiVersion, IReadOnlyList<string> MatUiIcons);

/// <summary>
/// The system instructions of the App Builder (docs/ARCHITECTURE.md "The App Builder"): Markdown files embedded in MatOS (<c>Builder/Instructions/*.md</c>), versioned and
/// tested with it. <see cref="Parts"/> says which files an app gets — the stack's, the look (MatUi or its own), one per capability the person switched on, the task —
/// and <see cref="Compose"/> puts them together with the few values they name (<c>{{SLUG}}</c>, the icons of the toolkit, ...). Nothing else is sent as instructions.
/// </summary>
public static class BuilderInstructions
{
    /// <summary>The version of the instructions: raised with every change of the files, kept with every version of an app.</summary>
    public const int Version = 2;

    /// <summary>Whether the task is talk (an answer in words, <c>reply.md</c>) rather than files.</summary>
    public static bool IsTalk(BuilderTask task) => task is BuilderTask.Ask or BuilderTask.Plan;

    private const string ResourcePrefix = "builder/";

    /// <summary>The files, in the order they are sent.</summary>
    public static IReadOnlyList<string> Parts(InstructionInput input)
    {
        var s = input.Switches;
        var stack = input.Stack;
        var auto = stack == BuilderStacks.Auto;
        if (IsTalk(input.Task))
        {
            // Talk: who it is, the stacks and how MatOS runs an app (to plan and explain), the answer in words.
            return ["role.md", "stacks.md", "container.md", "options.md", "reply.md", input.Task == BuilderTask.Plan ? "task-plan.md" : "task-ask.md"];
        }

        var parts = new List<string> { "role.md", "format.md", "stacks.md" };
        if (auto || stack == BuilderStacks.DotNet)
        {
            parts.Add("dotnet.md");
        }

        if (auto || stack == BuilderStacks.Node)
        {
            parts.Add("node.md");
        }

        if (stack == BuilderStacks.Static || (auto && !NeedsServer(s)))
        {
            parts.Add("static.md");
        }

        parts.AddRange(["security.md", "container.md", "options.md", "screens.md", s.MatUi ? "matui.md" : "look-plain.md", "icon.md"]);
        if (s.Identity) parts.Add("identity.md");
        if (s.Ai) parts.Add("ai.md");
        if (s.Mail) parts.Add("mail.md");
        if (s.Notify) parts.Add("notify.md");
        if (s.Platform) parts.Add("platform.md");
        parts.Add(input.Task switch
        {
            BuilderTask.New => "task-new.md",
            BuilderTask.Change or BuilderTask.Log => "task-change.md",
            _ => "task-fix.md",
        });
        if (input.Task == BuilderTask.Log)
        {
            parts.Add("task-log.md");
        }

        return parts;
    }

    /// <summary>Whether the switches need a server of the app's own (a static page cannot sign in, mail, call the AI, notify or answer /api); MatUi needs one too, for its inline sprite.</summary>
    public static bool NeedsServer(BuilderSwitches s) => s.MatUi || s.Identity || s.Ai || s.Mail || s.Notify || s.Platform;

    /// <summary>The instructions for one call.</summary>
    public static string Compose(InstructionInput input)
    {
        var text = new StringBuilder();
        text.Append("<!-- MatOS App Builder, instructions ").Append(Version).Append(" -->\n\n");
        foreach (var part in Parts(input))
        {
            text.Append(Read(part).TrimEnd()).Append("\n\n");
        }

        return Fill(text.ToString(), input).TrimEnd() + "\n";
    }

    /// <summary>The placeholders of the files filled in.</summary>
    public static string Fill(string text, InstructionInput input)
    {
        var s = input.Switches;
        var stackChoice = input.Stack == BuilderStacks.Auto
            ? NeedsServer(s)
                ? "Choose the stack that fits the app: `dotnet` or `node` (what the person switched on needs a server of the app's own, so not `static`)."
                : "Choose the stack that fits the app from the table below."
            : $"Write the app in the stack `{input.Stack}` (the person chose it, or the app is written in it already).";

        return text
            .Replace("{{STACK_CHOICE}}", stackChoice, StringComparison.Ordinal)
            .Replace("{{SLUG}}", input.Slug, StringComparison.Ordinal)
            .Replace("{{MATUI_VERSION}}", input.MatUiVersion, StringComparison.Ordinal)
            .Replace("{{MATUI_ICONS}}", string.Join(", ", input.MatUiIcons), StringComparison.Ordinal)
            .Replace("{{MATUI_DOTNET}}", s.MatUi ? Read("matui-dotnet.md").TrimEnd() : string.Empty, StringComparison.Ordinal)
            .Replace("{{MATUI_NODE}}", s.MatUi ? Read("matui-node.md").TrimEnd() : string.Empty, StringComparison.Ordinal);
    }

    /// <summary>Every file of the instructions (the tests check each one is used and has no placeholder left).</summary>
    public static IReadOnlyList<string> All()
        => typeof(BuilderInstructions).Assembly.GetManifestResourceNames()
            .Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal))
            .Select(n => n[ResourcePrefix.Length..])
            .Order(StringComparer.Ordinal)
            .ToList();

    public static string Read(string part)
    {
        using var stream = typeof(BuilderInstructions).Assembly.GetManifestResourceStream(ResourcePrefix + part)
            ?? throw new InvalidOperationException($"The instructions have no part {part}.");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}
