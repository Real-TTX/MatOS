using System.Security.Cryptography;
using System.Text.Json;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace MatOS.Core.Backups;

/// <summary>
/// Backs up and restores apps. A backup is a folder on the data volume (<c>backups/&lt;slug&gt;/&lt;timestamp&gt;/</c>) with a
/// <c>manifest.json</c> (compose files, images, volume list) and one <c>.tar.gz</c> per volume. By default the containers are
/// stopped while the volumes are copied, so databases are consistent; they are started again afterwards, whatever happens.
/// A restore checks every archive first and keeps the data of today until all of the new one is there (<see cref="VolumeSwap"/>).
/// </summary>
public sealed class BackupService
{
    private readonly MatOSDbContext _db;
    private readonly AppPaths _paths;
    private readonly MatOSOptions _options;
    private readonly DockerCli _cli;
    private readonly DockerService _docker;
    private readonly ComposeRunner _compose;
    private readonly ComposeFiles _files;
    private readonly CatalogService _catalog;
    private readonly ISecretProtector _protector;
    private readonly ProxyPublisher _proxy;
    private readonly ILogger<BackupService> _logger;

    public BackupService(
        MatOSDbContext db,
        AppPaths paths,
        IOptions<MatOSOptions> options,
        DockerCli cli,
        DockerService docker,
        ComposeRunner compose,
        ComposeFiles files,
        CatalogService catalog,
        ISecretProtector protector,
        ProxyPublisher proxy,
        ILogger<BackupService> logger)
    {
        _db = db;
        _paths = paths;
        _options = options.Value;
        _cli = cli;
        _docker = docker;
        _compose = compose;
        _files = files;
        _catalog = catalog;
        _protector = protector;
        _proxy = proxy;
        _logger = logger;
    }

    // ------------------------------------------------------------------ backup

    public async Task<Backup> RunBackupAsync(
        InstalledApp app,
        BackupKind kind,
        bool stopContainers,
        string? note,
        Action<string> log,
        CancellationToken ct = default)
    {
        var folderName = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
        var folder = Path.Combine(_paths.BackupFolder(app.Slug), folderName);
        Directory.CreateDirectory(Path.Combine(folder, "volumes"));

        var backup = new Backup
        {
            AppId = app.Id,
            AppSlug = app.Slug,
            AppName = app.Name,
            CatalogId = app.CatalogId,
            Kind = kind,
            Status = BackupStatus.Running,
            Folder = folderName,
            Note = note,
        };
        _db.Backups.Add(backup);
        await _db.SaveChangesAsync(ct);

        var containers = await _docker.ListContainersAsync(app.Slug, ct);
        var wasRunning = containers.Any(c => c.IsRunning);
        var stopped = false;
        try
        {
            if (stopContainers && wasRunning)
            {
                log("Stopping the containers for a consistent copy ...");
                stopped = true; // also when it fails half way: some may have stopped
                await EnsureComposeAsync(app.Slug, ["stop"], log, ct);
            }

            var manifest = await BuildManifestAsync(app, containers, stopped, ct);
            var volumes = await _docker.ListProjectVolumesAsync(app.ProjectName, ct);
            log(volumes.Count == 0 ? "The app has no volumes; only its settings are saved." : $"Copying {volumes.Count} volume(s) ...");

            foreach (var volume in volumes)
            {
                var logicalName = LogicalName(volume, app.ProjectName);
                var relative = Path.Combine("volumes", logicalName + ".tar.gz");
                var target = Path.Combine(folder, relative);

                await using (var file = File.Create(target))
                {
                    var result = await _cli.PipeOutAsync(
                        ["run", "--rm", "-v", $"{volume}:/from:ro", _options.HelperImage, "tar", "czf", "-", "-C", "/from", "."],
                        file,
                        ct);
                    if (!result.Success)
                    {
                        // tar exits with 1 when a file changed while it was read; that only matters for a running app.
                        var changedWhileRunning = result.ExitCode == 1 && !stopped && result.StdErr.Contains("changed as we read it", StringComparison.OrdinalIgnoreCase);
                        if (!changedWhileRunning)
                        {
                            throw new InvalidOperationException($"Could not copy the volume '{volume}': {result.Message}");
                        }

                        log($"Warning: files in '{volume}' changed while copying (the app was running).");
                    }
                }

                var size = new FileInfo(target).Length;
                await using (var written = File.OpenRead(target))
                {
                    var sha256 = Convert.ToHexStringLower(await SHA256.HashDataAsync(written, ct));
                    manifest.Volumes.Add(new ManifestVolume { Name = logicalName, File = relative.Replace('\\', '/'), SizeBytes = size, Sha256 = sha256 });
                }

                log($"  {logicalName}: {FormatSize(size)}");
            }

            await File.WriteAllTextAsync(Path.Combine(folder, BackupManifest.FileName), JsonSerializer.Serialize(manifest, BackupManifest.JsonOptions), ct);

            backup.Status = BackupStatus.Succeeded;
            backup.SizeBytes = manifest.Volumes.Sum(v => v.SizeBytes);
            backup.VolumeCount = manifest.Volumes.Count;
            backup.Consistent = stopped || !wasRunning;
            var tracked = await _db.InstalledApps.FirstOrDefaultAsync(a => a.Id == app.Id, ct);
            if (tracked is not null)
            {
                tracked.LastBackupAt = DateTime.UtcNow;
            }

            await _db.SaveChangesAsync(ct);
            log($"Backup {folderName} saved ({FormatSize(backup.SizeBytes)}).");
            return backup;
        }
        catch (Exception ex)
        {
            backup.Status = BackupStatus.Failed;
            backup.Error = Truncate(ex.Message, 1900);
            await _db.SaveChangesAsync(CancellationToken.None);
            TryDeleteDirectory(folder);
            throw;
        }
        finally
        {
            if (stopped)
            {
                log("Starting the containers again ...");
                var start = await _compose.RunAsync(app.Slug, ["start"], CancellationToken.None);
                if (!start.Success)
                {
                    log($"Warning: the containers could not be started again: {start.Message}");
                }
            }
        }
    }

