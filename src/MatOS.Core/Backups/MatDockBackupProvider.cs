using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatOS.Core.Backups;

/// <summary>
/// Backups and plans of the stacks that MatDock runs: MatDock makes and keeps them (so they are visible in MatDock too) and MatOS shows them next to the
/// others and starts them. A plan is a bundle schedule of MatDock (docs/ENGINES.md "Backup plans"); the backups of single volumes have the ids <c>v&lt;id&gt;</c>.
/// </summary>
public sealed class MatDockBackupProvider : IBackupProvider
{
    /// <summary>The id prefix of the backup of one volume (<c>matdock:v12</c>), beside the bundles (<c>matdock:12</c>).</summary>
    public const string VolumePrefix = "v";

    private static readonly Regex CopyName = new(@"^(?<name>.+)-node(?<node>\d+)$", RegexOptions.CultureInvariant);

    private readonly MatDockClient _client;
    private readonly MatDockEngine _engine;
    private readonly MatOSDbContext _db;
    private readonly string _projectPrefix;
    private readonly BackupTargetService _targets;
    private readonly MatOS.Core.Nodes.NodeService _nodes;
    private readonly ILogger<MatDockBackupProvider> _logger;

    public MatDockBackupProvider(MatDockClient client, MatDockEngine engine, MatOSDbContext db, IOptions<MatOSOptions> options, BackupTargetService targets,
        MatOS.Core.Nodes.NodeService nodes, ILogger<MatDockBackupProvider> logger)
    {
        _logger = logger;
        _client = client;
        _engine = engine;
        _db = db;
        _targets = targets;
        _nodes = nodes;
        _projectPrefix = options.Value.ProjectPrefix + "-";
    }

    public string Engine => "matdock";

    public Task<bool> IsAvailableAsync(CancellationToken ct = default) => _engine.IsAvailableAsync(ct);

    public async Task<List<BackupItem>> ListAsync(CancellationToken ct = default)
    {
        var apps = await _db.InstalledApps.AsNoTracking().ToDictionaryAsync(a => a.Slug, ct);
        var items = (await ListRawAsync(ct))
            .Select(b => ToItem(b, apps))
            .Where(i => i is not null)
            .Select(i => i!)
            .ToList();
        items.AddRange((await ListVolumeBackupsAsync(ct)).Select(ToVolumeItem));
        return items;
    }

    /// <summary>
    /// The bundles as MatDock lists them, of this machine and of every node with apps that is online (MatDock lists those of one environment at a time;
    /// docs/ARCHITECTURE.md "Nodes").
    /// </summary>
    private async Task<List<JsonObject>> ListRawAsync(CancellationToken ct)
    {
        var all = (await _client.ListBackupsAsync(null, ct)).OfType<JsonObject>().ToList();
        foreach (var node in await _nodes.NodesWithAppsAsync(ct))
        {
            if (await _nodes.IsReachableAsync(node, ct))
            {
                try
                {
                    all.AddRange((await _client.ListBackupsAsync(null, ct, node)).OfType<JsonObject>());
                }
                catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
                {
                    // A node that does not answer must not hide the backups of the others.
                    _logger.LogWarning(ex, "The backups of the node {NodeId} could not be listed", node);
                }
            }
        }

        return all.DistinctBy(b => b["id"]?.ToString()).ToList();
    }

    /// <summary>The backups of single volumes of this machine; none from a MatDock without them (older than apiVersion 10).</summary>
    private async Task<List<JsonObject>> ListVolumeBackupsAsync(CancellationToken ct)
    {
        try
        {
            return (await _client.ListVolumeBackupsAsync(ct)).OfType<JsonObject>().ToList();
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            _logger.LogDebug(ex, "This MatDock has no backups of single volumes yet");
            return [];
        }
    }

    public async Task<BackupItem?> GetAsync(string id, CancellationToken ct = default)
        => (await ListAsync(ct)).FirstOrDefault(i => i.Id == $"matdock:{id}");

