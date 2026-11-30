using System.Text.Json;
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

namespace MatOS.Core.Builder;

/// <summary>What a request of a page came to: the job it queued, or why not.</summary>
public sealed record BuilderOutcome(long? JobId, string? Error)
{
    public static BuilderOutcome Refused(string error) => new(null, error);
}

/// <summary>
/// The App Builder (docs/ARCHITECTURE.md "The App Builder"): the apps it wrote, their versions, and the work on them. A page asks for something here; the work runs as a
/// job: writing and building a version in the builder's lane (<see cref="RunBuildAsync"/>), what deploys an app (install, update, remove) in the main lane through
/// <see cref="AppService"/> like any app.
/// </summary>
public sealed class BuilderService
{
    private readonly MatOSDbContext _db;
    private readonly JobService _jobs;
    private readonly AppService _apps;
    private readonly MatDockClient _matdock;
    private readonly ComposeFiles _files;
    private readonly CatalogService _catalog;
    private readonly AppPaths _paths;
    private readonly BuilderAi _ai;
    private readonly BuilderToolkit _toolkit;
    private readonly DockerCli _cli;
    private readonly DockerService _docker;
    private readonly string? _subnets;

    public BuilderService(MatOSDbContext db, JobService jobs, AppService apps, MatDockClient matdock, ComposeFiles files, CatalogService catalog, AppPaths paths, BuilderAi ai,
        BuilderToolkit toolkit, DockerCli cli, DockerService docker, Microsoft.Extensions.Options.IOptions<MatOSOptions> options)
    {
        _db = db;
        _jobs = jobs;
        _apps = apps;
        _matdock = matdock;
        _files = files;
        _catalog = catalog;
        _paths = paths;
        _ai = ai;
        _toolkit = toolkit;
        _cli = cli;
        _docker = docker;
        _subnets = options.Value.BuilderSubnets;
    }

    public Task<List<BuiltApp>> ListAsync(CancellationToken ct = default)
        => _db.BuiltApps.AsNoTracking().Include(a => a.Versions).OrderByDescending(a => a.UpdateDate).ToListAsync(ct);

