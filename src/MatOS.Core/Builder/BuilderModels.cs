using System.Text.Json;
using System.Text.Json.Serialization;

namespace MatOS.Core.Builder;

/// <summary>
/// What a person switched on for a built app (docs/ARCHITECTURE.md "The App Builder", "Mattiverse on request"): the look of MatUi and the capabilities of the family.
/// Without a switch the app is a plain app that does all of it itself.
/// </summary>
public sealed record BuilderSwitches(bool MatUi, bool Identity, bool Ai, bool Mail, bool Notify, bool Platform)
{
    /// <summary>A plain app: nothing of the family.</summary>
    public static readonly BuilderSwitches None = new(false, false, false, false, false, false);

    /// <summary>The words of the switches that are on, for the page of an app.</summary>
    public IReadOnlyList<string> Labels()
    {
        var labels = new List<string>();
        if (MatUi) labels.Add("MatUi look");
        if (Identity) labels.Add("Sign-in with MatIdentity");
        if (Ai) labels.Add("AI through MatAi");
        if (Mail) labels.Add("Mail through MatSMTP");
        if (Notify) labels.Add("Notifications");
        if (Platform) labels.Add("Home screen and /api");
        return labels;
    }
}

/// <summary>The stacks the builder offers. <see cref="Auto"/> leaves the choice to the instructions (".NET for an app with data, plain Node for a small one").</summary>
public static class BuilderStacks
{
    public const string Auto = "auto";
    public const string DotNet = "dotnet";
    public const string Node = "node";
    public const string Static = "static";

    public static readonly IReadOnlyList<string> All = [Auto, DotNet, Node, Static];

    public static bool IsKnown(string? stack) => stack is not null && All.Contains(stack);

    public static string Label(string? stack) => stack switch
    {
        DotNet => ".NET 10 (Razor Pages, SQLite)",
        Node => "Node.js",
        Static => "Static web page",
        _ => "Let the builder choose",
    };
}

/// <summary>Where a version of a built app is.</summary>
public enum BuildState
{
    /// <summary>Queued: the job has not started.</summary>
    Queued = 0,

    /// <summary>The AI writes the files.</summary>
    Writing = 1,

    /// <summary>Docker builds the image.</summary>
    Building = 2,

    /// <summary>The image is there.</summary>
    Built = 3,

    /// <summary>Writing or building did not work: the app stays on the version before.</summary>
    Failed = 4,
}

/// <summary>
/// The small manifest the AI answers beside the files (<see cref="BuilderOutput"/>). Everything MatOS needs to run the app and nothing more: the compose file is
/// MatOS's (<see cref="BuiltEntry"/>), so the AI never chooses host ports, mounts or privileges.
/// </summary>
public sealed class BuilderManifest
{
    public string Name { get; set; } = string.Empty;

    public string Tagline { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Category { get; set; } = "Productivity";

    /// <summary>The accent of the app's icon and look, <c>#rrggbb</c>.</summary>
    public string Accent { get; set; } = string.Empty;

    /// <summary>The stack the app was written in (one of <see cref="BuilderStacks"/>, never <c>auto</c>).</summary>
    public string Stack { get; set; } = string.Empty;

    /// <summary>The port the app listens on inside its container.</summary>
    public int Port { get; set; } = DefaultPort;

    /// <summary>The folder inside the container where the app keeps its data (a volume).</summary>
    public string DataPath { get; set; } = DefaultDataPath;

    /// <summary>What was built or changed, in one to three sentences for the person.</summary>
    public string Summary { get; set; } = string.Empty;

    /// <summary>
    /// The path that answers <c>ok</c> when the app is ready (the smoke test of MatOS asks it before a version counts). Empty in a manifest of before it existed:
    /// the smoke test then asks <c>/</c> only (an answer of the AI always gets one, <see cref="BuilderOutput.NormalizeExtras"/>).
    /// </summary>
    public string HealthPath { get; set; } = string.Empty;

    /// <summary>The settings the app reads from environment variables: MatOS asks for them at the install and on the page Settings (catalog variables).</summary>
    public List<BuilderOption>? Options { get; set; } = [];

    /// <summary>More folders of the app's own, each a volume of its own (the data folder is one already).</summary>
    public List<BuilderVolume>? Volumes { get; set; } = [];

    /// <summary>Containers MatOS runs beside the app, from a fixed list (<see cref="BuilderCompanions"/>).</summary>
    public List<string>? Companions { get; set; } = [];

    public const int DefaultPort = 8080;

    public const string DefaultDataPath = "/data";

    public const string DefaultHealthPath = "/healthz";

    /// <summary>The options, volumes and companions, never null (an answer of the AI may send null).</summary>
    [JsonIgnore]
    public IReadOnlyList<BuilderOption> OptionList => Options ?? [];

    [JsonIgnore]
    public IReadOnlyList<BuilderVolume> VolumeList => Volumes ?? [];

    [JsonIgnore]
    public IReadOnlyList<string> CompanionList => Companions ?? [];

    /// <summary>The categories of the store (docs/CATALOG.md "The store"), without System.</summary>
    public static readonly IReadOnlyList<string> Categories =
        ["Productivity", "Files", "Media", "Communication", "Business", "Finance", "Developer", "Fun", "Monitoring", "Tools", "Websites"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.Never };

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    public static BuilderManifest? FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<BuilderManifest>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
