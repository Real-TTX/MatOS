using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Updates;

/// <summary>How an update of several apps ended: how many were updated, which failed.</summary>
public sealed record AppUpdateRun(int Updated, IReadOnlyList<string> Failed);

/// <summary>
/// The updates of the apps and the engines (docs/ARCHITECTURE.md "The updates of the apps"). <b>Looking</b> asks MatDock, which owns the stacks and checks
/// the registries (its update overview: a moved tag, a newer version its rule takes); for an app MatDock does not run, or when it does not answer, MatOS
/// asks the registry of each container itself. A newer catalog entry that names another image is found here too (MatDock cannot know it). What was
/// found is kept (<see cref="UpdateSettings.Apps"/>). <b>Updating</b> is <see cref="AppService.RunUpdateAsync"/> per app, one after the other, with the
/// outcome kept per app.
/// </summary>
public sealed class AppUpdateService
{
    public const string CheckJobTitle = "Look for updates of the apps";

    public const string UpdateJobTitle = "Update apps";

    /// <summary>The line before each app in the log of an update of several (<see cref="AppUpdateRules.Progress"/> counts them).</summary>
    public const string AppMark = "--- ";

    /// <summary>The first line of the log of an update of apps: how many (the page draws its bar from it).</summary>
    public const string CountLine = "Apps to update:";

    private readonly MatOSDbContext _db;
    private readonly MatDockClient _matdock;
    private readonly StackEngines _engines;
    private readonly SelfUpdateService _registry;
    private readonly DockerService _docker;
    private readonly CatalogService _catalog;
    private readonly AppService _apps;
    private readonly SystemConfigService _config;
    private readonly ILogger<AppUpdateService> _logger;

    public AppUpdateService(MatOSDbContext db, MatDockClient matdock, StackEngines engines, SelfUpdateService registry, DockerService docker, CatalogService catalog,
        AppService apps, SystemConfigService config, ILogger<AppUpdateService> logger)
    {
        _db = db;
        _matdock = matdock;
        _engines = engines;
        _registry = registry;
        _docker = docker;
        _catalog = catalog;
        _apps = apps;
        _config = config;
        _logger = logger;
    }

    /// <summary>The installed apps and engines, as the night orders them (the engines first).</summary>
    public async Task<List<InstalledApp>> InstalledAsync(CancellationToken ct = default)
        => AutoUpdate.Order(await _db.InstalledApps.AsNoTracking().ToListAsync(ct));

    /// <summary>
    /// Looks for updates now: of <paramref name="only"/>, or of every app that is looked for (not <see cref="AppUpdatePolicy.Off"/>). Keeps and returns what was
    /// found, by the id of the app. Never throws for one app: what could not be found out is in its <see cref="AppUpdateState.Problems"/>.
    /// </summary>
    public async Task<Dictionary<long, AppUpdateState>> CheckAsync(IReadOnlyCollection<long>? only, Action<string> log, CancellationToken ct)
    {
        var settings = (await _config.GetAsync(ct)).Updates;
        var installed = await InstalledAsync(ct);
        var apps = installed
            .Where(a => only is null ? AppUpdatePolicy.Effective(settings, a.Id) != AppUpdatePolicy.Off : only.Contains(a.Id))
            .ToList();
        var now = DateTime.UtcNow;
        var found = new Dictionary<long, AppUpdateState>();

        // An app whose image is only on this machine (the App Builder's, a local build) is never looked for in a registry: the App Builder brings its versions.
        var here = apps.Where(BuiltHere).Select(a => a.Id).ToHashSet();
        foreach (var id in here)
        {
            found[id] = AppUpdateRules.BuiltHere(settings.Apps.GetValueOrDefault(AppUpdatePolicy.Key(id)), now);
        }

        await FromMatDockAsync(apps.Where(a => a.Engine == _engines.MatDock.Id && !here.Contains(a.Id)).ToList(), found, now, log, ct);
        foreach (var app in apps.Where(a => !found.ContainsKey(a.Id)))
        {
            found[app.Id] = await FromRegistriesAsync(app, now, ct);
        }

        foreach (var app in apps)
        {
            if (here.Contains(app.Id))
            {
                log($"{app.Name}: built on this machine, the App Builder brings its versions.");
                continue;
            }

            await AddDownloadedAsync(app, found[app.Id], ct);
            await AddDefinitionChangesAsync(app, found[app.Id], ct);
            var state = found[app.Id];
            log($"{app.Name}: {state.Summary}" + (state.Items.Count > 0 ? " (" + string.Join("; ", state.Items.Select(i => i.Text)) + ")" : string.Empty)
                + (state.Problems.Count > 0 ? ". " + string.Join(" ", state.Problems) : "."));
        }

        var ids = installed.Select(a => AppUpdatePolicy.Key(a.Id)).ToHashSet(StringComparer.Ordinal);
        await _config.UpdateAsync(c =>
        {
            foreach (var (id, state) in found)
            {
                var key = AppUpdatePolicy.Key(id);
                c.Updates.Apps[key] = AppUpdateRules.Merge(c.Updates.Apps.GetValueOrDefault(key), state);
            }

            // An app that was removed is forgotten, with its choice.
            foreach (var gone in c.Updates.Apps.Keys.Where(k => !ids.Contains(k)).ToList())
            {
                c.Updates.Apps.Remove(gone);
            }

            foreach (var gone in c.Updates.AppPolicies.Keys.Where(k => !ids.Contains(k)).ToList())
            {
                c.Updates.AppPolicies.Remove(gone);
            }

            if (only is null)
            {
                c.Updates.AppsCheckedAt = now;
            }
        }, ct);
        return found;
    }

