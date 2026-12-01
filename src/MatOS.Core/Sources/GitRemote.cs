using System.Text;
using System.Text.RegularExpressions;

namespace MatOS.Core.Sources;

/// <summary>
/// The address of a Git repository and what MatOS reads of it without a <c>git</c> of its own (the image has none, docs/ARCHITECTURE.md "App sources"): the
/// refs from git's smart HTTP (<c>info/refs?service=git-upload-pack</c>, which every Git host answers) and the files as the host's archive of that commit
/// (GitHub, GitLab, Bitbucket, Gitea, Forgejo and Codeberg; an unknown host is tried as Gitea and as GitLab). Pure: the fetch is <see cref="SourceFetcher"/>.
/// </summary>
public sealed partial record GitRemote(string Scheme, string Host, int? Port, string RepoPath)
{
    /// <summary>The address without <c>.git</c> and without a slash at the end (<c>https://github.com/owner/repo</c>).</summary>
    public string Url => $"{Scheme}://{Authority}/{RepoPath}";

    private string Authority => Port is { } port ? $"{Host}:{port}" : Host;

    /// <summary>The last part of the path: the name of the repository.</summary>
    public string Name => RepoPath[(RepoPath.LastIndexOf('/') + 1)..];

    public bool IsGitHub => Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) || Host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase);

    public bool IsGitLab => Host.Contains("gitlab", StringComparison.OrdinalIgnoreCase);

    public bool IsBitbucket => Host.Equals("bitbucket.org", StringComparison.OrdinalIgnoreCase);

    public bool IsSecure => Scheme == "https";

    /// <summary>
    /// Reads an address as the person typed it: <c>https://github.com/owner/repo</c>, with or without <c>.git</c> and a slash at the end. Null with
    /// <paramref name="error"/> for anything else (another scheme, an SSH address, a user name or a token in the address, no owner and repository).
    /// </summary>
    public static GitRemote? Parse(string? text, out string? error)
    {
        error = null;
        var value = text?.Trim() ?? string.Empty;
        if (value.Length == 0)
        {
            error = "Please enter the address of the repository.";
            return null;
        }

        if (value.StartsWith("git@", StringComparison.OrdinalIgnoreCase) || value.StartsWith("ssh://", StringComparison.OrdinalIgnoreCase))
        {
            error = "MatOS reads a repository over https: use its https address (https://github.com/owner/repo), not the SSH one.";
            return null;
        }

        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            error = "The address of a repository starts with https:// (for example https://github.com/owner/repo).";
            return null;
        }

        if (uri.UserInfo.Length > 0)
        {
            error = "Leave the user name and the token out of the address: a private repository's token goes into the field Access token.";
            return null;
        }

        if (uri.Query.Length > 0 || uri.Fragment.Length > 0)
        {
            error = "The address of a repository has no ? or # part.";
            return null;
        }

        var path = Uri.UnescapeDataString(uri.AbsolutePath).Trim('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase))
        {
            path = path[..^4];
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 2 || segments.Any(s => !SegmentRegex().IsMatch(s) || s is "." or ".."))
        {
            error = "The address names no repository: it is the host, then the owner and the repository (https://github.com/owner/repo).";
            return null;
        }

        return new GitRemote(uri.Scheme, uri.Host.ToLowerInvariant(), uri.IsDefaultPort ? null : uri.Port, string.Join('/', segments));
    }

    /// <summary>Where git asks for the refs: the smart HTTP advertisement of <c>git-upload-pack</c>.</summary>
    public string RefsUrl => $"{Url}.git/info/refs?service=git-upload-pack";

    /// <summary>The user name that goes with an access token over basic auth (GitHub's and GitLab's conventions; Gitea and Forgejo take any).</summary>
    public string TokenUser => IsGitHub ? "x-access-token" : IsGitLab ? "oauth2" : "matos";

    /// <summary>
    /// The archives (zip) of one commit to try in order, each with how it carries a token: GitHub through its API (codeload without a token), GitLab through
    /// its API, Bitbucket, and for any other host Gitea's (Forgejo, Codeberg) and then GitLab's address of the web page.
    /// </summary>
    public IReadOnlyList<ArchiveCandidate> ArchivesOf(string commit, bool withToken)
    {
        var sha = Uri.EscapeDataString(commit);
        if (IsGitHub)
        {
            return withToken
                ? [new ArchiveCandidate($"https://api.github.com/repos/{RepoPath}/zipball/{sha}", TokenStyle.Bearer)]
                : [new ArchiveCandidate($"https://codeload.github.com/{RepoPath}/zip/{sha}", TokenStyle.None)];
        }

        var gitLabApi = new ArchiveCandidate($"{Scheme}://{Authority}/api/v4/projects/{Uri.EscapeDataString(RepoPath)}/repository/archive.zip?sha={sha}", TokenStyle.PrivateToken);
        if (IsGitLab)
        {
            return [gitLabApi];
        }

        if (IsBitbucket)
        {
            return [new ArchiveCandidate($"{Url}/get/{sha}.zip", TokenStyle.Bearer)];
        }

        return
        [
            new ArchiveCandidate($"{Url}/archive/{sha}.zip", TokenStyle.Token),
            gitLabApi,
        ];
    }

    /// <summary>
    /// Reads git's ref advertisement (pkt-lines: <c># service=git-upload-pack</c>, a flush, then <c>&lt;sha&gt; &lt;ref&gt;</c>, the first one with the capabilities
    /// after a NUL). Returns the refs and the branch HEAD points to (<c>symref=HEAD:refs/heads/main</c>), or null when the body is not an advertisement.
    /// </summary>
    public static GitRefs? ParseRefs(byte[] body)
    {
        var refs = new Dictionary<string, string>(StringComparer.Ordinal);
        string? head = null;
        string? headSha = null;
        var position = 0;
        var sawService = false;
        while (position + 4 <= body.Length)
        {
            if (!int.TryParse(Encoding.ASCII.GetString(body, position, 4), System.Globalization.NumberStyles.HexNumber, null, out var length))
            {
                return null;
            }

            if (length == 0)
            {
                position += 4;
                continue;
            }

            if (length < 4 || position + length > body.Length)
            {
                return null;
            }

            var line = Encoding.UTF8.GetString(body, position + 4, length - 4).TrimEnd('\n');
            position += length;
            if (line.StartsWith("# service=", StringComparison.Ordinal))
            {
                sawService = true;
                continue;
            }

            var nul = line.IndexOf('\0');
            var refPart = nul >= 0 ? line[..nul] : line;
            if (nul >= 0)
            {
                foreach (var capability in line[(nul + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries))
                {
                    if (capability.StartsWith("symref=HEAD:", StringComparison.Ordinal))
                    {
                        head = capability["symref=HEAD:".Length..];
                    }
                }
            }

            var space = refPart.IndexOf(' ');
            if (space != 40 && space != 64)
            {
                continue;
            }

            var sha = refPart[..space];
            var name = refPart[(space + 1)..];
            if (name == "HEAD")
            {
                headSha = sha;
            }
            else if (!name.EndsWith("^{}", StringComparison.Ordinal))
            {
                refs[name] = sha;
            }
        }

        if (!sawService && refs.Count == 0 && headSha is null)
        {
            return null;
        }

        // An old server names no symref: HEAD is the branch with the same commit (main or master first).
        if (head is null && headSha is not null)
        {
            head = refs.Where(r => r.Value == headSha && r.Key.StartsWith("refs/heads/", StringComparison.Ordinal))
                .OrderBy(r => r.Key is "refs/heads/main" or "refs/heads/master" ? 0 : 1)
                .Select(r => r.Key)
                .FirstOrDefault();
        }

        return new GitRefs(refs, head);
    }

    [GeneratedRegex(@"^[A-Za-z0-9._~-]+$")]
    private static partial Regex SegmentRegex();
}

