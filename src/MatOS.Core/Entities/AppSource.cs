namespace MatOS.Core.Entities;

/// <summary>
/// An app source (docs/ARCHITECTURE.md "App sources"): a Git repository whose catalog entries show in the store. MatOS fetches it as a job (the commit through
/// git's <c>info/refs</c>, the files as the host's archive) into <c>/data/sources/&lt;Id&gt;/repo</c>; the catalog reads them from there. The first source wins
/// an id; an entry can never replace a built-in one, an engine or one of the owner's own files.
/// </summary>
public class AppSource : AuditableEntity
{
    /// <summary>What the store's pill and filter call it.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>The address of the repository (<c>https://github.com/owner/repo</c>), without <c>.git</c> and without a slash at the end.</summary>
    public string Url { get; set; } = string.Empty;

    /// <summary>The branch to read; null = the repository's default branch.</summary>
    public string? Branch { get; set; }

    /// <summary>The folder inside the repository with the entries (<c>apps</c>); null = the root.</summary>
    public string? Path { get; set; }

    /// <summary>The access token of a private repository, protected with the secret protector; never shown again.</summary>
    public string? TokenProtected { get; set; }

    /// <summary>A source that is off is not fetched and its apps leave the store.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// The official store of MatOS (not settable in the settings yet: kept for the store run from MatOS Services). Its apps keep the state their entry names;
    /// every other source's apps are <c>third-party</c>.
    /// </summary>
    public bool Official { get; set; }

    /// <summary>When the last fetch ended (with or without an error).</summary>
    public DateTime? LastFetchDate { get; set; }

    /// <summary>When the last fetch ended well: the files in the folder are of then.</summary>
    public DateTime? LastSuccessDate { get; set; }

    /// <summary>The commit the files in the folder are of.</summary>
    public string? Commit { get; set; }

    /// <summary>The branch that was read (the default branch when <see cref="Branch"/> is null).</summary>
    public string? FetchedBranch { get; set; }

    /// <summary>Why the last fetch failed, in plain words; null when it went well. The files of the last good fetch stay.</summary>
    public string? FetchError { get; set; }

    /// <summary>The job of the last fetch that was queued: its log says what happened, and while it waits or runs the page says so.</summary>
    public long? FetchJobId { get; set; }
}
