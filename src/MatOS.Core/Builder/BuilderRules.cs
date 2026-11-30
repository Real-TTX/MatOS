using MatOS.Core.Apps;

namespace MatOS.Core.Builder;

/// <summary>What a person asks the builder for: a new app.</summary>
public sealed record NewAppRequest(string? Name, string? Description, string? Stack, BuilderSwitches Switches);

/// <summary>The rules of the App Builder's forms and names (pure, tested).</summary>
public static class BuilderRules
{
    public const int MinDescription = 10;
    public const int MaxDescription = 8000;
    public const int MaxPrompt = 8000;
    public const int MaxName = 40;

    /// <summary>How often a version goes back to the AI with the problems of its source or its build.</summary>
    public const int MaxFixes = 2;

    /// <summary>What is wrong with a request for a new app, by the field it belongs to (empty when nothing is).</summary>
    public static Dictionary<string, string> CheckNew(NewAppRequest request)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var description = request.Description?.Trim() ?? string.Empty;
        if (description.Length < MinDescription)
        {
            errors["Description"] = "Describe the app in a few sentences: what it is for, what it keeps, what you do with it.";
        }
        else if (description.Length > MaxDescription)
        {
            errors["Description"] = $"At most {MaxDescription} characters.";
        }

        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length > MaxName)
        {
            errors["Name"] = $"At most {MaxName} characters.";
        }
        else if (name.Length > 0 && AppService.Slugify(name) is null)
        {
            errors["Name"] = "Use letters or digits in the name.";
        }

        if (!BuilderStacks.IsKnown(request.Stack))
        {
            errors["Stack"] = "Choose a stack.";
        }
        else if (request.Stack == BuilderStacks.Static && BuilderInstructions.NeedsServer(request.Switches))
        {
            errors["Stack"] = "A static page has no server of its own: it cannot have the MatUi look, the sign-in, AI, mail, notifications or /api. Choose another stack, or switch those off.";
        }

        return errors;
    }

    /// <summary>What is wrong with a change asked for, or null.</summary>
    public static string? CheckPrompt(string? prompt)
    {
        var text = prompt?.Trim() ?? string.Empty;
        return text.Length switch
        {
            < 3 => "Say what should change.",
            > MaxPrompt => $"At most {MaxPrompt} characters.",
            _ => null,
        };
    }

    /// <summary>The slug a new app starts from: its name, else the first words of the description, else <c>app</c>.</summary>
    public static string SlugFrom(string? name, string? description)
    {
        if (!string.IsNullOrWhiteSpace(name) && AppService.Slugify(name) is { } fromName)
        {
            return Cut(fromName);
        }

        var words = (description ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(3);
        return AppService.Slugify(string.Join(' ', words)) is { } fromWords ? Cut(fromWords) : "app";
    }

    /// <summary>The volume of the source of an app: the compose project of the app plus <c>-source</c>.</summary>
    public static string VolumeName(string projectName) => projectName + "-source";

    /// <summary>The stack of a tree when the manifest did not say: a project file of .NET, a package of Node, else a static page.</summary>
    public static string StackOf(IReadOnlyDictionary<string, string> tree)
        => tree.Keys.Any(k => k.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)) ? BuilderStacks.DotNet
            : tree.ContainsKey("package.json") ? BuilderStacks.Node
            : BuilderStacks.Static;

    /// <summary>The full path of a file of a tree below <paramref name="root"/>, or null when it would lead out of it.</summary>
    public static string? PathIn(string root, string relative)
    {
        if (BuilderChecks.PathProblem(relative) is not null)
        {
            return null;
        }

        var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        var start = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(start, StringComparison.Ordinal) ? full : null;
    }

    private static string Cut(string slug) => slug.Length <= 30 ? slug : slug[..30].TrimEnd('-');
}
