using MatOS.Core.Apps;

namespace MatOS.Core.Builder;

/// <summary>What a person asks the builder for: a new app.</summary>
public sealed record NewAppRequest(string? Name, string? Description, string? Stack, BuilderSwitches Switches, bool PlanFirst = false);

/// <summary>The rules of the App Builder's forms and names (pure, tested).</summary>
public static class BuilderRules
{
    public const int MinDescription = 10;
    public const int MaxDescription = 8000;
    public const int MaxPrompt = 8000;
    public const int MaxName = 40;

    /// <summary>How often a version goes back to the AI with the problems of its source, its build or its start.</summary>
    public const int MaxFixes = 3;

    /// <summary>How many built versions keep their image besides the one in use and the one installed (older ones are built again from their zip when used).</summary>
    public const int KeepImages = 3;

    /// <summary>The versions whose images are removed after a build: every built one but the newest <see cref="KeepImages"/>, the current and the applied.</summary>
    public static IReadOnlyList<int> ImagesToPrune(IEnumerable<int> built, int current, int applied)
    {
        var newest = built.OrderByDescending(n => n).Take(KeepImages).ToHashSet();
        return built.Where(n => !newest.Contains(n) && n != current && n != applied).Order().ToList();
    }

    /// <summary>What a request to switch capabilities on or off asks the AI for, in the person's words.</summary>
    public static string? SwitchPrompt(BuilderSwitches from, BuilderSwitches to)
    {
        var on = to.Labels().Except(from.Labels()).ToList();
        var off = from.Labels().Except(to.Labels()).ToList();
        if (on.Count == 0 && off.Count == 0)
        {
            return null;
        }

        var parts = new List<string>();
        if (on.Count > 0)
        {
            parts.Add("Switch on " + string.Join(", ", on) + " (follow their sections of the instructions)");
        }

        if (off.Count > 0)
        {
            parts.Add("switch off " + string.Join(", ", off) + " and remove what the app did with it");
        }

        return string.Join("; ", parts) + ". Keep everything else as it is.";
    }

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

    /// <summary>The longest name of a model the person may choose for an app.</summary>
    public const int MaxModel = 120;

    /// <summary>
    /// The model a person chose for an app (Settings, the chip of the composer): trimmed, and empty is null, the model of the binding. An error instead when it is
    /// longer than <see cref="MaxModel"/>.
    /// </summary>
    public static (string? Model, string? Error) CleanModel(string? model)
    {
        var text = model?.Trim() ?? string.Empty;
        return text.Length switch
        {
            0 => (null, null),
            > MaxModel => (null, $"At most {MaxModel} characters."),
            _ => (text, null),
        };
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
