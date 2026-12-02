using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using MatOS.Core.Configuration;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Sources;

/// <summary>Why a fetch of an app source failed, in plain words for the page of the source.</summary>
public sealed class SourceFetchException(string message) : Exception(message);

/// <summary>What a fetch read: the branch, its commit, and whether the files changed (false: the commit was the one already there).</summary>
public sealed record SourceFetchResult(string Branch, string Commit, bool Changed);

/// <summary>
/// Fetches an app source (docs/ARCHITECTURE.md "App sources") without a <c>git</c> of its own: the commit of the branch from git's ref advertisement, then the
/// archive of that commit from the host (<see cref="GitRemote.ArchivesOf"/>), unpacked into <c>sources/&lt;id&gt;/next</c> with only the entries and their
/// pictures (<see cref="SourceFolder.IsKept"/>) and then put in place of <c>repo</c>. A fetch that fails leaves the files of the last good one.
/// Runs in a job only (never in a request).
/// </summary>
public sealed class SourceFetcher
{
    public const string HttpClientName = "app-sources";

    /// <summary>The largest archive downloaded.</summary>
    public const long MaxArchiveBytes = 50L * 1024 * 1024;

    /// <summary>The most a repository may unpack to (only the files kept count).</summary>
    public const long MaxUnpackedBytes = 100L * 1024 * 1024;

    /// <summary>The most files kept of a repository.</summary>
    public const int MaxFiles = 5000;

    /// <summary>The largest single file kept (an entry or a picture).</summary>
    public const long MaxFileBytes = 10L * 1024 * 1024;

    /// <summary>
    /// What git's own client sends: some hosts answer the smart protocol only to a client that names itself like git (libgit2 does the same).
    /// </summary>
    private const string UserAgent = "git/2.0 (MatOS)";

    private readonly IHttpClientFactory _http;
    private readonly AppPaths _paths;
    private readonly ILogger<SourceFetcher> _logger;

    public SourceFetcher(IHttpClientFactory http, AppPaths paths, ILogger<SourceFetcher> logger)
    {
        _logger = logger;
        _http = http;
        _paths = paths;
    }

    public async Task<SourceFetchResult> FetchAsync(long sourceId, string url, string? branch, string? lastCommit, string? token, Action<string> log, CancellationToken ct)
    {
        var remote = GitRemote.Parse(url, out var error) ?? throw new SourceFetchException(error!);
        if (token is not null && !remote.IsSecure)
        {
            throw new SourceFetchException("An access token is only sent over https: use the https address of the repository.");
        }

        var client = _http.CreateClient(HttpClientName);
        log($"Asking {remote.Host} for the branches of {remote.RepoPath} ...");
        var refs = await ReadRefsAsync(client, remote, token, ct);
        var resolved = refs.Resolve(branch, out error) ?? throw new SourceFetchException(error!);
        log($"Branch {resolved.Branch} is at {Short(resolved.Commit)}.");

        var repo = _paths.SourceRepo(sourceId);
        if (resolved.Commit == lastCommit && Directory.Exists(repo))
        {
            log("Nothing new since the last fetch.");
            return new SourceFetchResult(resolved.Branch, resolved.Commit, false);
        }

        var archive = await DownloadAsync(client, remote, resolved.Commit, token, log, ct);
        var folder = _paths.SourceFolder(sourceId);
        var next = Path.Combine(folder, "next");
        if (Directory.Exists(next))
        {
            Directory.Delete(next, recursive: true);
        }

        Directory.CreateDirectory(next);
        try
        {
            var (files, bytes) = Unpack(archive, next);
            log($"Unpacked {files} {(files == 1 ? "file" : "files")} ({bytes / 1024} KB): the entries and their pictures.");
            if (Directory.Exists(repo))
            {
                Directory.Delete(repo, recursive: true);
            }

            Directory.Move(next, repo);
        }
        catch
        {
            if (Directory.Exists(next))
            {
                Directory.Delete(next, recursive: true);
            }

            throw;
        }

        return new SourceFetchResult(resolved.Branch, resolved.Commit, true);
    }

