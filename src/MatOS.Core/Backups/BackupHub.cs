using MatOS.Core.Entities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Backups;

/// <summary>
/// The one place the pages and jobs talk to for backups. It forwards to the provider of the engine that runs the app (MatDock or
/// MatOS's own), and merges the lists of all providers that can be used right now.
/// </summary>
public sealed class BackupHub
{
    private readonly IReadOnlyList<IBackupProvider> _providers;
    private readonly ILogger<BackupHub> _logger;

    public BackupHub(IEnumerable<IBackupProvider> providers, ILogger<BackupHub>? logger = null)
    {
        _providers = providers.ToList();
        _logger = logger ?? NullLogger<BackupHub>.Instance;
    }

    /// <summary>The provider of an engine id (<c>matdock</c> or <c>local</c>).</summary>
    public IBackupProvider ForEngine(string engine)
        => _providers.FirstOrDefault(p => p.Engine == engine) ?? _providers.First(p => p.Engine == "local");

    public IBackupProvider For(InstalledApp app) => ForEngine(app.Engine);

    private IBackupProvider ForId(string id) => ForEngine(SplitId(id).Engine);

    public static (string Engine, string Raw) SplitId(string id)
    {
        var colon = id.IndexOf(':');
        return colon < 0 ? ("local", id) : (id[..colon], id[(colon + 1)..]);
    }

    private async Task<List<IBackupProvider>> UsableAsync(CancellationToken ct)
    {
        var usable = new List<IBackupProvider>();
        foreach (var provider in _providers)
        {
            if (await provider.IsAvailableAsync(ct))
            {
                usable.Add(provider);
            }
        }

        return usable;
    }

    public async Task<List<BackupItem>> ListAsync(CancellationToken ct = default)
    {
        var items = new List<BackupItem>();
        foreach (var provider in await UsableAsync(ct))
        {
            try
            {
                items.AddRange(await provider.ListAsync(ct));
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                // One engine not answering must not hide the backups of the other.
                _logger.LogWarning(ex, "The backups of {Engine} could not be listed", provider.Engine);
            }
        }

        return items.OrderByDescending(i => i.CreatedUtc).ToList();
    }

    /// <summary>
    /// When the newest backup that succeeded was made, in any provider (the widget of the home screen): with MatDock the backups are kept there,
    /// not in MatOS's database. Null when there is none.
    /// </summary>
    public async Task<DateTime?> LastSucceededAtAsync(CancellationToken ct = default)
        => (await ListAsync(ct)).Where(i => i.Status == BackupStatus.Succeeded).Select(i => (DateTime?)i.CreatedUtc).FirstOrDefault();

    public Task<BackupItem?> GetAsync(string id, CancellationToken ct = default)
        => ForId(id).GetAsync(SplitId(id).Raw, ct);

    /// <summary>Backs up an app where its engine keeps backups; <paramref name="destination"/> null = the default target (else this machine).</summary>
    public async Task RunAsync(InstalledApp app, BackupKind kind, bool stopContainers, string? note, Action<string> log, CancellationToken ct = default, BackupDestination? destination = null)
    {
        _logger.LogInformation("Backing up {App} ({Kind}) through {Engine}", app.Slug, kind, For(app).Engine);
        await For(app).BackupAsync(app, kind, stopContainers, note, destination ?? BackupDestination.Default, log, ct);
        _logger.LogInformation("{App} is backed up ({Kind})", app.Slug, kind);
    }

    public async Task RestoreAsync(string id, bool backupCurrentFirst, Action<string> log, CancellationToken ct = default)
    {
        _logger.LogInformation("Restoring the backup {BackupId} (back up the current state first: {BackupFirst})", id, backupCurrentFirst);
        await ForId(id).RestoreAsync(SplitId(id).Raw, backupCurrentFirst, log, ct);
        _logger.LogInformation("Restored the backup {BackupId}", id);
    }

    public async Task DeleteAsync(string id, CancellationToken ct = default)
    {
        await ForId(id).DeleteAsync(SplitId(id).Raw, ct);
        _logger.LogInformation("Deleted the backup {BackupId}", id);
    }

    public Task<BackupDownload?> OpenDownloadAsync(string id, CancellationToken ct = default)
        => ForId(id).OpenDownloadAsync(SplitId(id).Raw, ct);


    public async Task RestoreCopiesAsync(string id, IReadOnlyList<VolumeCopy> copies, Action<string> log, CancellationToken ct = default)
    {
        _logger.LogInformation("Restoring the backup {BackupId} as {Count} copy(ies)", id, copies.Count);
        await ForId(id).RestoreCopiesAsync(SplitId(id).Raw, copies, log, ct);
        _logger.LogInformation("Restored the backup {BackupId} as a copy", id);
    }