    /// <summary>Whether the image of <paramref name="app"/> is only on this machine (<see cref="AppService.LocalOnly"/>): it has no updates to look for.</summary>
    public bool BuiltHere(InstalledApp app) => _catalog.Get(app.CatalogId) is { } catalog && AppService.LocalOnly(catalog) is not null;

    /// <summary>
    /// Puts the kept state of every app whose image is only on this machine right (<see cref="AppUpdateRules.BuiltHere"/>), without a look: a state kept before this
    /// rule (a warning "Could not check", a version of the App Builder counted as an update) would otherwise stay until the next look. Cheap: no request.
    /// </summary>
    public async Task KeepBuiltHereAsync(CancellationToken ct = default)
    {
        var settings = (await _config.GetAsync(ct)).Updates;
        var wrong = (await _db.InstalledApps.AsNoTracking().ToListAsync(ct))
            .Where(a => BuiltHere(a) && settings.Apps.GetValueOrDefault(AppUpdatePolicy.Key(a.Id)) is not { BuiltHere: true })
            .Select(a => a.Id).ToList();
        if (wrong.Count == 0)
        {
            return;
        }

        var now = DateTime.UtcNow;
        await _config.UpdateAsync(c =>
        {
            foreach (var id in wrong)
            {
                var key = AppUpdatePolicy.Key(id);
                c.Updates.Apps[key] = AppUpdateRules.BuiltHere(c.Updates.Apps.GetValueOrDefault(key), now);
            }
        }, ct);
        _logger.LogInformation("The update state of {Count} app(s) built on this machine was put right", wrong.Count);
    }