    private async Task<BackupManifest> BuildManifestAsync(InstalledApp app, List<ContainerInfo> containers, bool consistent, CancellationToken ct)
    {
        var spec = await _files.ReadAsync(app.Slug, app.ProjectName, ct);
        var manifest = new BackupManifest
        {
            CreatedUtc = DateTime.UtcNow,
            MatOSVersion = AppVersion.Current,
            AppSlug = app.Slug,
            AppName = app.Name,
            CatalogId = app.CatalogId,
            Role = app.Role,
            ProjectName = app.ProjectName,
            UiService = app.UiService,
            UiPort = app.UiPort,
            HostPort = app.HostPort,
            UiPath = app.UiPath,
            Consistent = consistent,
            Compose = spec?.Compose ?? string.Empty,
            Env = spec?.Env ?? string.Empty,
        };

        foreach (var container in containers)
        {
            manifest.Services.Add(new ManifestService
            {
                Service = container.Service,
                Container = container.Name,
                Image = container.Image,
                ImageDigest = await _docker.GetContainerImageDigestAsync(container.Id, ct),
            });
        }

        return manifest;
    }

    // ------------------------------------------------------------------ restore

    /// <summary>
    /// Restores a backup: the compose files, the content of every volume (replacing what is there) and the containers.
    /// If the app no longer exists it is created again.
    /// </summary>
    public async Task<InstalledApp> RestoreAsync(long backupId, bool backupCurrentFirst, Action<string> log, CancellationToken ct = default)
    {
        var backup = await _db.Backups.FirstOrDefaultAsync(b => b.Id == backupId, ct)
            ?? throw new InvalidOperationException("The backup does not exist.");
        var folder = Path.Combine(_paths.BackupFolder(backup.AppSlug), backup.Folder);
        var manifestPath = Path.Combine(folder, BackupManifest.FileName);
        if (!File.Exists(manifestPath))
        {
            throw new InvalidOperationException($"The backup files are missing ({folder}).");
        }

        var manifest = JsonSerializer.Deserialize<BackupManifest>(await File.ReadAllTextAsync(manifestPath, ct), BackupManifest.JsonOptions)
            ?? throw new InvalidOperationException("The backup manifest is unreadable.");

        log("Checking the backup ...");
        foreach (var volume in manifest.Volumes)
        {
            if (await VolumeSwap.ProblemAsync(Path.Combine(folder, volume.File), volume.SizeBytes, volume.Sha256, ct) is { } problem)
            {
                throw new InvalidOperationException($"The archive of the volume '{volume.Name}' {problem}. Nothing was changed.");
            }
        }

        var app = await _db.InstalledApps.FirstOrDefaultAsync(a => a.Slug == manifest.AppSlug, ct);
        if (app is not null && backupCurrentFirst)
        {
            log("Saving the current state first ...");
            await RunBackupAsync(app, BackupKind.Manual, stopContainers: true, $"Before restoring {backup.Folder}", log, ct);
        }

        if (app is null)
        {
            log($"Re-creating the app '{manifest.AppName}' ...");
            app = await RecreateAppAsync(manifest, ct);
        }
        else
        {
            app.Lifecycle = AppLifecycle.Installing;
            app.StatusMessage = "Restoring a backup ...";
            await _db.SaveChangesAsync(ct);
        }

        var before = _files.Exists(app.Slug) ? await _files.ReadAsync(app.Slug, app.ProjectName, ct) : null;
        var marker = new RestoreMarker { Id = VolumeSwap.NewId(), Compose = before?.Compose, Env = before?.Env };
        try
        {
            // Unpacked next to the data of today, while the app still runs.
            foreach (var volume in manifest.Volumes)
            {
                var fullName = $"{app.ProjectName}_{volume.Name}";
                if (!await _docker.VolumeExistsAsync(fullName, ct))
                {
                    await _docker.CreateProjectVolumeAsync(app.ProjectName, volume.Name, ct);
                }

                log($"Unpacking {volume.Name} ({FormatSize(volume.SizeBytes)}) ...");
                marker.Volumes.Add(fullName);
                await WriteMarkerAsync(app.Slug, marker);
                await using var input = File.OpenRead(Path.Combine(folder, volume.File));
                Require(await _cli.PipeInAsync(VolumeSwap.Stage(fullName, _options.HelperImage, marker.Id), input, ct), $"Could not unpack the volume '{volume.Name}'");
            }

            if (before is not null)
            {
                log("Stopping and removing the containers (the data stays) ...");
                await EnsureComposeAsync(app.Slug, ["down", "--remove-orphans"], log, ct);
            }

            await _files.WriteAsync(new StackSpec(app.ProjectName, app.Slug, manifest.Compose, manifest.Env), ct);

            foreach (var volume in marker.Volumes)
            {
                Require(await _cli.RunAsync(VolumeSwap.Swap(volume, _options.HelperImage, marker.Id), ct: CancellationToken.None), $"Could not exchange the data of '{volume}'");
            }

            marker.Through = true;
            await WriteMarkerAsync(app.Slug, marker);
            await FinishAsync(app.Slug, marker);

            log("Starting the app ...");
            await EnsureComposeAsync(app.Slug, ["up", "-d", "--remove-orphans"], log, ct);

            app.Lifecycle = AppLifecycle.Installed;
            app.StatusMessage = null;
            await _db.SaveChangesAsync(ct);

            await _proxy.PublishAsync(app, log, ct);
            log($"Restored from backup {backup.Folder}.");
            return app;
        }
        catch (Exception ex)
        {
            // Back to what was there, unless the new data was all in its place and only the start failed.
            var back = !marker.Through && before is not null && await GoBackAsync(app, marker, log);
            app.Lifecycle = back ? AppLifecycle.Installed : AppLifecycle.Failed;
            app.StatusMessage = back ? null : Truncate("Restore failed: " + ex.Message, 900);
            await _db.SaveChangesAsync(CancellationToken.None);
            if (back)
            {
                throw new InvalidOperationException($"{ex.Message.TrimEnd('.')}. Nothing was changed: the app runs with its data from before.", ex);
            }

            throw;
        }
    }