    // ------------------------------------------------------------------ plans

    public async Task<List<BackupPlan>> ListPlansAsync(CancellationToken ct = default)
    {
        var items = new List<BackupPlan>();
        foreach (var provider in await UsableAsync(ct))
        {
            try
            {
                items.AddRange(await provider.ListPlansAsync(ct));
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                // see ListAsync
                _logger.LogWarning(ex, "The backup plans of {Engine} could not be listed", provider.Engine);
            }
        }

        return items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public Task<BackupPlan?> GetPlanAsync(string id, CancellationToken ct = default)
        => ForId(id).GetPlanAsync(SplitId(id).Raw, ct);

    /// <summary>
    /// Where a plan runs: an existing one stays in its provider; a new one goes to MatDock when MatDock can be used, unless it backs up only apps that MatOS
    /// runs itself (MatDock, the engine of the others): those stay with MatOS's own runner, and so does everything while MatDock is not there.
    /// </summary>
    public async Task<IBackupProvider> ProviderForAsync(PlanInput input, IReadOnlyList<InstalledApp> apps, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(input.Id))
        {
            return ForId(input.Id);
        }

        var matdock = _providers.FirstOrDefault(p => p.Engine == "matdock");
        if (matdock is null || !await matdock.IsAvailableAsync(ct))
        {
            return ForEngine("local");
        }

        var ownOnly = !input.What.AllApps && input.What.Volumes.Count == 0 && input.What.Apps.Count > 0
                      && input.What.Apps.All(slug => apps.FirstOrDefault(a => a.Slug == slug)?.Engine == "local");
        return ownOnly ? ForEngine("local") : matdock;
    }

    /// <summary>Null when the plan can be saved where it would run, else the reason (also when it mixes apps of MatOS's own runner with the others).</summary>
    public async Task<string?> CannotSaveAsync(PlanInput input, IReadOnlyList<InstalledApp> apps, CancellationToken ct = default)
    {
        if (input.Problem() is { } problem)
        {
            return problem;
        }

        var provider = await ProviderForAsync(input, apps, ct);
        var engines = input.What.Apps.Select(slug => apps.FirstOrDefault(a => a.Slug == slug)?.Engine).Where(e => e is not null).Distinct().ToList();
        if (!input.What.AllApps && engines.Count > 1)
        {
            var own = string.Join(", ", input.What.Apps.Where(slug => apps.FirstOrDefault(a => a.Slug == slug)?.Engine == "local").Select(slug => apps.First(a => a.Slug == slug).Name));
            return $"{own} is backed up by MatOS itself: give it a plan of its own.";
        }

        return await provider.CannotRunAsync(input, ct);
    }

    /// <summary>Saves a plan where it runs (<see cref="ProviderForAsync"/>).</summary>
    public async Task SavePlanAsync(PlanInput input, IReadOnlyList<InstalledApp> apps, CancellationToken ct = default)
    {
        var provider = await ProviderForAsync(input, apps, ct);
        if (!string.IsNullOrEmpty(input.Id))
        {
            input.Id = SplitId(input.Id).Raw;
        }

        await provider.SavePlanAsync(input, ct);
        _logger.LogInformation("{Change} the backup plan {Plan} ({Engine}, {When}, keep {Keep})", string.IsNullOrEmpty(input.Id) ? "Added" : "Changed", input.Name, provider.Engine,
            input.When, input.Keep);
    }

    public async Task DeletePlanAsync(string id, CancellationToken ct = default)
    {
        await ForId(id).DeletePlanAsync(SplitId(id).Raw, ct);
        _logger.LogInformation("Deleted the backup plan {PlanId}", id);
    }

    public async Task<bool> RunPlanAsync(string id, Action<string> log, CancellationToken ct = default)
    {
        _logger.LogInformation("Running the backup plan {PlanId} now", id);
        var started = await ForId(id).RunPlanAsync(SplitId(id).Raw, log, ct);
        _logger.LogInformation("The backup plan {PlanId} {Outcome}", id, started ? "ran" : "runs already");
        return started;
    }

    public async Task SetPlanEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        await ForId(id).SetPlanEnabledAsync(SplitId(id).Raw, enabled, ct);
        _logger.LogInformation("The backup plan {PlanId} is {State}", id, enabled ? "on" : "paused");
    }

    /// <summary>The copies of the plans on every node with apps (MatDock runs a schedule in one environment); nothing without MatDock.</summary>
    public async Task SyncNodeSchedulesAsync(Action<string> log, CancellationToken ct = default)
    {
        if (_providers.OfType<MatDockBackupProvider>().FirstOrDefault() is { } matdock && await matdock.IsAvailableAsync(ct))
        {
            await matdock.SyncNodeSchedulesAsync(log, ct);
        }
    }
}