    public async Task BackupAsync(InstalledApp app, BackupKind kind, bool stopContainers, string? note, BackupDestination destination, Action<string> log, CancellationToken ct = default)
    {
        var targetId = destination.TargetId;
        if (destination.UseDefault && await _targets.DefaultAsync(ct) is { } fallback)
        {
            targetId = fallback.Id;
            log($"The backup is kept at the default target {fallback.Name}.");
        }

        var operation = await _client.StartBackupAsync(app.ProjectName, stopContainers, note, targetId, ct, app.NodeId);
        log("MatDock is making the backup ...");
        await _client.WaitOperationAsync(operation, log, ct);

        var tracked = await _db.InstalledApps.FirstOrDefaultAsync(a => a.Id == app.Id, ct);
        if (tracked is not null)
        {
            tracked.LastBackupAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task RestoreAsync(string id, bool backupCurrentFirst, Action<string> log, CancellationToken ct = default)
    {
        if (VolumeId(id) is { } volumeBackup)
        {
            log("MatDock is putting the volume back (the apps that use it are stopped meanwhile) ...");
            await _client.WaitOperationAsync(await _client.StartVolumeRestoreAsync(volumeBackup, null, null, ct), log, ct);
            return;
        }

        // A backup of an app that moved since (docs/ARCHITECTURE.md "Nodes"): its volumes come back on the node the app runs on now, where its stack is.
        var raw = (await ListRawAsync(ct)).FirstOrDefault(b => b["id"]?.ToString() == id);
        var slug = raw?["stack"]?.GetValue<string>() is { } stack && stack.StartsWith(_projectPrefix, StringComparison.Ordinal) ? stack[_projectPrefix.Length..] : null;
        var app = slug is null ? null : await _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.Slug == slug, ct);
        var madeOn = raw?["environmentId"] is JsonValue env && env.TryGetValue<long>(out var envId) ? envId : (long?)null;
        var runsOn = app is null ? null : app.NodeId ?? await _nodes.LocalIdAsync(ct);
        if (app is not null && madeOn is not null && runsOn is not null && madeOn != runsOn)
        {
            log($"The backup was made on another node: its volumes are restored where {app.Name} runs now.");
            await _client.WaitOperationAsync(await _client.StartRestoreAsync(id, backupCurrentFirst, ct, intoNode: runsOn, volumesOnly: true), log, ct);
            await _client.WaitOperationAsync(await _client.StartActionAsync(app.ProjectName, "start", ct, app.NodeId), log, ct);
            return;
        }

        var operation = await _client.StartRestoreAsync(id, backupCurrentFirst, ct);
        log("MatDock is restoring the backup ...");
        await _client.WaitOperationAsync(operation, log, ct);
    }

    public async Task RestoreCopiesAsync(string id, IReadOnlyList<VolumeCopy> copies, Action<string> log, CancellationToken ct = default)
    {
        var item = await GetAsync(id, ct) ?? throw new InvalidOperationException("The backup does not exist (any more).");
        foreach (var copy in copies)
        {
            log($"Restoring {copy.From} as the new volume {copy.NewName} ...");
            var description = $"Copy of {copy.From} from the backup of {item.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
            await _client.WaitOperationAsync(await _client.StartVolumeRestoreAsync(copy.BackupVolumeId, copy.NewName, description, ct), log, ct);
        }
    }

    public Task DeleteAsync(string id, CancellationToken ct = default)
        => VolumeId(id) is { } volumeBackup ? _client.DeleteVolumeBackupAsync(volumeBackup, ct) : _client.DeleteBackupAsync(id, ct);

    public async Task<BackupDownload?> OpenDownloadAsync(string id, CancellationToken ct = default)
    {
        var item = await GetAsync(id, ct);
        if (item is null)
        {
            return null;
        }

        if (VolumeId(id) is { } volumeBackup)
        {
            return new BackupDownload($"{item.Volume}-{item.CreatedUtc:yyyyMMdd-HHmmss}.tar", (output, token) => _client.DownloadVolumeBackupAsync(volumeBackup, output, token));
        }

        return new BackupDownload($"{item.AppSlug}-{item.CreatedUtc:yyyyMMdd-HHmmss}.tar", (output, token) => _client.DownloadBackupAsync(id, output, token));
    }

    /// <summary>The MatDock id of the backup of one volume (<c>v12</c> → <c>12</c>), or null for a bundle.</summary>
    public static string? VolumeId(string id) => id.StartsWith(VolumePrefix, StringComparison.Ordinal) ? id[VolumePrefix.Length..] : null;

    // ------------------------------------------------------------------ plans

    /// <summary>The name of a node's copy of a plan: <c>&lt;name&gt;-node&lt;id&gt;</c> (MatDock runs a schedule in one environment).</summary>
    public static string NodeCopyName(string name, long node) => $"{name}-node{node}";

    /// <summary>
    /// The plan (name) and node a schedule is the node's copy of, or null for any other: a name <c>&lt;name&gt;-node&lt;id&gt;</c>, MatOS's mark, and a plan of all
    /// apps (no stack) or of a list of stacks (a schedule of one stack is a plan of its own).
    /// </summary>
    public static (string Name, long Node)? NodeCopyOf(JsonObject schedule)
    {
        var name = schedule["name"]?.GetValue<string>() ?? string.Empty;
        var match = CopyName.Match(name);
        return match.Success && schedule["stack"] is null && Owner.IsOurs(schedule["managedBy"]?.GetValue<string>())
            ? (match.Groups["name"].Value, long.Parse(match.Groups["node"].Value, System.Globalization.CultureInfo.InvariantCulture))
            : null;
    }

    private string? SlugOf(string stack) => stack.StartsWith(_projectPrefix, StringComparison.Ordinal) ? stack[_projectPrefix.Length..] : null;

    private string StackOf(string slug) => _projectPrefix + slug;

    /// <summary>The plans: a schedule with its copies on the nodes as one (their apps together, the newest run, failed when one failed).</summary>
    public async Task<List<BackupPlan>> ListPlansAsync(CancellationToken ct = default)
    {
        var schedules = (await _client.ListSchedulesAsync(ct)).OfType<JsonObject>().ToList();
        var copies = schedules.Select(s => (Schedule: s, Of: NodeCopyOf(s))).Where(c => c.Of is not null).ToList();
        var plans = new List<BackupPlan>();
        foreach (var schedule in schedules.Where(s => NodeCopyOf(s) is null))
        {
            var plan = PlanSchedules.FromSchedule(schedule, SlugOf);
            var mine = copies.Where(c => c.Of!.Value.Name == plan.Name).Select(c => PlanSchedules.FromSchedule(c.Schedule, SlugOf)).ToList();
            if (mine.Count > 0)
            {
                plan = plan with
                {
                    What = plan.What.AllApps ? plan.What : plan.What with { Apps = plan.What.Apps.Concat(mine.SelectMany(c => c.What.Apps)).Distinct().ToList() },
                    Running = plan.Running || mine.Any(c => c.Running),
                    LastRun = PlanSchedules.MergeLastRun(plan.LastRun, mine.Select(c => c.LastRun), plan.Running || mine.Any(c => c.Running)),
                };
            }

            plans.Add(plan);
        }

        return plans;
    }

    public async Task<BackupPlan?> GetPlanAsync(string id, CancellationToken ct = default)
        => (await ListPlansAsync(ct)).FirstOrDefault(p => p.Id == $"matdock:{id}");

    public async Task<string?> CannotRunAsync(PlanInput input, CancellationToken ct = default)
        => input.NeedsPlanApi() && !await _client.HasPlansAsync(ct)
            ? "This plan needs a newer backup engine: update the engines under Settings, Updates. Until then a plan backs up one app or all apps, every day or week, keeping the last N."
            : null;

    public async Task SavePlanAsync(PlanInput input, CancellationToken ct = default)
    {
        var name = input.Name.Trim();
        var planApi = await _client.HasPlansAsync(ct);
        if (input.NeedsPlanApi() && !planApi)
        {
            throw new InvalidOperationException((await CannotRunAsync(input, ct))!);
        }

        var apps = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
        if (!planApi)
        {
            // An older MatDock: one app (where it runs) or all apps, the way schedules were.
            var single = input.What.AllApps ? null : apps.FirstOrDefault(a => a.Slug == input.What.Apps[0]);
            var stacks = input.What.AllApps ? null : new[] { single?.ProjectName ?? StackOf(input.What.Apps[0]) };
            await _client.PutScheduleAsync(name, PlanSchedules.ToBody(input, stacks, [], planApi: false), ct, single?.NodeId);
        }
        else if (input.What.AllApps)
        {
            await _client.PutScheduleAsync(name, PlanSchedules.ToBody(input, null, input.What.Volumes, planApi: true), ct);
        }
        else
        {
            // The apps of this machine are in the plan itself, those of a node in its copy there (MatDock runs a schedule in one environment).
            var groups = Placement(input.What.Apps, apps);
            await _client.PutScheduleAsync(name, PlanSchedules.ToBody(input, groups.GetValueOrDefault(0) ?? [], input.What.Volumes, planApi: true), ct);
            foreach (var (node, stacks) in groups.Where(g => g.Key != 0))
            {
                await _client.PutScheduleAsync(NodeCopyName(name, node), PlanSchedules.ToBody(input, stacks, [], planApi: true), ct, node);
            }
        }

        // MatDock identifies a schedule by its name: a rename is a new plan and the end of the old one with its copies.
        if (!string.IsNullOrEmpty(input.Id) && !string.Equals(input.Id, name, StringComparison.Ordinal))
        {
            await DeletePlanAsync(input.Id, ct);
        }

        await SyncNodeSchedulesAsync(_ => { }, ct);
    }

    /// <summary>
    /// The stacks of chosen apps (slugs, or stacks as MatDock names them) by the node they run on (0 = this machine); one MatOS does not know stays on this
    /// machine as it is.
    /// </summary>
    public Dictionary<long, List<string>> Placement(IEnumerable<string> slugsOrStacks, IReadOnlyList<InstalledApp> apps)
    {
        var groups = new Dictionary<long, List<string>>();
        foreach (var value in slugsOrStacks.Distinct())
        {
            var app = apps.FirstOrDefault(a => a.Slug == value || a.ProjectName == value);
            var node = app?.NodeId ?? 0;
            var stack = app?.ProjectName ?? (value.StartsWith(_projectPrefix, StringComparison.Ordinal) || SlugOf(value) is not null ? value : StackOf(value));
            var list = groups.TryGetValue(node, out var found) ? found : groups[node] = [];
            if (!list.Contains(stack))
            {
                list.Add(stack);
            }
        }

        return groups;
    }

    public async Task DeletePlanAsync(string id, CancellationToken ct = default)
    {
        foreach (var schedule in (await _client.ListSchedulesAsync(ct)).OfType<JsonObject>())
        {
            var name = schedule["name"]?.GetValue<string>();
            if (name == id || NodeCopyOf(schedule)?.Name == id)
            {
                await _client.DeleteScheduleAsync(name!, ct);
            }
        }
    }

    public async Task<bool> RunPlanAsync(string id, Action<string> log, CancellationToken ct = default)
    {
        var names = PlanAndCopies(await _client.ListSchedulesAsync(ct), id).Select(s => s["name"]!.GetValue<string>()).ToList();
        if (names.Count == 0)
        {
            throw new InvalidOperationException("The plan does not exist (any more).");
        }

        var started = DateTime.UtcNow;
        if (!await _client.RunScheduleAsync(names[0], ct))
        {
            log("The plan is running already.");
            return false;
        }

        foreach (var copy in names.Skip(1))
        {
            await _client.RunScheduleAsync(copy, ct);
        }

        log("MatDock is running the plan ...");
        var waited = TimeSpan.Zero;
        var step = TimeSpan.FromSeconds(3);
        while (true)
        {
            await Task.Delay(step, ct);
            waited += step;
            var mine = PlanAndCopies(await _client.ListSchedulesAsync(ct), id).Select(s => PlanSchedules.FromSchedule(s, SlugOf)).ToList();
            if (mine.Any(p => p.Running))
            {
                continue;
            }

            var runs = mine.Select(p => p.LastRun).Where(r => r is not null && r.AtUtc >= started.AddSeconds(-5)).ToList();
            if (runs.Count < mine.Count && waited < TimeSpan.FromMinutes(1))
            {
                continue;
            }

            var run = PlanSchedules.Merge(runs);
            if (run?.Message is { Length: > 0 } message)
            {
                log(message);
            }

            if (run?.Ok == false)
            {
                throw new InvalidOperationException(run.Message ?? "The plan failed.");
            }

            return true;
        }
    }

    public async Task SetPlanEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        foreach (var schedule in PlanAndCopies(await _client.ListSchedulesAsync(ct), id))
        {
            var body = PlanSchedules.BodyOf(schedule);
            body["enabled"] = enabled;
            await _client.PutScheduleAsync(schedule["name"]!.GetValue<string>(), body, ct, MatDockClient.EnvironmentOf(schedule));
        }
    }

