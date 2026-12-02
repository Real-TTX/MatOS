using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Sources;

/// <summary>What the person fills in for a source.</summary>
public sealed record AppSourceInput(string Name, string Url, string? Branch, string? Path, bool Enabled);

/// <summary>A source with what the catalog made of it and what is installed from it: a row of Settings, Store and its page.</summary>
public sealed record AppSourceView(AppSource Source, SourceReport? Report, IReadOnlyList<CatalogApp> Apps, int Installed, Job? Fetch)
{
    /// <summary>A fetch waits or runs now.</summary>
    public bool Fetching => Fetch is { Status: JobStatus.Queued or JobStatus.Running };
}

/// <summary>
/// The app sources (docs/ARCHITECTURE.md "App sources"): add, change and remove them, and fetch them as a job (on Add, on Fetch now and once a day, never in a
/// request). The token is kept with the secret protector and never shown again. After a fetch the catalog reads them again.
/// </summary>
public sealed class AppSourceService
{
    /// <summary>The title of a fetch job starts with it (the daily fetch looks for one that waits or runs).</summary>
    public const string FetchTitlePrefix = "Fetch the app source ";

    /// <summary>How often a source is fetched by itself.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    private readonly MatOSDbContext _db;
    private readonly ISecretProtector _protector;
    private readonly SourceFetcher _fetcher;
    private readonly CatalogService _catalog;
    private readonly JobService _jobs;

    private readonly ILogger<AppSourceService> _logger;

    public AppSourceService(MatOSDbContext db, ISecretProtector protector, SourceFetcher fetcher, CatalogService catalog, JobService jobs, ILogger<AppSourceService> logger)
    {
        _logger = logger;
        _db = db;
        _protector = protector;
        _fetcher = fetcher;
        _catalog = catalog;
        _jobs = jobs;
    }

    public Task<List<AppSource>> ListAsync(CancellationToken ct)
        => _db.AppSources.AsNoTracking().OrderByDescending(s => s.Official).ThenBy(s => s.Id).ToListAsync(ct);