/// <summary>The refs of a repository: <c>refs/heads/main</c> → its commit, and the branch HEAD names (null for an empty repository).</summary>
public sealed record GitRefs(IReadOnlyDictionary<string, string> Refs, string? Head)
{
    /// <summary>
    /// The branch to read and its commit: <paramref name="branch"/> when given (<c>main</c> or <c>refs/heads/main</c>), else the default branch. Null with
    /// <paramref name="error"/> when there is none.
    /// </summary>
    public (string Branch, string Commit)? Resolve(string? branch, out string? error)
    {
        error = null;
        var wanted = string.IsNullOrWhiteSpace(branch) ? Head : branch.Trim().StartsWith("refs/", StringComparison.Ordinal) ? branch.Trim() : "refs/heads/" + branch.Trim();
        if (wanted is null)
        {
            error = "The repository is empty: it has no branch yet.";
            return null;
        }

        if (!Refs.TryGetValue(wanted, out var commit))
        {
            error = string.IsNullOrWhiteSpace(branch)
                ? "The default branch of the repository could not be found."
                : $"The repository has no branch {branch.Trim()}.";
            return null;
        }

        var name = wanted.StartsWith("refs/heads/", StringComparison.Ordinal) ? wanted["refs/heads/".Length..] : wanted;
        return (name, commit);
    }
}

/// <summary>One address of an archive and how the request carries the access token there.</summary>
public sealed record ArchiveCandidate(string Url, TokenStyle Token);

/// <summary>How a host takes an access token for its archive.</summary>
public enum TokenStyle
{
    /// <summary>A public archive: no token is sent.</summary>
    None,

    /// <summary><c>Authorization: Bearer &lt;token&gt;</c> (GitHub's API, Bitbucket).</summary>
    Bearer,

    /// <summary><c>Authorization: token &lt;token&gt;</c> (Gitea, Forgejo).</summary>
    Token,

    /// <summary><c>PRIVATE-TOKEN: &lt;token&gt;</c> (GitLab).</summary>
    PrivateToken,
}