    /// <summary>Removes the files of a source (it was deleted).</summary>
    public void Remove(long sourceId)
    {
        var folder = _paths.SourceFolder(sourceId);
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static async Task<GitRefs> ReadRefsAsync(HttpClient client, GitRemote remote, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, remote.RefsUrl);
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{remote.TokenUser}:{token}")));
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new SourceFetchException($"{remote.Host} could not be reached: {ex.Message}");
        }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new SourceFetchException($"{remote.Host} did not answer in time.");
        }

        using (response)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
            {
                throw new SourceFetchException(token is null
                    ? $"{remote.Url} was not found, or it is private: a private repository needs an access token."
                    : $"{remote.Url} was not found, or the access token may not read it.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new SourceFetchException($"{remote.Host} answered {(int)response.StatusCode} {response.ReasonPhrase} for the branches of the repository.");
            }

            var body = await ReadLimitedAsync(response, 4 * 1024 * 1024, ct)
                ?? throw new SourceFetchException("The list of branches of the repository is too large.");
            return GitRemote.ParseRefs(body) ?? throw new SourceFetchException($"{remote.Url} answers, but not as a Git repository.");
        }
    }

    private async Task<byte[]> DownloadAsync(HttpClient client, GitRemote remote, string commit, string? token, Action<string> log, CancellationToken ct)
    {
        string? last = null;
        foreach (var candidate in remote.ArchivesOf(commit, token is not null))
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, candidate.Url);
            request.Headers.TryAddWithoutValidation("User-Agent", "MatOS");
            if (token is not null)
            {
                switch (candidate.Token)
                {
                    case TokenStyle.Bearer:
                        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                        break;
                    case TokenStyle.Token:
                        request.Headers.Authorization = new AuthenticationHeaderValue("token", token);
                        break;
                    case TokenStyle.PrivateToken:
                        request.Headers.TryAddWithoutValidation("PRIVATE-TOKEN", token);
                        break;
                }
            }

            try
            {
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!response.IsSuccessStatusCode)
                {
                    last = $"{(int)response.StatusCode} {response.ReasonPhrase}";
                    continue;
                }

                var body = await ReadLimitedAsync(response, MaxArchiveBytes, ct)
                    ?? throw new SourceFetchException($"The archive of the repository is larger than {MaxArchiveBytes / 1024 / 1024} MB.");
                if (body.Length < 4 || body[0] != (byte)'P' || body[1] != (byte)'K')
                {
                    last = "not a zip archive";
                    continue;
                }

                log($"Downloaded the archive of {Short(commit)} ({body.Length / 1024} KB).");
                return body;
            }
            catch (HttpRequestException ex)
            {
                _logger.LogDebug(ex, "An archive of {Host} could not be downloaded, trying the next way", remote.Host);
                last = ex.Message;
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "An archive of {Host} did not come in time, trying the next way", remote.Host);
                last = "no answer in time";
            }
        }

        throw new SourceFetchException(
            $"{remote.Host} gives no archive of the repository ({last}). MatOS reads GitHub, GitLab, Bitbucket, Gitea, Forgejo and Codeberg; another host needs one of their archive addresses.");
    }

    /// <summary>
    /// Unpacks the files a source keeps (<see cref="SourceFolder.IsKept"/>) into <paramref name="target"/>, without the one folder the hosts put around the
    /// repository. Nothing leaves the folder (no rooted path, no <c>..</c>, no link), and the limits hold.
    /// </summary>
    public static (int Files, long Bytes) Unpack(byte[] archive, string target)
    {
        using var zip = new ZipArchive(new MemoryStream(archive), ZipArchiveMode.Read);
        var entries = zip.Entries.Where(e => e.FullName.Length > 0).ToList();
        var top = entries.Select(e => e.FullName.Replace('\\', '/').Split('/')[0]).Distinct(StringComparer.Ordinal).ToList();
        var prefix = top.Count == 1 && entries.All(e => e.FullName.Replace('\\', '/').Contains('/')) ? top[0] + "/" : string.Empty;
        var root = Path.GetFullPath(target);
        var files = 0;
        long bytes = 0;
        foreach (var entry in entries)
        {
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/') || !name.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            var relative = name[prefix.Length..];
            var isLink = ((entry.ExternalAttributes >> 16) & 0xF000) == 0xA000;
            if (relative.Length == 0 || isLink || !SourceFolder.IsKept(relative) || relative.Split('/').Any(s => s is "" or "." or "..") || relative.Contains(':'))
            {
                continue;
            }

            var path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            if (entry.Length > MaxFileBytes)
            {
                continue;
            }

            if (++files > MaxFiles)
            {
                throw new SourceFetchException($"The repository has more than {MaxFiles} entries and pictures.");
            }

            bytes += entry.Length;
            if (bytes > MaxUnpackedBytes)
            {
                throw new SourceFetchException($"The entries and pictures of the repository are larger than {MaxUnpackedBytes / 1024 / 1024} MB.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = File.Create(path);
            CopyLimited(input, output, MaxFileBytes);
        }

        return (files, bytes);
    }

    /// <summary>The body, or null when it is longer than <paramref name="limit"/>.</summary>
    private static async Task<byte[]?> ReadLimitedAsync(HttpResponseMessage response, long limit, CancellationToken ct)
    {
        if (response.Content.Headers.ContentLength > limit)
        {
            return null;
        }

        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + read > limit)
            {
                return null;
            }

            buffer.Write(chunk, 0, read);
        }

        return buffer.ToArray();
    }

    /// <summary>Copies at most <paramref name="limit"/> bytes: the size a zip names is not trusted.</summary>
    private static void CopyLimited(Stream input, Stream output, long limit)
    {
        var chunk = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(chunk, 0, chunk.Length)) > 0)
        {
            total += read;
            if (total > limit)
            {
                throw new SourceFetchException("A file of the repository is larger than it says.");
            }

            output.Write(chunk, 0, read);
        }
    }

    public static string Short(string commit) => commit.Length > 7 ? commit[..7] : commit;
}