    public Task<AppSource?> GetAsync(long id, CancellationToken ct)
        => _db.AppSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);

    /// <summary>Every source with its report, its apps in the store, how many apps are installed from it and its last fetch.</summary>
    public async Task<List<AppSourceView>> ViewsAsync(CancellationToken ct)
    {
        var sources = await ListAsync(ct);
        var installed = await _db.InstalledApps.AsNoTracking().Where(a => a.SourceId != null).GroupBy(a => a.SourceId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var jobIds = sources.Where(s => s.FetchJobId is not null).Select(s => s.FetchJobId!.Value).ToList();
        var jobs = await _db.Jobs.AsNoTracking().Where(j => jobIds.Contains(j.Id)).ToDictionaryAsync(j => j.Id, ct);
        var all = _catalog.GetAll();
        return sources.Select(s =>
        {
            var report = s.Enabled ? _catalog.ReportOf(s.Id) : null;
            var apps = all.Where(a => a.SourceId == s.Id).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
            return new AppSourceView(s, report, apps, installed.GetValueOrDefault(s.Id), s.FetchJobId is { } job ? jobs.GetValueOrDefault(job) : null);
        }).ToList();
    }

    /// <summary>The problems of what the person typed, in plain words; the address and the folder are made plain in <paramref name="normalized"/>.</summary>
    public async Task<List<string>> ValidateAsync(long? id, AppSourceInput input, bool hasToken, CancellationToken ct)
    {
        var errors = new List<string>();
        var remote = GitRemote.Parse(input.Url, out var urlError);
        if (remote is null)
        {
            errors.Add(urlError!);
        }
        else
        {
            if (hasToken && !remote.IsSecure)
            {
                errors.Add("An access token is only sent over https: use the https address of the repository.");
            }

            var url = remote.Url;
            if (await _db.AppSources.AnyAsync(s => s.Url == url && s.Id != id, ct))
            {
                errors.Add("This repository is a source already.");
            }
        }

        SourceFolder.NormalizePath(input.Path, out var pathError);
        if (pathError is not null)
        {
            errors.Add(pathError);
        }

        if (input.Branch is { Length: > 0 } branch && (branch.Trim().Contains(' ') || branch.Contains("..", StringComparison.Ordinal) || branch.Trim().Length > 200))
        {
            errors.Add("A branch name has no spaces and no ..");
        }

        var name = input.Name.Trim();
        if (await _db.AppSources.AnyAsync(s => s.Name == name && s.Id != id, ct))
        {
            errors.Add("Another source has this name: the store tells them apart by it.");
        }

        return errors;
    }

    /// <summary>Adds a source and queues its first fetch. Call <see cref="ValidateAsync"/> first.</summary>
    public async Task<(AppSource Source, long JobId)> AddAsync(AppSourceInput input, string? token, CancellationToken ct)
    {
        var source = new AppSource { TokenProtected = string.IsNullOrWhiteSpace(token) ? null : _protector.Protect(token.Trim()) };
        Apply(source, input);
        _db.AppSources.Add(source);
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Added the app source {Source} ({SourceId}, branch {Branch})", source.Name, source.Id, source.Branch ?? "default");
        var job = await QueueFetchAsync(source.Id, ct);
        return (source, job ?? 0);
    }

    /// <summary>
    /// Changes a source: <paramref name="token"/> replaces the token when given, <paramref name="removeToken"/> forgets it. A new address, branch or folder is
    /// fetched at once; a source switched off leaves the store at once.
    /// </summary>
    public async Task<long?> UpdateAsync(long id, AppSourceInput input, string? token, bool removeToken, CancellationToken ct)
    {
        var source = await _db.AppSources.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new InvalidOperationException("The source no longer exists.");
        var before = (source.Url, source.Branch, source.Path, source.Enabled, source.TokenProtected);
        Apply(source, input);
        if (removeToken)
        {
            source.TokenProtected = null;
        }
        else if (!string.IsNullOrWhiteSpace(token))
        {
            source.TokenProtected = _protector.Protect(token.Trim());
        }

        var refetch = source.Enabled && (before.Url != source.Url || before.Branch != source.Branch || before.TokenProtected != source.TokenProtected || !before.Enabled);
        if (before.Url != source.Url || before.Branch != source.Branch)
        {
            // Another repository or branch: the commit of before says nothing about it.
            source.Commit = null;
        }

        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Changed the app source {Source} ({SourceId}, on: {Enabled}, fetched again: {Refetch})", source.Name, id, source.Enabled, refetch);
        _catalog.Reload();
        return refetch ? await QueueFetchAsync(id, ct) : null;
    }

    /// <summary>Removes a source and its files; its apps leave the store (an app installed from it keeps running).</summary>
    public async Task DeleteAsync(long id, CancellationToken ct)
    {
        var source = await _db.AppSources.FirstOrDefaultAsync(s => s.Id == id, ct) ?? throw new InvalidOperationException("The source no longer exists.");
        source.UpdateState = UpdateState.Deleted;
        source.TokenProtected = null;
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("Removed the app source {Source} ({SourceId})", source.Name, id);
        _fetcher.Remove(id);
        _catalog.Reload();
    }

    /// <summary>How many installed apps came from a source.</summary>
    public Task<int> InstalledFromAsync(long id, CancellationToken ct) => _db.InstalledApps.CountAsync(a => a.SourceId == id, ct);

    /// <summary>Queues a fetch of the source, unless one waits or runs already (that one's id then). Null for a source that is off or gone.</summary>
    public async Task<long?> QueueFetchAsync(long id, CancellationToken ct)
    {
        var source = await _db.AppSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is not { Enabled: true })
        {
            return null;
        }

        if (source.FetchJobId is { } last && await _db.Jobs.AnyAsync(j => j.Id == last && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running), ct))
        {
            return last;
        }

        var jobId = await _jobs.EnqueueAsync(JobKind.Source, FetchTitlePrefix + source.Name, null, AppJobs.FetchSource(id), ct);
        source.FetchJobId = jobId;
        await _db.SaveChangesAsync(ct);
        return jobId;
    }

    /// <summary>The work of a fetch job: the files, then the state of the source, then the catalog read again; a failure is the source's error, not a crash.</summary>
    public async Task FetchAsync(long id, Action<string> log, CancellationToken ct)
    {
        var source = await _db.AppSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null)
        {
            log("The source was removed in the meantime.");
            return;
        }

        if (!source.Enabled)
        {
            log($"{source.Name} is switched off: nothing to fetch.");
            return;
        }

        string? token = null;
        if (source.TokenProtected is { } protectedToken)
        {
            try
            {
                token = _protector.Unprotect(protectedToken);
            }
            catch (System.Security.Cryptography.CryptographicException ex)
            {
                _logger.LogWarning(ex, "The access token of the app source {Source} can no longer be read", source.Name);
                source.FetchError = "The access token can no longer be read (the keys of this MatOS changed): enter it again.";
                source.LastFetchDate = DateTime.UtcNow;
                await _db.SaveChangesAsync(CancellationToken.None);
                throw new InvalidOperationException(source.FetchError);
            }
        }

        try
        {
            var result = await _fetcher.FetchAsync(id, source.Url, source.Branch, source.Commit, token, log, ct);
            source.Commit = result.Commit;
            source.FetchedBranch = result.Branch;
            source.FetchError = null;
            source.LastFetchDate = source.LastSuccessDate = DateTime.UtcNow;
            await _db.SaveChangesAsync(CancellationToken.None);
            _logger.LogInformation("Fetched the app source {Source}: branch {Branch} at {Commit} (changed: {Changed})", source.Name, result.Branch, result.Commit, result.Changed);
        }
        catch (SourceFetchException ex)
        {
            _logger.LogWarning("The app source {Source} could not be fetched: {Reason}", source.Name, ex.Message);
            source.FetchError = ex.Message;
            source.LastFetchDate = DateTime.UtcNow;
            await _db.SaveChangesAsync(CancellationToken.None);
            throw new InvalidOperationException(ex.Message, ex);
        }

        _catalog.Reload();
        var report = _catalog.ReportOf(id);
        var apps = _catalog.GetAll().Where(a => a.SourceId == id).Select(a => a.Name).ToList();
        log(apps.Count == 0 ? "It offers no app in the store." : $"In the store: {string.Join(", ", apps)}.");
        _logger.LogInformation("The app source {Source} offers {Count} app(s) with {Problems} problem(s)", source.Name, apps.Count, report?.Problems.Count ?? 0);
        foreach (var problem in report?.Problems ?? [])
        {
            log($"Not offered or changed: {problem.File}: {problem.Message}");
        }
    }

    /// <summary>The sources a daily fetch is due for: on, and not fetched for a day.</summary>
    public static bool IsDue(AppSource source, DateTime now) => source.Enabled && (source.LastFetchDate is not { } last || now - last >= Interval);

    private static void Apply(AppSource source, AppSourceInput input)
    {
        source.Name = input.Name.Trim();
        source.Url = GitRemote.Parse(input.Url, out _)?.Url ?? input.Url.Trim();
        source.Branch = string.IsNullOrWhiteSpace(input.Branch) ? null : input.Branch.Trim();
        source.Path = SourceFolder.NormalizePath(input.Path, out _);
        source.Enabled = input.Enabled;
    }
}
