using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Engines;

/// <summary>
/// Client of the MatDock REST API (see docs/ENGINES.md). MatDock owns the stacks, their containers, backups and schedules; what
/// MatOS writes there carries <c>managedBy: matos</c>. Long tasks are asynchronous operations whose output is followed here
/// and forwarded to the job log.
/// </summary>
public sealed class MatDockClient : EngineClient
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromMinutes(45);

    public MatDockClient(EngineLocator locator, IHttpClientFactory http, ILogger<MatDockClient>? logger = null)
        : base(locator, http, logger)
    {
    }

    protected override string CatalogId => "matdock";

    protected override string KeyVariable => "MATDOCK_API_KEY";

    protected override string DisplayName => "MatDock";

    /// <summary>Makes sure MatDock manages the Docker engine of this host (an environment of type Local).</summary>
    public Task EnsureLocalEnvironmentAsync(CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, "environments/local", new JsonObject(), null, ct);

    // ------------------------------------------------------------------ reading (what the pages show: Engines/RuntimeReader)

    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(6);

    /// <summary>
    /// <paramref name="path"/> on a node: <c>?environment=&lt;id&gt;</c> added (or <c>&amp;</c> after a query); unchanged for this machine (null: MatDock's local
    /// environment). docs/ARCHITECTURE.md "Nodes".
    /// </summary>
    public static string At(string path, long? node)
        => node is { } id ? $"{path}{(path.Contains('?', StringComparison.Ordinal) ? '&' : '?')}environment={id}" : path;

    /// <summary>Every stack of the host (or of a node) with its containers (no usage: that would cost a sampling interval).</summary>
    public async Task<JsonArray?> ListStacksAsync(CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At("stacks", node), null, ReadTimeout, ct) as JsonArray;

    /// <summary>Every environment of MatDock (the nodes): type, host, status, Docker version, the mark, the public key, the last reading.</summary>
    public async Task<JsonArray?> ListEnvironmentsAsync(CancellationToken ct = default)
        => await SendAsync(HttpMethod.Get, "environments", null, ReadTimeout, ct) as JsonArray;

    /// <summary>
    /// Creates or changes an SSH environment (a node) by name. Without a key MatDock generates one and answers its public key (<c>publicKey</c>), to be put into
    /// <c>authorized_keys</c> on the host; it tests the connection at once (<c>connected</c>, <c>message</c>). <c>managedBy</c> is set on create only.
    /// </summary>
    public async Task<JsonObject> PutSshEnvironmentAsync(string name, string host, int port, string user, bool newKey, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Put, $"environments/ssh/{Uri.EscapeDataString(name)}",
            new JsonObject { ["host"] = host, ["port"] = port, ["username"] = user, ["generateKey"] = newKey, ["managedBy"] = Owner.Name },
            TimeSpan.FromSeconds(60), ct) as JsonObject ?? throw new InvalidOperationException("MatDock did not answer.");

    /// <summary>Connects to a node again: <c>{connected, status, dockerVersion, hostKey, message}</c>.</summary>
    public async Task<JsonObject> TestEnvironmentAsync(long id, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Post, $"environments/{id}/test", new JsonObject(), TimeSpan.FromSeconds(60), ct) as JsonObject
            ?? throw new InvalidOperationException("MatDock did not answer.");

    /// <summary>Removes a node MatOS added; MatDock refuses (HTTP 409, with the reason) one of another tool, the local one, or one with stacks or schedules.</summary>
    public Task DeleteEnvironmentAsync(long id, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"environments/{id}?managedBy={Owner.Name}", null, null, ct);

    /// <summary>The local environment: the version of Docker and the last reading of the host.</summary>
    public async Task<JsonObject?> GetLocalEnvironmentAsync(CancellationToken ct = default)
        => (await SendAsync(HttpMethod.Get, "environments", null, ReadTimeout, ct) as JsonArray)?
            .OfType<JsonObject>()
            .FirstOrDefault(e => e["type"]?.GetValue<string>() == "local");

    /// <summary>
    /// Every container of the host with its CPU, memory, network and disk I/O (MatDock samples them, so the first answer takes a moment). <paramref name="maxAgeSeconds"/>
    /// is how old MatDock's shared sample may be (3-30; the Task Manager asks for a fresh one).
    /// </summary>
    public async Task<JsonArray?> ListContainersAsync(CancellationToken ct = default, int? maxAgeSeconds = null, long? node = null)
        => await SendAsync(HttpMethod.Get, At(maxAgeSeconds is { } age ? $"containers?maxAge={age}" : "containers", node), null, TimeSpan.FromSeconds(12), ct) as JsonArray;

    /// <summary>A live reading of the host (CPU, memory and disk in bytes, uptime), at most a few seconds old; an older MatDock answers 404 (an exception).</summary>
    public async Task<JsonObject?> GetHostAsync(CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At("host", node), null, ReadTimeout, ct) as JsonObject;

    /// <summary>Starts, stops or restarts one container (<c>start</c>, <c>stop</c>, <c>restart</c>); MatDock answers when Docker is done.</summary>
    public Task ContainerActionAsync(string container, string action, CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Post, At($"containers/{Uri.EscapeDataString(container)}/actions/{action}", node), null, TimeSpan.FromSeconds(60), ct);

    /// <summary>The last lines of the log of a container (plain text).</summary>
    public async Task<string?> GetContainerLogsAsync(string container, int tail, CancellationToken ct = default, long? node = null)
    {
        using var buffer = new MemoryStream();
        await CopyToAsync(At($"containers/{Uri.EscapeDataString(container)}/logs?tail={tail}", node), buffer, ct);
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray()).TrimEnd();
    }

    // ------------------------------------------------------------------ stacks

    /// <summary>Creates or updates the stack. With <paramref name="deploy"/> the stack is also started and the id of the operation is returned.</summary>
    public async Task<string?> UpsertStackAsync(StackSpec spec, bool deploy, bool pull, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["composeYaml"] = spec.Compose,
            ["envContent"] = spec.Env,
            ["managedBy"] = Owner.Name,
            ["deploy"] = deploy,
            ["pull"] = pull,
        };
        var answer = await SendAsync(HttpMethod.Put, At($"stacks/{Uri.EscapeDataString(spec.Name)}", spec.Node), body, null, ct);
        return answer?["operationId"]?.GetValue<string>();
    }

    /// <summary>The names of the stacks that carry the mark of MatOS (or of Mattiverse before it: <see cref="Owner"/>), of this machine or of a node.</summary>
    public async Task<List<string>> ListManagedStackNamesAsync(CancellationToken ct = default, long? node = null)
    {
        var names = new List<string>();
        foreach (var owner in Owner.All)
        {
            names.AddRange(((await GetAsync(At($"stacks?managedBy={owner}", node), ct) as JsonArray) ?? [])
                .OfType<JsonObject>()
                .Select(s => s["name"]?.GetValue<string>())
                .Where(n => !string.IsNullOrEmpty(n))
                .Select(n => n!));
        }

        return names.Distinct(StringComparer.Ordinal).ToList();
    }

    public async Task<StackSpec?> GetStackAsync(string name, string slug, CancellationToken ct = default, long? node = null)
    {
        try
        {
            var answer = await GetAsync(At($"stacks/{Uri.EscapeDataString(name)}", node), ct);
            return answer is null
                ? null
                : new StackSpec(name, slug, answer["composeYaml"]?.GetValue<string>() ?? string.Empty, answer["envContent"]?.GetValue<string>() ?? string.Empty, node);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "MatDock has no stack {Stack}", name);
            return null;
        }
    }

    /// <summary>Starts an action (<c>start</c>, <c>stop</c>, <c>restart</c>, <c>pull</c>, <c>redeploy</c>, <c>update</c>) and returns the operation id.</summary>
    public async Task<string> StartActionAsync(string name, string action, CancellationToken ct = default, long? node = null)
    {
        var answer = await SendAsync(HttpMethod.Post, At($"stacks/{Uri.EscapeDataString(name)}/actions/{action}", node), new JsonObject { ["backupFirst"] = false }, null, ct);
        return answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not start the operation.");
    }

    public async Task<string> DeleteStackAsync(string name, bool volumes, CancellationToken ct = default, long? node = null)
    {
        var answer = await SendAsync(HttpMethod.Delete, At($"stacks/{Uri.EscapeDataString(name)}?volumes={(volumes ? "true" : "false")}", node), null, null, ct);
        return answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not start the operation.");
    }

    // ------------------------------------------------------------------ backups

    /// <summary>Starts a bundle backup of a stack; <paramref name="targetId"/> null = MatDock's own data volume.</summary>
    public async Task<string> StartBackupAsync(string stack, bool stopContainers, string? note, long? targetId = null, CancellationToken ct = default, long? node = null)
    {
        var body = new JsonObject { ["stopContainers"] = stopContainers, ["note"] = note, ["targetId"] = targetId };
        var answer = await SendAsync(HttpMethod.Post, At($"stacks/{Uri.EscapeDataString(stack)}/backups", node), body, null, ct);
        return answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not start the backup.");
    }

    /// <summary>The bundles of a stack (or all) of this machine or of a node: MatDock lists those of one environment.</summary>
    public async Task<JsonArray> ListBackupsAsync(string? stack, CancellationToken ct = default, long? node = null)
        => await GetAsync(At(stack is null ? "backups" : $"backups?stack={Uri.EscapeDataString(stack)}", node), ct) as JsonArray ?? [];

    /// <summary>
    /// Restores a bundle; <paramref name="intoNode"/> restores it into another environment (the stack moves there; apiVersion 8), <paramref name="volumesOnly"/>
    /// only its volumes (the stack is MatOS's to deploy).
    /// </summary>
    public async Task<string> StartRestoreAsync(string backupId, bool backupCurrentFirst, CancellationToken ct = default, long? intoNode = null, bool volumesOnly = false)
    {
        var body = new JsonObject { ["backupCurrentFirst"] = backupCurrentFirst };
        if (intoNode is { } node)
        {
            body["environment"] = node.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (volumesOnly)
        {
            body["volumesOnly"] = true;
        }

        var answer = await SendAsync(HttpMethod.Post, $"backups/{Uri.EscapeDataString(backupId)}/restore", body, null, ct);
        return answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not start the restore.");
    }

    public Task DeleteBackupAsync(string backupId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"backups/{Uri.EscapeDataString(backupId)}", null, null, ct);

    public Task DownloadBackupAsync(string backupId, Stream destination, CancellationToken ct = default)
        => CopyToAsync($"backups/{Uri.EscapeDataString(backupId)}/download", destination, ct);

    public async Task<JsonArray> ListSchedulesAsync(CancellationToken ct = default)
        => await GetAsync("backup-schedules", ct) as JsonArray ?? [];

    /// <summary>Saves a bundle schedule; MatDock runs it in one environment: this machine, or the node <paramref name="node"/>.</summary>
    public Task PutScheduleAsync(string name, JsonObject body, CancellationToken ct = default, long? node = null)
    {
        body["managedBy"] = Owner.Name;
        return SendAsync(HttpMethod.Put, At($"backup-schedules/{Uri.EscapeDataString(name)}", node), body, null, ct);
    }

    public Task DeleteScheduleAsync(string name, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"backup-schedules/{Uri.EscapeDataString(name)}", null, null, ct);

    // ------------------------------------------------------------------ backup plans (apiVersion 10)

    /// <summary>
    /// The API version that has the backup plans: a schedule with a cron or by hand only, several stacks and volumes, tiers of retention, its last run and
    /// <c>run</c>; the volume backups; FTP targets (docs/ENGINES.md "Backup plans").
    /// </summary>
    public const int PlansApiVersion = 10;

    /// <summary>Whether this MatDock has the backup plans.</summary>
    public async Task<bool> HasPlansAsync(CancellationToken ct = default)
        => await GetStatusAsync(ct) is { ApiVersion: >= PlansApiVersion };

    /// <summary>Backs up one volume alone now (apiVersion 10): the id of the operation, whose result holds <c>{backupId}</c>.</summary>
    public async Task<string> StartVolumeBackupAsync(string volume, string? note, CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Post, Volume(volume) + "/backups", new JsonObject { ["stopContainers"] = false, ["note"] = note }, null, ct);
        return answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not start the backup of the volume.");
    }

    /// <summary>Starts a schedule now in the background, also a paused one or one by hand only. False when it runs already (HTTP 409).</summary>
    public async Task<bool> RunScheduleAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await SendAsync(HttpMethod.Post, $"backup-schedules/{Uri.EscapeDataString(name)}/run", new JsonObject(), null, ct);
            return true;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 409", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "The backup schedule {Schedule} runs already", name);
            return false;
        }
    }

    /// <summary>The backups of single volumes of this machine or of a node.</summary>
    public async Task<JsonArray> ListVolumeBackupsAsync(CancellationToken ct = default, long? node = null)
        => await GetAsync(At("volume-backups", node), ct) as JsonArray ?? [];

    /// <summary>
    /// Restores the archive of one volume (a volume backup, or one volume of a bundle): into its own volume when <paramref name="volume"/> is null, else into a new
    /// volume of that name with the mark of MatOS (a copy; MatDock refuses an existing name).
    /// </summary>
    public async Task<string> StartVolumeRestoreAsync(string volumeBackupId, string? volume, string? description, CancellationToken ct = default)
    {
        var body = new JsonObject { ["stopContainers"] = true };
        if (volume is not null)
        {
            body["volume"] = volume;
            body["managedBy"] = Owner.Name;
            body["description"] = description;
        }

        var answer = await SendAsync(HttpMethod.Post, $"volume-backups/{Uri.EscapeDataString(volumeBackupId)}/restore", body, null, ct);
        return answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not start the restore.");
    }

    public Task DeleteVolumeBackupAsync(string volumeBackupId, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"volume-backups/{Uri.EscapeDataString(volumeBackupId)}", null, null, ct);

    public Task DownloadVolumeBackupAsync(string volumeBackupId, Stream destination, CancellationToken ct = default)
        => CopyToAsync($"volume-backups/{Uri.EscapeDataString(volumeBackupId)}/download", destination, ct);

    // ------------------------------------------------------------------ backup targets (apiVersion 5)

    /// <summary>The backup targets (SMB, WebDAV, SFTP, restic) without their secrets. Null when this MatDock has no targets API yet (HTTP 404).</summary>
    public async Task<JsonArray?> ListTargetsAsync(CancellationToken ct = default)
    {
        try
        {
            return await GetAsync("backup-targets", ct) as JsonArray ?? [];
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "This MatDock has no backup targets yet");
            return null;
        }
    }

    public async Task<JsonObject?> GetTargetAsync(long id, CancellationToken ct = default)
    {
        try
        {
            return await GetAsync($"backup-targets/{id}", ct) as JsonObject;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "MatDock has no backup target {TargetId}", id);
            return null;
        }
    }

    /// <summary>Creates a target with the mark of MatOS; returns it as MatDock answers it.</summary>
    public async Task<JsonObject> CreateTargetAsync(JsonObject body, CancellationToken ct = default)
    {
        body["managedBy"] = Owner.Name;
        return await SendAsync(HttpMethod.Post, "backup-targets", body, null, ct) as JsonObject
            ?? throw new InvalidOperationException("MatDock did not create the target.");
    }

    /// <summary>Changes a target (a blank password or key keeps the stored one; the type stays).</summary>
    public Task UpdateTargetAsync(long id, JsonObject body, CancellationToken ct = default)
        => SendAsync(HttpMethod.Put, $"backup-targets/{id}", body, null, ct);

    /// <summary>Deletes a target; MatDock refuses (HTTP 409, with the reason) while backups are kept there or a schedule writes to it.</summary>
    public Task DeleteTargetAsync(long id, CancellationToken ct = default)
        => SendAsync(HttpMethod.Delete, $"backup-targets/{id}", null, null, ct);

    private static readonly TimeSpan TestTimeout = TimeSpan.FromSeconds(60);

    /// <summary>Writes and deletes a test file at a saved target (an SFTP target keeps the host key it sees the first time).</summary>
    public async Task<(bool Ok, string Message)> TestTargetAsync(long id, CancellationToken ct = default)
        => TestResult(await SendAsync(HttpMethod.Post, $"backup-targets/{id}/test", new JsonObject(), TestTimeout, ct));

    /// <summary>Tests unsaved input; <c>id</c> in the body fills blank secrets from that saved target.</summary>
    public async Task<(bool Ok, string Message)> TestTargetInputAsync(JsonObject body, CancellationToken ct = default)
        => TestResult(await SendAsync(HttpMethod.Post, "backup-targets/test", body, TestTimeout, ct));

    private static (bool Ok, string Message) TestResult(JsonNode? answer)
        => (answer?["ok"]?.GetValue<bool>() ?? false, answer?["message"]?.GetValue<string>() ?? "No answer.");

    // ------------------------------------------------------------------ the mark of Mattiverse

    /// <summary>
    /// Gives the stacks and the schedules Mattiverse marked (<c>managedBy: mattiverse</c>) the mark of MatOS, all at once. MatDock backs up with a schedule for
    /// all apps (no stack) exactly the stacks whose mark is the schedule's: were the stacks re-marked one by one with their next deploy, and the schedules with
    /// their next save, such a schedule would silently leave out part of the apps. A stack is written back as it is (<c>deploy: false</c>: nothing restarts),
    /// a schedule with what it has. One that MatDock refuses is reported and left; the rest goes on. Returns how many were re-marked.
    /// </summary>
    public async Task<int> RemarkLegacyAsync(Action<string> log, CancellationToken ct = default)
    {
        var count = 0;
        var stacks = ((await GetAsync($"stacks?managedBy={Owner.Legacy}", ct) as JsonArray) ?? [])
            .OfType<JsonObject>()
            .Where(s => string.Equals(s["managedBy"]?.GetValue<string>(), Owner.Legacy, StringComparison.OrdinalIgnoreCase))
            .Select(s => s["name"]?.GetValue<string>())
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();
        foreach (var name in stacks)
        {
            try
            {
                if (await GetStackAsync(name, name, ct) is { } spec)
                {
                    await UpsertStackAsync(spec, deploy: false, pull: false, ct);
                    count++;
                }
            }
            catch (InvalidOperationException ex)
            {
                Logger.LogWarning(ex, "MatDock kept the mark of Mattiverse on the stack {Stack}", name);
                log($"Warning: MatDock kept the mark of Mattiverse on the stack {name}: {ex.Message}");
            }
        }

        foreach (var schedule in (await ListSchedulesAsync(ct)).OfType<JsonObject>())
        {
            if (!string.Equals(schedule["managedBy"]?.GetValue<string>(), Owner.Legacy, StringComparison.OrdinalIgnoreCase)
                || schedule["name"]?.GetValue<string>() is not { Length: > 0 } name)
            {
                continue;
            }

            try
            {
                await PutScheduleAsync(name, ScheduleBodyOf(schedule), ct, EnvironmentOf(schedule));
                count++;
            }
            catch (InvalidOperationException ex)
            {
                Logger.LogWarning(ex, "MatDock kept the mark of Mattiverse on the schedule {Schedule}", name);
                log($"Warning: MatDock kept the mark of Mattiverse on the schedule {name}: {ex.Message}");
            }
        }

        return count;
    }

    /// <summary>The body of <c>PUT backup-schedules/{name}</c> that keeps a schedule as MatDock listed it (the mark is set by <see cref="PutScheduleAsync"/>).</summary>
    public static JsonObject ScheduleBodyOf(JsonObject schedule) => Backups.PlanSchedules.BodyOf(schedule);

    /// <summary>The environment a listed schedule runs in, so a PUT that keeps it leaves it there (null: MatDock did not say, this machine).</summary>
    public static long? EnvironmentOf(JsonObject schedule)
        => schedule["environmentId"] is JsonValue v && v.TryGetValue<long>(out var id) ? id : null;

    // ------------------------------------------------------------------ volumes and their files (apiVersion 9)

    /// <summary>The API version that has the volumes of MatOS (kinds, users, sizes, shares, the files of a volume).</summary>
    public const int VolumesApiVersion = 9;

    /// <summary>The API version that makes a volume of a folder of this machine (kind <c>folder</c>, <c>folderPath</c>) and tells the free space of a volume.</summary>
    public const int FolderVolumesApiVersion = 13;

    private static string Volume(string name) => "volumes/" + Uri.EscapeDataString(name);

    private static string Path(string? path) => Uri.EscapeDataString(path ?? string.Empty);

    /// <summary>Every volume of this machine (or a node): kind, mark, users, the settings of a share without its password; <paramref name="sizes"/> adds the sizes.</summary>
    public async Task<JsonArray> ListVolumesAsync(bool sizes, CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At(sizes ? "volumes?size=true" : "volumes", node), null, TimeSpan.FromSeconds(sizes ? 120 : 20), ct) as JsonArray ?? [];

    /// <summary>One volume, or null when there is none of that name.</summary>
    public async Task<JsonObject?> GetVolumeAsync(string name, bool size, CancellationToken ct = default, long? node = null)
    {
        try
        {
            return await SendAsync(HttpMethod.Get, At(Volume(name) + (size ? "?size=true" : string.Empty), node), null, TimeSpan.FromSeconds(size ? 120 : 20), ct) as JsonObject;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "MatDock has no volume {Volume}", name);
            return null;
        }
    }

    /// <summary>The disk a volume lives on (apiVersion 13): its size and what is free, in bytes; null without the volume or an answer.</summary>
    public async Task<(long Total, long Free)?> GetVolumeSpaceAsync(string name, CancellationToken ct = default, long? node = null)
    {
        try
        {
            if (await SendAsync(HttpMethod.Get, At(Volume(name) + "/space", node), null, TimeSpan.FromSeconds(30), ct) is JsonObject space
                && space["totalBytes"] is JsonValue t && t.TryGetValue<long>(out var total)
                && space["freeBytes"] is JsonValue f && f.TryGetValue<long>(out var free))
            {
                return (total, free);
            }
        }
        catch (InvalidOperationException ex)
        {
            Logger.LogDebug(ex, "MatDock did not say the space of the volume {Volume}", name);
        }

        return null;
    }

    /// <summary>Makes a volume with the mark of MatOS (a local one, or a share by the body).</summary>
    public async Task CreateVolumeAsync(JsonObject body, CancellationToken ct = default, long? node = null)
    {
        body["managedBy"] = Owner.Name;
        await SendAsync(HttpMethod.Post, At("volumes", node), body, TimeSpan.FromSeconds(60), ct);
    }

    /// <summary>Changes a share of MatOS (MatDock makes it again with the same name; a blank password keeps the stored one).</summary>
    public async Task ReplaceVolumeAsync(string name, JsonObject body, string owner, CancellationToken ct = default, long? node = null)
    {
        body["managedBy"] = owner;
        await SendAsync(HttpMethod.Put, At(Volume(name), node), body, TimeSpan.FromSeconds(60), ct);
    }

    /// <summary>Removes a volume of MatOS that no container uses (MatDock refuses another, HTTP 409 with the reason).</summary>
    public Task DeleteVolumeAsync(string name, CancellationToken ct = default, long? node = null) => DeleteOwnedAsync(At(Volume(name), node), ct);

    /// <summary>Mounts the settings of a share once: <c>(ok, message)</c>; <c>name</c> in the body fills a blank password from that volume.</summary>
    public async Task<(bool Ok, string Message)> TestVolumeInputAsync(JsonObject body, CancellationToken ct = default, long? node = null)
        => Outcome(await SendAsync(HttpMethod.Post, At("volumes/test", node), body, TimeSpan.FromSeconds(120), ct));

    /// <summary>Mounts a saved volume in a helper: does it work, can it be written.</summary>
    public async Task<(bool Ok, string Message)> TestVolumeAsync(string name, CancellationToken ct = default, long? node = null)
        => Outcome(await SendAsync(HttpMethod.Post, At(Volume(name) + "/test", node), new JsonObject(), TimeSpan.FromSeconds(120), ct));

    private static (bool Ok, string Message) Outcome(JsonNode? answer)
        => (answer?["ok"]?.GetValue<bool>() == true, answer?["message"]?.GetValue<string>() ?? "MatDock did not say.");

    // Every call of the files takes the node of the volume (docs/ARCHITECTURE.md "Nodes", "The file manager"): null is this machine, else ?environment=<id>
    // as every other call for something on a node (At).

    /// <summary>The entries of a folder of a volume: <c>{path, entries: [{name, isDirectory, size}]}</c>; null when there is no such folder.</summary>
    public async Task<JsonObject?> ListFilesAsync(string volume, string path, CancellationToken ct = default, long? node = null)
    {
        try
        {
            return await SendAsync(HttpMethod.Get, At($"{Volume(volume)}/files?path={Path(path)}", node), null, TimeSpan.FromSeconds(60), ct) as JsonObject;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "The volume {Volume} has no folder there", volume);
            return null;
        }
    }

    /// <summary>What a path is (<c>{name, isDirectory, size}</c>), or null when there is nothing.</summary>
    public async Task<JsonObject?> StatFileAsync(string volume, string path, CancellationToken ct = default, long? node = null)
    {
        try
        {
            return await SendAsync(HttpMethod.Get, At($"{Volume(volume)}/files/stat?path={Path(path)}", node), null, TimeSpan.FromSeconds(30), ct) as JsonObject;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "The volume {Volume} has nothing at that path", volume);
            return null;
        }
    }

    /// <summary>The beginning of a text file (512 KB at most): <c>{content, truncated, isBinary, nonUtf8, size}</c>.</summary>
    public async Task<JsonObject?> ReadFileAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At($"{Volume(volume)}/files/read?path={Path(path)}", node), null, TimeSpan.FromSeconds(60), ct) as JsonObject;

    /// <summary>A file as it is, to stream on.</summary>
    public Task<EngineDownload> DownloadFileAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => OpenAsync(At($"{Volume(volume)}/files/download?path={Path(path)}", node), ct);

    /// <summary>Writes <paramref name="content"/> into a file of a volume; <paramref name="overwrite"/> false refuses an existing one (HTTP 409).</summary>
    public Task UploadFileAsync(string volume, string path, Stream content, long? length, bool overwrite, CancellationToken ct = default, long? node = null)
        => SendStreamAsync(HttpMethod.Put, At($"{Volume(volume)}/files?path={Path(path)}&overwrite={(overwrite ? "true" : "false")}", node), content, length, TimeSpan.FromHours(1), ct);

    public Task MakeFolderAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Post, At($"{Volume(volume)}/files/folder", node), new JsonObject { ["path"] = path }, TimeSpan.FromSeconds(30), ct);

    public Task MoveFileAsync(string volume, string from, string to, CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Post, At($"{Volume(volume)}/files/move", node), new JsonObject { ["from"] = from, ["to"] = to }, TimeSpan.FromMinutes(10), ct);

    public Task DeleteFileAsync(string volume, string path, CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Delete, At($"{Volume(volume)}/files?path={Path(path)}", node), null, TimeSpan.FromMinutes(10), ct);

    // ------------------------------------------------------------------ the file manager (apiVersion 11)

    /// <summary>
    /// The API version of the file manager: the time of an entry, a part of a file (Range), an upload in parts (append), copy within a volume, copy or move between
    /// volumes, a zip, a search (docs/ENGINES.md "The file manager").
    /// </summary>
    public const int FilesApiVersion = 11;

    /// <summary>A file, or the part a <c>Range</c> header asks for (<see cref="EngineDownload.Partial"/>).</summary>
    public Task<EngineDownload> DownloadFileAsync(string volume, string path, string? range, CancellationToken ct = default, long? node = null)
        => OpenAsync(At($"{Volume(volume)}/files/download?path={Path(path)}", node), range, ct);

    /// <summary>Adds <paramref name="content"/> to the end of a file (made when missing): one part of an upload in parts. Returns the length the file has now.</summary>
    public async Task<long?> AppendFileAsync(string volume, string path, Stream content, long? length, CancellationToken ct = default, long? node = null)
        => (await SendStreamAsync(HttpMethod.Put, At($"{Volume(volume)}/files?path={Path(path)}&append=true", node), content, length, TimeSpan.FromHours(1), ct))?["size"] is JsonValue size
           && size.TryGetValue<long>(out var bytes) ? bytes : null;

    /// <summary>Copies within a volume; the target must not exist (HTTP 409).</summary>
    public Task CopyFileAsync(string volume, string from, string to, CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Post, At($"{Volume(volume)}/files/copy", node), new JsonObject { ["from"] = from, ["to"] = to }, TimeSpan.FromHours(12), ct);

    /// <summary>
    /// Copies or moves between volumes (or within one) of one computer: MatDock mounts both in one helper on <paramref name="node"/>, so volumes of two computers
    /// never meet here. Never over something that exists. May take hours: call it from a job.
    /// </summary>
    public Task TransferAsync(string fromVolume, string from, string toVolume, string to, bool move, CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Post, At("volumes/transfer", node),
            new JsonObject { ["fromVolume"] = fromVolume, ["from"] = from, ["toVolume"] = toVolume, ["to"] = to, ["move"] = move }, TimeSpan.FromHours(12), ct);

    /// <summary>A zip of entries of one folder, streamed as MatDock makes it.</summary>
    public Task<EngineDownload> ArchiveAsync(string volume, IEnumerable<string> paths, CancellationToken ct = default, long? node = null)
        => OpenAsync(At($"{Volume(volume)}/files/archive?" + string.Join('&', paths.Select(p => "path=" + Path(p))), node), ct);

    /// <summary>The entries below a folder whose names hold <paramref name="query"/>: <c>{path, more, entries: [{path, isDirectory, size, modified}]}</c>.</summary>
    public async Task<JsonObject?> SearchFilesAsync(string volume, string path, string query, CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At($"{Volume(volume)}/files/search?path={Path(path)}&q={Uri.EscapeDataString(query)}", node), null, TimeSpan.FromMinutes(2), ct) as JsonObject;

    // ------------------------------------------------------------------ the networks (apiVersion 14, docs/ARCHITECTURE.md "Networks")

    /// <summary>The API version with the networks: their containers, subnets and marks, made and removed with <c>managedBy</c>, a container connected or disconnected.</summary>
    public const int NetworksApiVersion = 14;

    private static string Network(string name) => "networks/" + Uri.EscapeDataString(name);

    /// <summary>Every network of this machine (or of a node): <c>[{name, id, driver, subnet, builtIn, inUse, managedBy, description, composeProject, containers: [{name, ipv4}]}]</c>.</summary>
    public async Task<JsonArray> ListNetworksAsync(CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At("networks", node), null, TimeSpan.FromSeconds(20), ct) as JsonArray ?? [];

    /// <summary>One network, or null when there is none of that name.</summary>
    public async Task<JsonObject?> GetNetworkAsync(string name, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync(HttpMethod.Get, Network(name), null, TimeSpan.FromSeconds(20), ct) as JsonObject;
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            Logger.LogDebug(ex, "MatDock has no network {Network}", name);
            return null;
        }
    }

    /// <summary>Makes a bridge network with the mark of MatOS; <paramref name="subnet"/> null lets Docker choose. MatDock answers 409 when the name exists.</summary>
    public async Task<JsonObject?> CreateNetworkAsync(string name, string? description, string? subnet, CancellationToken ct = default, long? node = null)
    {
        var body = new JsonObject { ["name"] = name, ["managedBy"] = Owner.Name };
        if (!string.IsNullOrWhiteSpace(description))
        {
            body["description"] = description;
        }

        if (!string.IsNullOrWhiteSpace(subnet))
        {
            body["subnet"] = subnet;
        }

        return await SendAsync(HttpMethod.Post, At("networks", node), body, TimeSpan.FromSeconds(60), ct) as JsonObject;
    }

    /// <summary>
    /// Removes a network of MatOS that no container is on (MatDock refuses another, HTTP 409 with the reason). With the mark MatDock listed for it
    /// (<paramref name="managedBy"/>) only that mark is sent, so a refusal names its real reason (a container still on it), not "carries another mark".
    /// </summary>
    public Task DeleteNetworkAsync(string name, string? managedBy = null, CancellationToken ct = default, long? node = null)
        => Owner.All.FirstOrDefault(o => string.Equals(o, managedBy, StringComparison.OrdinalIgnoreCase)) is { } mark
            ? SendAsync(HttpMethod.Delete, At($"{Network(name)}?managedBy={mark}", node), null, null, ct)
            : DeleteOwnedAsync(At(Network(name), node), ct);

    /// <summary>Puts a container on a network (it keeps the others).</summary>
    public Task ConnectNetworkAsync(string name, string container, IReadOnlyList<string>? aliases = null, CancellationToken ct = default)
    {
        var body = new JsonObject { ["container"] = container };
        if (aliases is { Count: > 0 })
        {
            body["aliases"] = new JsonArray(aliases.Select(a => (JsonNode)JsonValue.Create(a)!).ToArray());
        }

        return SendAsync(HttpMethod.Post, Network(name) + "/connect", body, TimeSpan.FromSeconds(60), ct);
    }

    /// <summary>Takes a container off a network.</summary>
    public Task DisconnectNetworkAsync(string name, string container, bool force = false, CancellationToken ct = default)
        => SendAsync(HttpMethod.Post, Network(name) + "/disconnect", new JsonObject { ["container"] = container, ["force"] = force }, TimeSpan.FromSeconds(60), ct);

    // ------------------------------------------------------------------ the operating system of this computer (apiVersion 7)

    // ------------------------------------------------------------------ the updates of the stacks (docs/ENGINES.md "MatDock", the update overview)

    /// <summary>The API version whose update overview MatOS reads (<c>/updates</c>) and whose <c>update</c> action has the health check and the rollback.</summary>
    public const int UpdatesApiVersion = 4;

    /// <summary>The API version whose overview names each image with its note (<c>images[]</c>) and whose check takes <c>?stacks=</c>.</summary>
    public const int UpdateDetailsApiVersion = 12;

    /// <summary>Every stack of every environment with what MatDock's last look found (<c>updates</c>, <c>error</c>, <c>checkedAt</c>); asks no registry.</summary>
    public async Task<JsonArray?> ListUpdatesAsync(CancellationToken ct = default)
        => await SendAsync(HttpMethod.Get, "updates", null, TimeSpan.FromSeconds(20), ct) as JsonArray;

    /// <summary>
    /// Looks at the registries now: an operation whose result is <c>{pending}</c>. <paramref name="stacks"/> limits it to those stacks (apiVersion 12; an older
    /// MatDock looks at all of them).
    /// </summary>
    public async Task<string> StartUpdateCheckAsync(IReadOnlyCollection<string>? stacks, CancellationToken ct = default)
    {
        var path = stacks is { Count: > 0 } ? "updates/check?stacks=" + Uri.EscapeDataString(string.Join(',', stacks)) : "updates/check";
        return OperationIdOf(await SendAsync(HttpMethod.Post, path, new JsonObject(), null, ct));
    }

    /// <summary>The API version that has the updates of the host (<c>/host/updates</c>, <c>/host/reboot</c>).</summary>
    public const int HostUpdatesApiVersion = 7;

    // Every call about the host takes a node (docs/ARCHITECTURE.md "The updates of this computer", "Nodes"): null is this machine, else MatDock's id of the
    // environment, added as ?environment= (At).

    /// <summary>What MatDock's last check of the host found (it looks every six hours by itself); asks the host nothing.</summary>
    public async Task<JsonObject?> GetHostUpdatesAsync(CancellationToken ct = default, long? node = null)
        => await SendAsync(HttpMethod.Get, At("host/updates", node), null, ReadTimeout, ct) as JsonObject;

    /// <summary>Refreshes the host's package lists and looks again: an operation whose result is the same view as <see cref="GetHostUpdatesAsync"/>.</summary>
    public async Task<string> StartHostCheckAsync(CancellationToken ct = default, long? node = null)
        => OperationIdOf(await SendAsync(HttpMethod.Post, At("host/updates/check", node), new JsonObject(), null, ct));

    /// <summary>Starts the upgrade of every package of the host on its systemd; returns the operation that follows it and the unit (to find it after a restart).</summary>
    public async Task<(string OperationId, string Unit)> StartHostUpgradeAsync(CancellationToken ct = default, long? node = null)
    {
        var answer = await SendAsync(HttpMethod.Post, At("host/updates/apply", node), new JsonObject { ["scope"] = "all" }, TimeSpan.FromMinutes(3), ct);
        return (OperationIdOf(answer), answer?["unit"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock did not name the upgrade."));
    }

    /// <summary>How an upgrade goes, read from the host (works after Docker, MatDock and MatOS restarted): its exit code once it ended and its log.</summary>
    public async Task<(bool Finished, int? ExitCode, string Log)> GetHostRunAsync(string unit, CancellationToken ct = default, long? node = null)
    {
        var answer = await SendAsync(HttpMethod.Get, At($"host/updates/runs/{Uri.EscapeDataString(unit)}", node), null, TimeSpan.FromSeconds(30), ct);
        return (answer?["finished"]?.GetValue<bool>() == true, answer?["exitCode"]?.GetValue<int>(), answer?["log"]?.GetValue<string>() ?? string.Empty);
    }

    /// <summary>Restarts the host in a few seconds (MatDock asks for the confirmation word): this computer, or the node <paramref name="node"/>.</summary>
    public Task RebootHostAsync(CancellationToken ct = default, long? node = null)
        => SendAsync(HttpMethod.Post, At("host/reboot", node), new JsonObject { ["confirm"] = "reboot" }, TimeSpan.FromSeconds(60), ct);

    private static string OperationIdOf(JsonNode? answer)
        => answer?["operationId"]?.GetValue<string>() ?? throw new InvalidOperationException("MatDock started no operation.");

    // ------------------------------------------------------------------ operations

    /// <summary>Follows an operation to its end, forwarding the output to <paramref name="log"/>. Returns the operation's <c>result</c>.</summary>
    public async Task<JsonNode?> WaitOperationAsync(string operationId, Action<string> log, CancellationToken ct = default)
    {
        var offset = 0;
        var deadline = DateTime.UtcNow + OperationTimeout;
        while (DateTime.UtcNow < deadline)
        {
            var answer = await GetAsync($"operations/{Uri.EscapeDataString(operationId)}?offset={offset}", ct)
                ?? throw new InvalidOperationException("MatDock returned nothing for the operation.");

            if (answer["output"]?.GetValue<string>() is { Length: > 0 } output)
            {
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    log(line.TrimEnd('\r'));
                }
            }

            offset = answer["offset"]?.GetValue<int>() ?? offset;
            if (answer["finished"]?.GetValue<bool>() == true)
            {
                if (answer["status"]?.GetValue<string>() == "failed")
                {
                    throw new InvalidOperationException(answer["error"]?.GetValue<string>() ?? "The operation in MatDock failed.");
                }

                return answer["result"];
            }

            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }

        throw new InvalidOperationException("The operation in MatDock took too long.");
    }
}