    /// <summary>The schedule of a plan first, then its copies on the nodes.</summary>
    private static List<JsonObject> PlanAndCopies(JsonArray schedules, string name)
    {
        var all = schedules.OfType<JsonObject>().ToList();
        return all.Where(s => s["name"]?.GetValue<string>() == name && NodeCopyOf(s) is null)
            .Concat(all.Where(s => NodeCopyOf(s)?.Name == name))
            .ToList();
    }

    /// <summary>
    /// Gives every node the copies its apps need (and takes the copies a node does not need any more): a plan of all apps gets a copy on every node with apps;
    /// a plan of chosen apps holds the ones of this machine and a copy on each node that runs some of them. Run after a plan is saved and after an app moved.
    /// </summary>
    public async Task SyncNodeSchedulesAsync(Action<string> log, CancellationToken ct = default)
    {
        var schedules = (await _client.ListSchedulesAsync(ct)).OfType<JsonObject>().ToList();
        var nodesWithApps = await _nodes.NodesWithAppsAsync(ct);
        var apps = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
        var copies = schedules.Select(s => (Schedule: s, Of: NodeCopyOf(s))).Where(c => c.Of is not null).Select(c => (c.Schedule, Of: c.Of!.Value)).ToList();
        var bases = schedules.Where(s => NodeCopyOf(s) is null && Owner.IsOurs(s["managedBy"]?.GetValue<string>())).ToList();
        var wanted = new HashSet<(string, long)>();
        foreach (var schedule in bases)
        {
            var name = schedule["name"]!.GetValue<string>();
            if (schedule["stack"] is not null)
            {
                continue; // one app: the schedule itself runs where that app runs
            }

            if (schedule["stacks"] is not JsonArray chosen)
            {
                foreach (var node in nodesWithApps)
                {
                    var body = PlanSchedules.BodyOf(schedule);
                    if (body.ContainsKey("volumes"))
                    {
                        body["volumes"] = new JsonArray();
                    }

                    await _client.PutScheduleAsync(NodeCopyName(name, node), body, ct, node);
                    wanted.Add((name, node));
                }

                continue;
            }

            // Chosen apps: all of them, wherever they were put before, placed again by where they run now.
            var stacks = chosen.Select(n => n?.GetValue<string>())
                .Concat(copies.Where(c => c.Of.Name == name).SelectMany(c => (c.Schedule["stacks"] as JsonArray ?? []).Select(n => n?.GetValue<string>())))
                .Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct().ToList();
            var groups = Placement(stacks, apps);
            var here = groups.GetValueOrDefault(0) ?? [];
            if (!here.OrderBy(s => s).SequenceEqual(chosen.Select(n => n?.GetValue<string>() ?? "").OrderBy(s => s)))
            {
                var body = PlanSchedules.BodyOf(schedule);
                body["stacks"] = new JsonArray(here.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
                await _client.PutScheduleAsync(name, body, ct, MatDockClient.EnvironmentOf(schedule));
            }

            foreach (var (node, list) in groups.Where(g => g.Key != 0))
            {
                var body = PlanSchedules.BodyOf(schedule);
                body["stacks"] = new JsonArray(list.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
                body["volumes"] = new JsonArray();
                await _client.PutScheduleAsync(NodeCopyName(name, node), body, ct, node);
                wanted.Add((name, node));
            }
        }

        foreach (var (_, of) in copies)
        {
            if (!wanted.Contains((of.Name, of.Node)))
            {
                await _client.DeleteScheduleAsync(NodeCopyName(of.Name, of.Node), ct);
                log($"The plan {of.Name} no longer runs on node {of.Node}.");
            }
        }
    }

    // ------------------------------------------------------------------ mapping

    private BackupItem? ToItem(JsonObject b, IReadOnlyDictionary<string, InstalledApp> apps)
    {
        var stack = b["stack"]?.GetValue<string>();
        if (stack is null || !stack.StartsWith(_projectPrefix, StringComparison.Ordinal))
        {
            return null; // a backup of a stack that is not one of MatOS's apps
        }

        var slug = stack[_projectPrefix.Length..];
        var app = apps.GetValueOrDefault(slug);
        var volumes = (b["volumes"] as JsonArray)?.OfType<JsonObject>()
            .Select(v => new BackupVolume(v["id"]?.ToString() ?? "", v["volume"]?.GetValue<string>() ?? "", Long(v, "sizeBytes") ?? 0))
            .Where(v => v.Id.Length > 0 && v.Name.Length > 0)
            .ToList();
        return new BackupItem(
            $"matdock:{b["id"]?.ToString()}",
            "matdock",
            slug,
            app?.Name ?? slug,
            app?.CatalogId ?? string.Empty,
            KindOf(b),
            (b["status"]?.GetValue<string>() ?? "succeeded").ToLowerInvariant() switch
            {
                "failed" => BackupStatus.Failed,
                "running" => BackupStatus.Running,
                _ => BackupStatus.Succeeded,
            },
            b["createdAt"]?.GetValue<DateTime>().ToUniversalTime() ?? DateTime.UtcNow,
            Long(b, "sizeBytes") ?? 0,
            b["volumeCount"]?.GetValue<int>() ?? 0,
            b["consistent"]?.GetValue<bool>() ?? false,
            b["note"]?.GetValue<string>(),
            b["message"]?.GetValue<string>() is { Length: > 0 } message && !string.Equals(b["status"]?.GetValue<string>(), "succeeded", StringComparison.OrdinalIgnoreCase) ? message : null,
            TargetNameOf(b),
            PlanNameOf(b),
            null,
            volumes);
    }

    private static BackupItem ToVolumeItem(JsonObject v)
    {
        var volume = v["volume"]?.GetValue<string>() ?? string.Empty;
        return new BackupItem(
            $"matdock:{VolumePrefix}{v["id"]?.ToString()}",
            "matdock",
            string.Empty,
            volume,
            string.Empty,
            KindOf(v),
            BackupStatus.Succeeded,
            v["createdAt"]?.GetValue<DateTime>().ToUniversalTime() ?? DateTime.UtcNow,
            Long(v, "sizeBytes") ?? 0,
            1,
            true,
            v["note"]?.GetValue<string>(),
            null,
            TargetNameOf(v),
            PlanNameOf(v),
            volume);
    }

    private static BackupKind KindOf(JsonObject b) => (b["kind"]?.GetValue<string>() ?? "manual").ToLowerInvariant() switch
    {
        "scheduled" => BackupKind.Scheduled,
        "preupdate" => BackupKind.PreUpdate,
        _ => BackupKind.Manual,
    };

    private static string? TargetNameOf(JsonObject b) => b["targetId"] is null ? null : b["targetName"]?.GetValue<string>() ?? "a target that was removed";

    /// <summary>The plan that made a backup (a node's copy counts as its plan).</summary>
    private static string? PlanNameOf(JsonObject b)
    {
        if (b["scheduleName"] is not JsonValue value || !value.TryGetValue<string>(out var name) || name.Length == 0)
        {
            return null;
        }

        var match = CopyName.Match(name);
        return match.Success ? match.Groups["name"].Value : name;
    }

    private static long? Long(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;
}