    public Task<BuiltApp?> GetAsync(long id, CancellationToken ct = default)
        => _db.BuiltApps.AsNoTracking().Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == id, ct);

    /// <summary>Why the builder cannot work now (MatDock without volumes), or null. The AI is asked for when a version is written.</summary>
    public async Task<string?> ProblemAsync(CancellationToken ct = default)
    {
        try
        {
            return await _matdock.GetStatusAsync(ct) is { ApiVersion: >= MatDockClient.VolumesApiVersion }
                ? null
                : "The App Builder keeps the source of every app in a volume of MatDock, and this MatDock has no volumes yet. Update MatDock (Settings, Updates), then come back.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            return "MatDock does not answer, and the App Builder keeps the source of every app in a volume of MatDock. Look at MatDock (System), then come back.";
        }
    }

    /// <summary>Whether an app may be asked for something now: no version of it is being written or built.</summary>
    public static bool Busy(BuiltApp app) => app.Versions.Any(v => v.State is BuildState.Queued or BuildState.Writing or BuildState.Building);

    // ------------------------------------------------------------------ the requests of the pages

    /// <summary>Records a new app, makes the volume of its source and queues its first version.</summary>
    public async Task<(BuiltApp? App, long? JobId, Dictionary<string, string> Errors)> CreateAsync(NewAppRequest request, CancellationToken ct = default)
    {
        var errors = BuilderRules.CheckNew(request);
        if (errors.Count > 0)
        {
            return (null, null, errors);
        }

        if (await ProblemAsync(ct) is { } problem)
        {
            errors[string.Empty] = problem;
            return (null, null, errors);
        }

        var slug = await UniqueSlugAsync(BuilderRules.SlugFrom(request.Name, request.Description), ct);
        var volume = BuilderRules.VolumeName(_files.ProjectName(slug));
        var name = request.Name?.Trim() ?? string.Empty;
        try
        {
            if (await _matdock.GetVolumeAsync(volume, size: false, ct) is null)
            {
                await _matdock.CreateVolumeAsync(new JsonObject
                {
                    ["name"] = volume,
                    ["kind"] = "local",
                    ["description"] = $"The source of {(name.Length > 0 ? name : slug)} (App Builder)",
                }, ct);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            errors[string.Empty] = "MatDock did not make the volume of the source: " + ex.Message;
            return (null, null, errors);
        }

        var app = new BuiltApp
        {
            Slug = slug,
            Name = name.Length > 0 ? name : slug,
            Description = request.Description!.Trim(),
            Stack = request.Stack!,
            UseMatUi = request.Switches.MatUi,
            UseIdentity = request.Switches.Identity,
            UseAi = request.Switches.Ai,
            UseMail = request.Switches.Mail,
            UseNotify = request.Switches.Notify,
            UsePlatform = request.Switches.Platform,
            SourceVolume = volume,
        };
        app.Versions.Add(new BuiltVersion { Number = 1, Prompt = app.Description });
        _db.BuiltApps.Add(app);
        await _db.SaveChangesAsync(ct);

        var jobId = await QueueBuildAsync(app, 1, $"Write and build {app.Name}", ct);
        return (app, jobId, errors);
    }

    /// <summary>Queues a new version of an app: what the person asks to change, on the version the app is on.</summary>
    public async Task<BuilderOutcome> PromptAsync(long id, string? prompt, CancellationToken ct = default)
    {
        if (BuilderRules.CheckPrompt(prompt) is { } problem)
        {
            return BuilderOutcome.Refused(problem);
        }

        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (Busy(app))
        {
            return BuilderOutcome.Refused("A version of this app is being written or built: wait until it is done.");
        }

        var basedOn = app.Versions.FirstOrDefault(v => v.Number == app.CurrentVersion && v.State == BuildState.Built);
        var number = app.Versions.Count == 0 ? 1 : app.Versions.Max(v => v.Number) + 1;
        app.Versions.Add(new BuiltVersion { Number = number, Prompt = prompt!.Trim(), BasedOn = basedOn?.Number });
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(await QueueBuildAsync(app, number, $"Write and build version {number} of {app.Name}", ct), null);
    }

    /// <summary>Takes an earlier version back (undo): its image, or a build of its source, becomes the version of the app.</summary>
    public async Task<BuilderOutcome> UseVersionAsync(long id, int number, CancellationToken ct = default)
    {
        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == id, ct);
        var version = app?.Versions.FirstOrDefault(v => v.Number == number);
        if (app is null || version is null)
        {
            return BuilderOutcome.Refused("That version does not exist.");
        }

        if (version.State != BuildState.Built)
        {
            return BuilderOutcome.Refused("Only a version that was built can be used.");
        }

        if (Busy(app))
        {
            return BuilderOutcome.Refused("A version of this app is being written or built: wait until it is done.");
        }

        if (app.CurrentVersion == number)
        {
            return BuilderOutcome.Refused($"{app.Name} is on version {number} already.");
        }

        var jobId = await _jobs.EnqueueAsync(JobKind.Build, $"Use version {number} of {app.Name}", null, BuilderJobs.Use(app.Id, number), ct, JobLane.Builder);
        version.JobId = jobId;
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(jobId, null);
    }

    /// <summary>Installs the version the app is on, like an app of the store (the person saw what will be installed on the page Review).</summary>
    public async Task<BuilderOutcome> InstallAsync(long id, CancellationToken ct = default)
    {
        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (app.InstalledAppId is { } installed && await _db.InstalledApps.AnyAsync(a => a.Id == installed, ct))
        {
            return BuilderOutcome.Refused($"{app.Name} is installed already.");
        }

        if (!app.Versions.Any(v => v.Number == app.CurrentVersion && v.State == BuildState.Built))
        {
            return BuilderOutcome.Refused("There is no version that was built yet.");
        }

        WriteEntry(app);
        var result = await _apps.PrepareInstallAsync(new InstallRequest(BuiltEntry.CatalogId(app.Slug), app.Slug, app.Name, new Dictionary<string, string?>()), ct);
        if (!result.Succeeded)
        {
            return BuilderOutcome.Refused(string.Join(" ", result.Errors));
        }

        var installedApp = result.App!;
        app.InstalledAppId = installedApp.Id;
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Install, $"Install {installedApp.Name}", installedApp, AppJobs.Install(installedApp.Id), ct), null);
    }

    /// <summary>Backs up the app: the installed app with its data and its source (a bundle), or the volume of its source alone before an install.</summary>
    public async Task<BuilderOutcome> BackupAsync(long id, CancellationToken ct = default)
    {
        var app = await _db.BuiltApps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (await InstalledOfAsync(app, ct) is { } installed)
        {
            return new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Backup, $"Back up {installed.Name}", installed,
                AppJobs.Backup(installed.Id, BackupKind.Manual, stopContainers: false, "App Builder"), ct), null);
        }

        return new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Backup, $"Back up the source of {app.Name}", null, BuilderJobs.BackupSource(app.Id), ct), null);
    }

    /// <summary>Removes the app for good: the installed app with its data, the volume of its source, its entry and its images.</summary>
    public async Task<BuilderOutcome> RemoveAsync(long id, CancellationToken ct = default)
    {
        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (Busy(app))
        {
            return BuilderOutcome.Refused("A version of this app is being written or built: wait until it is done.");
        }

        var installed = await InstalledOfAsync(app, ct);
        return new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Uninstall, $"Remove {app.Name} from the App Builder", installed, BuilderJobs.Remove(app.Id), ct), null);
    }

    /// <summary>The ids of the installed apps that are apps of the builder.</summary>
    public async Task<HashSet<long>> InstalledIdsAsync(CancellationToken ct = default)
    {
        var ids = await _db.BuiltApps.Where(a => a.InstalledAppId != null).Select(a => a.InstalledAppId!.Value).ToListAsync(ct);
        return (await _db.InstalledApps.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct)).ToHashSet();
    }

    /// <summary>The installed app a built app runs as, or null.</summary>
    public async Task<InstalledApp?> InstalledOfAsync(BuiltApp app, CancellationToken ct = default)
        => app.InstalledAppId is { } id ? await _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id, ct) : null;

    /// <summary>The source of a version, read from the zip in the app's volume.</summary>
    public async Task<Dictionary<string, string>> ReadTreeAsync(BuiltApp app, int number, CancellationToken ct = default)
    {
        using var download = await _matdock.DownloadFileAsync(app.SourceVolume, ZipPath(number), ct);
        using var memory = new MemoryStream();
        await download.Body.CopyToAsync(memory, ct);
        return SourceArchive.Read(memory.ToArray());
    }

    /// <summary>The catalog entry of the version the app is on (what the page Review shows), or null before one was built.</summary>
    public string? RenderEntry(BuiltApp app)
        => BuilderManifest.FromJson(app.ManifestJson) is { } manifest && app.CurrentVersion > 0
            ? BuiltEntry.Render(new BuiltEntryInput(app.Slug, manifest, app.Switches, BuiltEntry.ImageOf(app.Slug, app.CurrentVersion), app.SourceVolume, app.CurrentVersion,
                BuiltEntry.SubnetFor(_subnets, app.Id)))
            : null;

    public static string ZipPath(int number) => $"versions/{number}.zip";

    public const string HistoryFile = "builder.json";

    // ------------------------------------------------------------------ the work of the jobs

    /// <summary>
    /// Writes and builds one version (the job in the builder's lane): the AI writes the files, MatOS checks them and builds the image; problems and a failed build go
    /// back to the AI (<see cref="BuilderRules.MaxFixes"/> times). The source is kept as a zip in the app's volume; an installed app is then updated to it.
    /// </summary>
    public async Task RunBuildAsync(long builtAppId, int number, Action<string> log, CancellationToken ct)
    {
        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == builtAppId, ct)
            ?? throw new InvalidOperationException("The app does not exist (any more).");
        var version = app.Versions.First(v => v.Number == number);
        try
        {
            version.State = BuildState.Writing;
            await _db.SaveChangesAsync(ct);

            var before = version.BasedOn is { } basedOn ? await ReadTreeAsync(app, basedOn, ct) : new Dictionary<string, string>(StringComparer.Ordinal);
            var previous = version.BasedOn is { } b ? BuilderManifest.FromJson(app.Versions.First(v => v.Number == b).ManifestJson) : null;
            var stack = previous?.Stack is { Length: > 0 } kept ? kept : app.Stack;
            var task = previous is null ? BuilderTask.New : BuilderTask.Change;
            var input = new InstructionInput(task, app.Slug, stack, app.Switches, _toolkit.Version, _toolkit.Icons);
            var messages = new List<ChatMessage>
            {
                new("system", BuilderInstructions.Compose(input)),
                new("user", previous is null ? BuilderPrompts.New(version.Prompt, app.Name == app.Slug ? string.Empty : app.Name, app.Switches)
                                             : BuilderPrompts.Change(previous, before, version.Prompt, app.Switches)),
            };

            if (!_toolkit.Available && app.UseMatUi)
            {
                throw new InvalidOperationException("The files of MatUi are missing in MatOS, and the look of this app is MatUi.");
            }

            var current = before;
            var manifest = previous;
            string? summary = null;
            var fixes = 0;
            while (true)
            {
                log(fixes == 0 ? "The AI writes the app ..." : $"The AI fixes it (attempt {fixes} of {BuilderRules.MaxFixes}) ...");
                var answer = await _ai.ChatAsync(messages, log, chars => log($"… {chars / 1000} KB written"), ct);
                version.Tokens += answer.Tokens;
                if (answer.FinishReason == "length")
                {
                    log("Warning: the answer was cut off at the longest answer the model allows.");
                }

                var parsed = BuilderOutput.Parse(answer.Text);
                foreach (var note in parsed.Problems)
                {
                    log("Note: " + note);
                }

                var problems = new List<string>();
                var tree = BuilderChecks.Apply(current, parsed, problems);
                manifest = parsed.Manifest ?? manifest;
                if (summary is null && parsed.Manifest?.Summary is { Length: > 0 } said)
                {
                    summary = said;
                }

                if (manifest is null)
                {
                    problems.Add("The answer has no manifest (<<<MANIFEST ... MANIFEST>>>).");
                }
                else if (manifest.Stack.Length == 0)
                {
                    manifest.Stack = stack != BuilderStacks.Auto ? stack : BuilderRules.StackOf(tree);
                }

                if (!parsed.HasWork && current.Count == 0)
                {
                    problems.Add("The answer has no files.");
                }

                log($"{parsed.Files.Count} file(s) written, {parsed.Deletes.Count} removed; the source has {tree.Count} file(s).");
                problems.AddRange(BuilderChecks.Check(tree));
                string? buildOutput = null;
                if (problems.Count == 0)
                {
                    version.State = BuildState.Building;
                    await _db.SaveChangesAsync(ct);
                    var (built, output) = await BuildImageAsync(app, number, tree, log, ct);
                    if (built)
                    {
                        await FinishAsync(app, version, before, tree, manifest!, summary, log, ct);
                        return;
                    }

                    buildOutput = output;
                }
                else
                {
                    foreach (var problem in problems)
                    {
                        log("Refused: " + problem);
                    }
                }

                if (++fixes > BuilderRules.MaxFixes)
                {
                    throw new InvalidOperationException(problems.Count > 0
                        ? "The source the AI wrote was refused: " + problems[0]
                        : "The image could not be built. The log of the job has the errors of docker build.");
                }

                current = tree;
                version.State = BuildState.Writing;
                await _db.SaveChangesAsync(ct);
                var fixInput = input with { Task = BuilderTask.Fix, Stack = manifest?.Stack is { Length: > 0 } s ? s : stack };
                messages = [new("system", BuilderInstructions.Compose(fixInput)), new("user", BuilderPrompts.Fix(manifest, tree, problems, buildOutput, version.Prompt))];
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            version.State = BuildState.Failed;
            version.Error = Truncate(ex.Message, 1900);
            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>Takes an earlier version back: its image (built again from its zip when it is gone), its entry, and an update of the installed app.</summary>
    public async Task RunUseAsync(long builtAppId, int number, Action<string> log, CancellationToken ct)
    {
        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == builtAppId, ct)
            ?? throw new InvalidOperationException("The app does not exist (any more).");
        var version = app.Versions.First(v => v.Number == number);
        var tree = await ReadTreeAsync(app, number, ct);
        var image = BuiltEntry.ImageOf(app.Slug, number);
        if (await _docker.GetImageIdAsync(image, ct) is null)
        {
            log($"The image of version {number} is gone: it is built again from its source.");
            var (built, _) = await BuildImageAsync(app, number, tree, log, ct);
            if (!built)
            {
                throw new InvalidOperationException($"Version {number} could not be built again. The log has the errors of docker build.");
            }
        }

        app.CurrentVersion = number;
        app.ManifestJson = version.ManifestJson;
        app.IconSvg = tree.GetValueOrDefault(BuilderChecks.Icon) is { } icon && SvgIcon.Problem(icon) is null ? icon : app.IconSvg;
        await _db.SaveChangesAsync(ct);
        WriteEntry(app);
        await WriteHistoryAsync(app, ct);
        log($"{app.Name} is on version {number} now.");
        await QueueUpdateAsync(app, log, ct);
    }

    /// <summary>The source of an app that is not installed, backed up alone (a volume backup of MatDock).</summary>
    public async Task RunBackupSourceAsync(long builtAppId, Action<string> log, CancellationToken ct)
    {
        var app = await _db.BuiltApps.AsNoTracking().FirstOrDefaultAsync(a => a.Id == builtAppId, ct)
            ?? throw new InvalidOperationException("The app does not exist (any more).");
        if (await _matdock.GetStatusAsync(ct) is not { ApiVersion: >= MatDockClient.PlansApiVersion })
        {
            throw new InvalidOperationException("This MatDock cannot back up a volume alone: install the app, then back it up with its data.");
        }

        log($"Backing up the volume {app.SourceVolume} ...");
        await _matdock.WaitOperationAsync(await _matdock.StartVolumeBackupAsync(app.SourceVolume, "App Builder", ct), log, ct);
        log("The source and its versions are backed up (Backups, the history).");
    }

    /// <summary>Removes the app: the installed app and its data, the volume of the source, the entry, the images, and the app of the builder.</summary>
    public async Task RunRemoveAsync(long builtAppId, Action<string> log, CancellationToken ct)
    {
        var app = await _db.BuiltApps.Include(a => a.Versions).FirstOrDefaultAsync(a => a.Id == builtAppId, ct)
            ?? throw new InvalidOperationException("The app does not exist (any more).");
        if (await InstalledOfAsync(app, ct) is { } installed)
        {
            log($"Uninstalling {installed.Name} with its data ...");
            await _apps.RunUninstallAsync(installed.Id, deleteData: true, backupFirst: false, log, ct);
        }

        try
        {
            await _matdock.DeleteVolumeAsync(app.SourceVolume, ct);
            log($"The volume of the source ({app.SourceVolume}) is removed.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            if (!ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
            {
                log($"Warning: MatDock did not remove the volume {app.SourceVolume}: {ex.Message}");
            }
        }

        var entry = EntryPath(app.Slug);
        if (File.Exists(entry))
        {
            File.Delete(entry);
            _catalog.Reload();
        }

        foreach (var image in app.Versions.Select(v => v.Image).OfType<string>().Distinct())
        {
            var removed = await _cli.RunAsync(["image", "rm", image], ct: ct);
            if (removed.Success)
            {
                log($"The image {image} is removed.");
            }
        }

        _db.BuiltApps.Remove(app);
        await _db.SaveChangesAsync(ct);
        log($"{app.Name} is removed from the App Builder.");
    }

    // ------------------------------------------------------------------ helpers

    private async Task FinishAsync(BuiltApp app, BuiltVersion version, IReadOnlyDictionary<string, string> before, Dictionary<string, string> tree, BuilderManifest manifest,
        string? summary, Action<string> log, CancellationToken ct)
    {
        var zip = SourceArchive.Write(tree);
        try
        {
            await _matdock.MakeFolderAsync(app.SourceVolume, "versions", ct);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 409", StringComparison.Ordinal))
        {
            // The folder is there already.
        }

        await _matdock.UploadFileAsync(app.SourceVolume, ZipPath(version.Number), new MemoryStream(zip), zip.Length, overwrite: true, ct);
        log($"The source of version {version.Number} is kept in the volume {app.SourceVolume} ({zip.Length / 1024} KB).");

        manifest.Summary = summary ?? manifest.Summary;
        version.State = BuildState.Built;
        version.Image = BuiltEntry.ImageOf(app.Slug, version.Number);
        version.ManifestJson = manifest.ToJson();
        version.Summary = Truncate(manifest.Summary, 1900);
        version.FileCount = tree.Count;
        version.ChangedCount = TextDiff.Compare(before, tree).Count;
        version.Error = null;

        app.CurrentVersion = version.Number;
        app.ManifestJson = version.ManifestJson;
        app.IconSvg = tree[BuilderChecks.Icon];
        if (app.Name == app.Slug && manifest.Name.Length > 0)
        {
            app.Name = manifest.Name;
        }

        await _db.SaveChangesAsync(ct);
        WriteEntry(app);
        await WriteHistoryAsync(app, ct);
        log($"Version {version.Number} of {app.Name} is built.");
        await QueueUpdateAsync(app, log, ct);
    }

    /// <summary>An installed app is updated to the version the builder app is on, by a job in the main lane (it deploys).</summary>
    private async Task QueueUpdateAsync(BuiltApp app, Action<string> log, CancellationToken ct)
    {
        if (await InstalledOfAsync(app, ct) is not { Lifecycle: AppLifecycle.Installed } installed)
        {
            return;
        }

        var jobId = await _jobs.EnqueueAsync(JobKind.Update, $"Update {installed.Name} to version {app.CurrentVersion}", installed, AppJobs.Update(installed.Id, backupFirst: false), ct);
        log($"{installed.Name} is updated to version {app.CurrentVersion} by job {jobId}.");
    }

    /// <summary>Writes the files into a folder of their own (with MatUi's files when the look is MatUi) and runs <c>docker build</c>; the folder goes afterwards.</summary>
    private async Task<(bool Built, string Output)> BuildImageAsync(BuiltApp app, int number, IReadOnlyDictionary<string, string> tree, Action<string> log, CancellationToken ct)
    {
        var folder = Path.Combine(_paths.BuilderPath, "work", $"{app.Slug}-{number}-{Guid.NewGuid():N}");
        var output = new LinkedList<string>();
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var (path, content) in tree)
            {
                var target = BuilderRules.PathIn(folder, path) ?? throw new InvalidOperationException($"The path {path} leads out of the source.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                await File.WriteAllTextAsync(target, content, ct);
            }

            if (app.UseMatUi)
            {
                _toolkit.CopyTo(Path.Combine(folder, BuilderChecks.MatUiFolder));
            }

            var image = BuiltEntry.ImageOf(app.Slug, number);
            log($"Building the image {image} ...");
            var exit = await _cli.StreamAsync(
                ["build", "--progress=plain", "--tag", image, "--label", "matos.builder=" + app.Slug, "--label", "matos.builder.version=" + number, folder],
                line =>
                {
                    log(line);
                    output.AddLast(line);
                    if (output.Count > 400)
                    {
                        output.RemoveFirst();
                    }
                },
                ct: ct);
            if (exit != 0)
            {
                log($"docker build ended with {exit}.");
            }

            return (exit == 0, string.Join('\n', output));
        }
        finally
        {
            try
            {
                if (Directory.Exists(folder))
                {
                    Directory.Delete(folder, recursive: true);
                }
            }
            catch (IOException)
            {
                // Left for the next build to overwrite: it has a folder of its own anyway.
            }
        }
    }

    /// <summary>The entry of the app (its version, its manifest, the switches) written into the builder's folder of the catalog, which is read again.</summary>
    private void WriteEntry(BuiltApp app)
    {
        if (RenderEntry(app) is not { } yaml)
        {
            return;
        }

        Directory.CreateDirectory(_paths.BuilderCatalogPath);
        File.WriteAllText(EntryPath(app.Slug), yaml.Replace("\r\n", "\n", StringComparison.Ordinal));
        _catalog.Reload();
    }

    private string EntryPath(string slug) => Path.Combine(_paths.BuilderCatalogPath, BuiltEntry.CatalogId(slug) + ".yml");

    /// <summary><c>builder.json</c> in the volume: the app, its switches and every version with its prompt (so the volume says what it holds, also restored elsewhere).</summary>
    private async Task WriteHistoryAsync(BuiltApp app, CancellationToken ct)
    {
        var history = new
        {
            app = app.Slug,
            name = app.Name,
            description = app.Description,
            stack = app.Stack,
            switches = app.Switches,
            currentVersion = app.CurrentVersion,
            instructions = BuilderInstructions.Version,
            versions = app.Versions.OrderBy(v => v.Number).Select(v => new
            {
                number = v.Number,
                prompt = v.Prompt,
                basedOn = v.BasedOn,
                state = v.State.ToString().ToLowerInvariant(),
                summary = v.Summary,
                image = v.Image,
                files = v.FileCount,
                createdAt = v.CreateDate,
            }),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(history, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
        try
        {
            await _matdock.UploadFileAsync(app.SourceVolume, HistoryFile, new MemoryStream(bytes), bytes.Length, overwrite: true, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            // The zips are what matters; the history is written again with the next version.
        }
    }

    private async Task<long> QueueBuildAsync(BuiltApp app, int number, string title, CancellationToken ct)
    {
        var jobId = await _jobs.EnqueueAsync(JobKind.Build, title, null, BuilderJobs.Build(app.Id, number), ct, JobLane.Builder);
        var version = app.Versions.First(v => v.Number == number);
        version.JobId = jobId;
        await _db.SaveChangesAsync(ct);
        return jobId;
    }

    private async Task<string> UniqueSlugAsync(string wanted, CancellationToken ct)
    {
        var taken = (await _db.BuiltApps.IgnoreQueryFilters().Select(a => a.Slug).ToListAsync(ct))
            .Concat(await _db.InstalledApps.Select(a => a.Slug).ToListAsync(ct))
            .ToHashSet(StringComparer.Ordinal);
        var slug = wanted;
        for (var n = 2; taken.Contains(slug); n++)
        {
            slug = $"{wanted}-{n}";
        }

        return slug;
    }

    private static string Truncate(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>The work of the App Builder's jobs (<see cref="BuilderService"/>).</summary>
public static class BuilderJobs
{
    public static Func<JobContext, Task> Build(long builtAppId, int number)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunBuildAsync(builtAppId, number, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> Use(long builtAppId, int number)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunUseAsync(builtAppId, number, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> BackupSource(long builtAppId)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunBackupSourceAsync(builtAppId, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> Remove(long builtAppId)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunRemoveAsync(builtAppId, ctx.Log, ctx.Cancellation);
}
