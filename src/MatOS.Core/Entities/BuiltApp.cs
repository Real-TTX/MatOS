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

    public ICollection<BuiltVersion> Versions { get; set; } = new List<BuiltVersion>();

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
}