    /// <summary>MatDock's look at its stacks (only those of the apps with apiVersion 12, else all), read from its update overview.</summary>
    private async Task FromMatDockAsync(List<InstalledApp> apps, Dictionary<long, AppUpdateState> found, DateTime now, Action<string> log, CancellationToken ct)
    {
        if (apps.Count == 0)
        {
            return;
        }

        try
        {
            if (await _matdock.GetStatusAsync(ct) is not { ApiVersion: >= MatDockClient.UpdatesApiVersion } status)
            {
                log("MatDock does not look for updates in this version: MatOS asks the registries itself.");
                return;
            }

            log("MatDock looks at the registries ...");
            var stacks = status.ApiVersion >= MatDockClient.UpdateDetailsApiVersion ? apps.Select(a => a.ProjectName).Distinct(StringComparer.Ordinal).ToList() : null;
            // Its log names every stack it looked at, also those that are not MatOS's: each app's result is said below instead.
            await _matdock.WaitOperationAsync(await _matdock.StartUpdateCheckAsync(stacks, ct), _ => { }, ct);
            var rows = (await _matdock.ListUpdatesAsync(ct) ?? []).OfType<JsonObject>().ToList();
            var local = (await _matdock.GetLocalEnvironmentAsync(ct))?["id"]?.GetValue<long>();
            foreach (var app in apps)
            {
                if (Row(rows, app, local) is { } row)
                {
                    found[app.Id] = AppUpdateRules.FromMatDock(row, now);
                }
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log($"MatDock could not look ({ex.Message.TrimEnd('.')}): MatOS asks the registries itself.");
            _logger.LogInformation(ex, "MatDock's update check failed; the registries are asked directly.");
        }
    }

    /// <summary>The row of an app in MatDock's overview: its stack, managed, in its environment (the node, else the local one).</summary>
    public static JsonObject? Row(IEnumerable<JsonObject> rows, InstalledApp app, long? localEnvironment)
        => rows.FirstOrDefault(r => r["stack"]?.GetValue<string>() == app.ProjectName
                                    && r["managed"]?.GetValue<bool>() != false
                                    && (r["environmentId"]?.GetValue<long>() is not { } env || env == (app.NodeId ?? localEnvironment ?? env)));

    /// <summary>MatOS's own look: each container's image against its registry (an app of a node only through MatDock).</summary>
    private async Task<AppUpdateState> FromRegistriesAsync(InstalledApp app, DateTime now, CancellationToken ct)
    {
        var state = new AppUpdateState { CheckedAt = now, Source = "registry" };
        if (app.NodeId is not null)
        {
            state.Problems.Add("MatDock did not answer: the apps of a node are looked at through MatDock only.");
            return state;
        }

        try
        {
            foreach (var container in await _docker.ListContainersAsync(app.Slug, ct))
            {
                var service = string.IsNullOrEmpty(container.Service) ? container.Name : container.Service;
                if (state.Items.Any(i => i.Service == service))
                {
                    continue;
                }

                var image = await _registry.CheckContainerAsync(container.Name, ct);
                if (image.Newer)
                {
                    var target = image.Downloaded ? AppUpdateRules.DownloadedTarget : Short(image.RemoteDigest);
                    state.Items.Add(new AppUpdateItem(service, image.Image ?? container.Image, target, AppUpdateKind.Image));
                }
                else if (!image.Known && image.Error is { } error)
                {
                    state.Problems.Add($"{service}: {AppUpdateRules.Plain(error)}");
                }
            }
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Docker could not be asked for the images of {App}", app.Slug);
            state.Problems.Add($"Docker could not be asked: {ex.Message.TrimEnd('.')}.");
        }

        return state;
    }

    /// <summary>
    /// A container that runs an older image than its tag has on this machine (a newer one was downloaded and never started): the registry says nothing new, but
    /// the app is behind; its update only re-creates the container. MatDock's look compares the tag with the registry and misses it.
    /// </summary>
    private async Task AddDownloadedAsync(InstalledApp app, AppUpdateState state, CancellationToken ct)
    {
        if (app.NodeId is not null)
        {
            return;
        }

        try
        {
            foreach (var container in await _docker.ListContainersAsync(app.Slug, ct))
            {
                var service = string.IsNullOrEmpty(container.Service) ? container.Name : container.Service;
                if (state.Items.Any(i => i.Service == service) || await _docker.GetContainerImageAsync(container.Name, ct) is not { } running)
                {
                    continue;
                }

                var tagged = await _docker.GetImageIdAsync(running.Reference, ct);
                if (AppUpdateRules.Downloaded(running.ImageId, tagged))
                {
                    state.Items.Add(new AppUpdateItem(service, running.Reference, AppUpdateRules.DownloadedTarget, AppUpdateKind.Image));
                }
            }
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "The images of {App} could not be compared with their tags.", app.Slug);
        }
    }

    /// <summary>The images a newer catalog entry names otherwise than the deployed stack; not for a stack the person changed in the engine.</summary>
    private async Task AddDefinitionChangesAsync(InstalledApp app, AppUpdateState state, CancellationToken ct)
    {
        if (_catalog.Get(app.CatalogId) is not { } catalog)
        {
            return;
        }

        StackSpec? deployed;
        try
        {
            deployed = await _engines.For(app).ReadAsync(app, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "The deployed stack of {App} could not be read to compare it with its catalog entry", app.Slug);
            return;
        }

        if (deployed is null || (app.ComposeSha is not null && ComposeHash.Of(deployed.Compose) != app.ComposeSha))
        {
            return;
        }

        foreach (var change in AppUpdateRules.DefinitionChanges(AppUpdateRules.ImagesOf(catalog.ComposeYaml), AppUpdateRules.ImagesOf(deployed.Compose)))
        {
            state.Items.RemoveAll(i => i.Service == change.Service);
            state.Items.Add(change);
        }
    }

    private static string Short(string? digest)
        => digest is null ? "newer" : digest.StartsWith("sha256:", StringComparison.Ordinal) && digest.Length > 19 ? digest[..19] : digest;