    // ------------------------------------------------------------------ the way back

    private string MarkerPath(string slug) => Path.Combine(_paths.BackupFolder(slug), RestoreMarker.FileName);

    private async Task WriteMarkerAsync(string slug, RestoreMarker marker)
    {
        // Whole or not at all: it is read after a crash.
        var path = MarkerPath(slug);
        await File.WriteAllTextAsync(path + ".new", JsonSerializer.Serialize(marker), CancellationToken.None);
        File.Move(path + ".new", path, overwrite: true);
    }

    private static void Require(CliResult result, string what)
    {
        if (!result.Success)
        {
            throw new InvalidOperationException($"{what}: {result.Message}");
        }
    }

    private async Task FinishAsync(string slug, RestoreMarker marker)
    {
        var all = true;
        foreach (var volume in marker.Volumes)
        {
            all &= (await _cli.RunAsync(VolumeSwap.Finish(volume, _options.HelperImage, marker.Id), ct: CancellationToken.None)).Success;
        }

        if (all)
        {
            File.Delete(MarkerPath(slug));
        }
    }

    /// <summary>Puts the data and the files from before the restore back and starts the app. False when that did not work: the marker stays for the next start.</summary>
    private async Task<bool> GoBackAsync(InstalledApp app, RestoreMarker marker, Action<string> log)
    {
        try
        {
            log("Putting the data from before back ...");
            await _compose.RunAsync(app.Slug, ["stop"], CancellationToken.None);
            foreach (var volume in marker.Volumes)
            {
                Require(await _cli.RunAsync(VolumeSwap.Undo(volume, _options.HelperImage, marker.Id), ct: CancellationToken.None), $"Could not put '{volume}' back");
            }

            if (marker.Compose is not null)
            {
                await _files.WriteAsync(new StackSpec(app.ProjectName, app.Slug, marker.Compose, marker.Env ?? string.Empty), CancellationToken.None);
                await EnsureComposeAsync(app.Slug, ["up", "-d", "--remove-orphans"], log, CancellationToken.None);
            }

            File.Delete(MarkerPath(app.Slug));
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "The restore of {App} could not be taken back yet.", app.Slug);
            log("Could not put the data back: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// What a MatOS that was stopped in the middle left: a backup that still says it runs failed (its app is started again), a restore goes back or is finished.
    /// At the start, before any job runs.
    /// </summary>
    public async Task SettleInterruptedAsync(CancellationToken ct = default)
    {
        foreach (var backup in await _db.Backups.Where(b => b.Status == BackupStatus.Running).ToListAsync(ct))
        {
            backup.Status = BackupStatus.Failed;
            backup.Error = "Interrupted: MatOS was stopped while this backup ran.";
            await _db.SaveChangesAsync(ct);
            TryDeleteDirectory(FolderOf(backup));
            if (_files.Exists(backup.AppSlug))
            {
                var start = await _compose.RunAsync(backup.AppSlug, ["start"], ct);
                _logger.LogInformation("Started {App} again after an interrupted backup: {Result}", backup.AppSlug, start.Success ? "ok" : start.Message);
            }
        }

        foreach (var app in await _db.InstalledApps.ToListAsync(ct))
        {
            var path = MarkerPath(app.Slug);
            if (!File.Exists(path) || JsonSerializer.Deserialize<RestoreMarker>(await File.ReadAllTextAsync(path, ct)) is not { } marker)
            {
                continue;
            }

            if (marker.Through)
            {
                await FinishAsync(app.Slug, marker);
            }
            else if (await GoBackAsync(app, marker, line => _logger.LogInformation("Restore of {App}: {Line}", app.Slug, line)) && marker.Compose is not null)
            {
                app.Lifecycle = AppLifecycle.Installed;
                app.StatusMessage = null;
                await _db.SaveChangesAsync(ct);
            }
        }
    }

    private async Task<InstalledApp> RecreateAppAsync(BackupManifest manifest, CancellationToken ct)
    {
        var catalog = _catalog.Get(manifest.CatalogId);
        var variables = EnvFileParser.Parse(manifest.Env)
            .Where(kv => !EnvFileParser.IsBuiltIn(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var app = new InstalledApp
        {
            Slug = manifest.AppSlug,
            CatalogId = manifest.CatalogId,
            Name = manifest.AppName,
            Role = manifest.Role,
            ProjectName = manifest.ProjectName,
            UiService = manifest.UiService,
            UiPort = manifest.UiPort,
            HostPort = manifest.HostPort,
            UiPath = manifest.UiPath,
            Lifecycle = AppLifecycle.Installing,
            SourceId = catalog?.SourceId,
            SourceName = catalog?.SourceName,
            VariablesJson = catalog is null
                ? JsonSerializer.Serialize(variables)
                : AppVariables.Serialize(catalog, variables, _protector),
            CredentialsJson = catalog is null
                ? null
                : AppCredentials.Serialize(AppCredentials.Build(catalog, variables), _protector),
        };
        _db.InstalledApps.Add(app);
        await _db.SaveChangesAsync(ct);
        return app;
    }

    // ------------------------------------------------------------------ housekeeping

    /// <summary>Deletes a backup (database row and files).</summary>
    public async Task DeleteAsync(long backupId, CancellationToken ct = default)
    {
        var backup = await _db.Backups.FirstOrDefaultAsync(b => b.Id == backupId, ct);
        if (backup is null)
        {
            return;
        }

        TryDeleteDirectory(Path.Combine(_paths.BackupFolder(backup.AppSlug), backup.Folder));
        _db.Backups.Remove(backup);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>When the newest backup that succeeded was made (any app), or <c>null</c> when there is none: the backup widget of the home screen.</summary>
    public async Task<DateTime?> LastSucceededAtAsync(CancellationToken ct = default)
        => await _db.Backups.Where(b => b.Status == BackupStatus.Succeeded)
            .OrderByDescending(b => b.CreateDate)
            .Select(b => (DateTime?)b.CreateDate)
            .FirstOrDefaultAsync(ct);

    /// <summary>Keeps the newest <paramref name="keep"/> scheduled backups of an app and deletes the older ones.</summary>
    public async Task ApplyRetentionAsync(string slug, int keep, Action<string> log, CancellationToken ct = default)
    {
        var old = await _db.Backups
            .Where(b => b.AppSlug == slug && b.Kind == BackupKind.Scheduled && b.Status == BackupStatus.Succeeded)
            .OrderByDescending(b => b.CreateDate)
            .Skip(Math.Max(1, keep))
            .ToListAsync(ct);
        foreach (var backup in old)
        {
            await DeleteAsync(backup.Id, ct);
            log($"Removed old backup {backup.Folder} (keeping the newest {keep}).");
        }
    }

    /// <summary>The folder of a backup on disk.</summary>
    public string FolderOf(Backup backup) => Path.Combine(_paths.BackupFolder(backup.AppSlug), backup.Folder);

    // ------------------------------------------------------------------ helpers

    private async Task EnsureComposeAsync(string slug, string[] subcommand, Action<string> log, CancellationToken ct)
    {
        var exit = await _compose.StreamAsync(slug, subcommand, log, ct);
        if (exit != 0)
        {
            throw new InvalidOperationException($"'docker compose {string.Join(' ', subcommand)}' failed (exit code {exit}).");
        }
    }

    internal static string LogicalName(string volume, string project)
    {
        var prefix = project + "_";
        return volume.StartsWith(prefix, StringComparison.Ordinal) ? volume[prefix.Length..] : volume;
    }

    public static string FormatSize(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var size = (double)bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }

        return unit == 0 ? $"{bytes} B" : $"{size:0.#} {units[unit]}";
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];

    private void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete {Path}.", path);
        }
    }
}
