using MatOS.Core.Builder;

namespace MatOS.Core.Entities;

/// <summary>
/// An app of the App Builder (docs/ARCHITECTURE.md "The App Builder"): what the person asked for, the switches of the family, its versions and, once installed, the
/// app it runs as. The source of every version is in the volume <see cref="SourceVolume"/> (made through MatDock), not here.
/// </summary>
public class BuiltApp : AuditableEntity
{
    /// <summary>Lowercase letters, digits and dashes; the slug of the installed app and of its catalog entry (<c>made-&lt;slug&gt;</c>).</summary>
    public string Slug { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    /// <summary>The first description, as the person wrote it.</summary>
    public string Description { get; set; } = string.Empty;

    /// <summary>The stack asked for (<see cref="BuilderStacks"/>); the one used is in the manifest.</summary>
    public string Stack { get; set; } = BuilderStacks.Auto;

    public bool UseMatUi { get; set; }

    public bool UseIdentity { get; set; }

    public bool UseAi { get; set; }

    public bool UseMail { get; set; }

    public bool UseNotify { get; set; }

    public bool UsePlatform { get; set; }

    /// <summary>The Docker volume with the source and the versions (<c>&lt;prefix&gt;-&lt;slug&gt;-source</c>).</summary>
    public string SourceVolume { get; set; } = string.Empty;

    /// <summary>The version the app is on: the one installed, or the newest built one before an install. 0 before the first was built.</summary>
    public int CurrentVersion { get; set; }

    /// <summary>The manifest of <see cref="CurrentVersion"/> (JSON of <see cref="BuilderManifest"/>).</summary>
    public string? ManifestJson { get; set; }

    /// <summary>The icon of <see cref="CurrentVersion"/>, checked by <see cref="SvgIcon"/>.</summary>
    public string? IconSvg { get; set; }

    /// <summary>The app it is installed as, or null.</summary>
    public long? InstalledAppId { get; set; }

    /// <summary>The version the installed app runs (its catalog entry names that image); 0 while it is not installed. With <see cref="AutoApply"/> it follows <see cref="CurrentVersion"/>.</summary>
    public int AppliedVersion { get; set; }

    /// <summary>Whether a new version is applied to the installed app as soon as it is built (true), or waits until the person applies it.</summary>
    public bool AutoApply { get; set; } = true;

    /// <summary>The model of MatAi this app is written with (one MatAi lists), or null: the model of the binding.</summary>
    public string? Model { get; set; }

    /// <summary>What the person set on the page Settings and the AI keeps (JSON of <see cref="BuilderLocks"/>: name, tagline, description, category, accent), or null.</summary>
    public string? LocksJson { get; set; }

    /// <summary>The person gave the icon (an SVG uploaded): every version keeps it.</summary>
    public bool IconLocked { get; set; }

    public ICollection<BuiltVersion> Versions { get; set; } = new List<BuiltVersion>();

    /// <summary>The conversation with the AI apart from the versions (the questions asked and the answers, the plan).</summary>
    public ICollection<BuiltMessage> Messages { get; set; } = new List<BuiltMessage>();

    public BuilderSwitches Switches => new(UseMatUi, UseIdentity, UseAi, UseMail, UseNotify, UsePlatform);
}

/// <summary>One version of a built app: the prompt that asked for it, what the AI said it did, and whether it was built.</summary>
public class BuiltVersion : AuditableEntity
{
    public long BuiltAppId { get; set; }

    public BuiltApp? BuiltApp { get; set; }

    /// <summary>1, 2, 3 ... per app.</summary>
    public int Number { get; set; }

    /// <summary>What the person asked for.</summary>
    public string Prompt { get; set; } = string.Empty;

    /// <summary>The version it was asked on (the files the AI changed); null for the first, or when it was a version taken back (<see cref="RestoredFrom"/>).</summary>
    public int? BasedOn { get; set; }

    /// <summary>A version made by taking an earlier one back: its files are that version's.</summary>
    public int? RestoredFrom { get; set; }

    public BuildState State { get; set; } = BuildState.Queued;

    /// <summary>What the AI said it built or changed.</summary>
    public string? Summary { get; set; }

    /// <summary>Why it failed, in a sentence.</summary>
    public string? Error { get; set; }

    /// <summary>The job that wrote and built it.</summary>
    public long? JobId { get; set; }

    /// <summary>The image built (<c>matos-made/&lt;slug&gt;:&lt;n&gt;</c>), once built.</summary>
    public string? Image { get; set; }

    /// <summary>The manifest of this version (JSON).</summary>
    public string? ManifestJson { get; set; }

    /// <summary>How many files the tree has, and how many changed from the one before.</summary>
    public int FileCount { get; set; }

    public int ChangedCount { get; set; }

    /// <summary>How many tokens the AI used for it (all attempts), when MatAi said.</summary>
    public int Tokens { get; set; }

    /// <summary>What was checked of it (JSON of a list of <see cref="BuildCheck"/>): the source, the image, the start, the answer, the icon.</summary>
    public string? ChecksJson { get; set; }

    /// <summary>The switches this version is written for when they differ from the app's (switched on the page Settings), or null; the app takes them once it is built.</summary>
    public string? SwitchesJson { get; set; }

    /// <summary>More the AI is given with the prompt that the page does not show as it (the answers to the plan, the log of the installed app), or null.</summary>
    public string? Context { get; set; }

    /// <summary>How often the AI fixed it (a refused source, a failed build or start).</summary>
    public int Fixes { get; set; }
}

/// <summary>
/// One message of the conversation with the AI that is not a version (docs/ARCHITECTURE.md "The App Builder", "The conversation"): what the person asked
/// (<see cref="BuilderMessageKind.Ask"/>, the description of a plan) and what the AI answered (a reply, a plan with its questions). The versions are the other half of
/// the conversation, with their prompts and summaries; the page puts both in the order of their time.
/// </summary>
public class BuiltMessage : AuditableEntity
{
    public long BuiltAppId { get; set; }

    public BuiltApp? BuiltApp { get; set; }

    public BuilderMessageKind Kind { get; set; }

    /// <summary>The words: the person's question, or the AI's answer once it is written.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Where an answer of the AI is (a question of the person is <see cref="BuilderMessageState.Done"/> at once).</summary>
    public BuilderMessageState State { get; set; } = BuilderMessageState.Done;

    /// <summary>The questions of the AI with their suggested answers (JSON of a list of <see cref="BuilderQuestion"/>), or null.</summary>
    public string? QuestionsJson { get; set; }

    /// <summary>Changes the AI suggests, each one a button that builds it (JSON of a list of strings), or null.</summary>
    public string? SuggestionsJson { get; set; }

    /// <summary>The job that writes the answer.</summary>
    public long? JobId { get; set; }

    public int Tokens { get; set; }

    /// <summary>Why the answer failed, in a sentence.</summary>
    public string? Error { get; set; }

    /// <summary>The person's answers to its questions, as the AI got them ("- question → answer" lines), or null while they are open.</summary>
    public string? Answers { get; set; }

    /// <summary>A plan that was built: the version it became.</summary>
    public int? BuiltAs { get; set; }
}