    /// <summary>
    /// Updates the apps one after the other (the engines first), each as <i>Update</i> does. With <paramref name="backupFirst"/> an app is backed up first only
    /// when it has something new, or when that could not be found out (<see cref="AppUpdateRules.BackupNeeded"/>): from <paramref name="found"/> (the night has
    /// just looked), else from a look at these apps now. One that fails does not stop the others; each one's outcome is kept. The log has <see cref="AppMark"/>
    /// and the name before each app.
    /// </summary>
    public async Task<AppUpdateRun> UpdateManyAsync(IReadOnlyCollection<long> ids, bool backupFirst, Action<string> log, CancellationToken ct,
        IReadOnlyDictionary<long, AppUpdateState>? found = null)
    {
        var apps = (await InstalledAsync(ct)).Where(a => ids.Contains(a.Id)).ToList();
        log($"{CountLine} {apps.Count}.");
        if (backupFirst && found is null && apps.Count > 0)
        {
            // A backup may stop the app for a while: only one with something new needs it, and the last look may be hours old.
            log("Looking what is new (only an app with something new is backed up first) ...");
            try
            {
                found = await CheckAsync(apps.Select(a => a.Id).ToList(), log, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log($"Could not look ({ex.Message.TrimEnd('.')}): every app is backed up first.");
                _logger.LogInformation(ex, "The look before an update failed; every app is backed up.");
            }
        }

        var failed = new List<string>();
        var updated = 0;
        foreach (var app in apps)
        {
            log(AppMark + app.Name);
            try
            {
                var before = app.LastUpdatedAt;
                var backup = backupFirst && AppUpdateRules.BackupNeeded(found?.GetValueOrDefault(app.Id));
                if (backupFirst && !backup)
                {
                    log("Nothing newer was found: no backup is needed first.");
                }

                await _apps.RunUpdateAsync(app.Id, backup, log, ct);
                var changed = (await _db.InstalledApps.AsNoTracking().Where(a => a.Id == app.Id).Select(a => a.LastUpdatedAt).FirstOrDefaultAsync(ct)) != before;
                updated += changed ? 1 : 0;
                await RecordAsync(app.Id, true, changed ? "Updated." : AppUpdateRules.NothingNew, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "{App} could not be updated", app.Slug);
                log($"{app.Name} could not be updated: {ex.Message}");
                failed.Add(app.Name);
                await RecordAsync(app.Id, false, ex.Message, CancellationToken.None);
            }
        }

        return new AppUpdateRun(updated, failed);
    }

    /// <summary>Keeps how an update of an app ended; a success clears what was waiting (the next look finds anything new again).</summary>
    private Task RecordAsync(long appId, bool ok, string message, CancellationToken ct)
        => _config.UpdateAsync(c =>
        {
            var key = AppUpdatePolicy.Key(appId);
            var state = c.Updates.Apps.GetValueOrDefault(key) ?? new AppUpdateState();
            state.UpdatedAt = DateTime.UtcNow;
            state.UpdateOk = ok;
            state.UpdateMessage = message.Length > 600 ? message[..600] + " …" : message;
            if (ok)
            {
                state.Items.Clear();
            }

            c.Updates.Apps[key] = state;
        }, ct);

    /// <summary>Sets what the automatic updates do with an app (<see cref="AppUpdatePolicy"/>).</summary>
    public Task SetPolicyAsync(long appId, string? policy, CancellationToken ct)
        => _config.UpdateAsync(c =>
        {
            var key = AppUpdatePolicy.Key(appId);
            var normalized = AppUpdatePolicy.Normalize(policy);
            if (normalized == AppUpdatePolicy.Default)
            {
                c.Updates.AppPolicies.Remove(key);
            }
            else
            {
                c.Updates.AppPolicies[key] = normalized;
            }
        }, ct);

    /// <summary>The job of *Check now* (Settings, Updates; the page of an app with <paramref name="only"/>).</summary>
    public static Func<JobContext, Task> CheckJob(IReadOnlyCollection<long>? only = null)
        => ctx => ctx.Services.GetRequiredService<AppUpdateService>().CheckAsync(only, ctx.Log, ctx.Cancellation);

    /// <summary>The job of *Update* of one app, of the chosen ones and of *Update all*; it fails when one did not work, naming them.</summary>
    public static Func<JobContext, Task> UpdateJob(IReadOnlyCollection<long> ids, bool backupFirst)
        => async ctx =>
        {
            ctx.Services.GetService<UpdateBatches>()?.Set(ctx.JobId, new UpdateBatch(ids.ToList()));
            var run = await ctx.Services.GetRequiredService<AppUpdateService>().UpdateManyAsync(ids, backupFirst, ctx.Log, ctx.Cancellation);
            if (ids.Count > 1)
            {
                ctx.Log(run.Updated == 1 ? "1 app was updated." : $"{run.Updated} apps were updated.");
            }

            if (run.Failed.Count > 0)
            {
                throw new InvalidOperationException($"Not updated: {string.Join(", ", run.Failed)}.");
            }
        };
}
