using System.Globalization;
using System.Text.Json;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Builder;

/// <summary>The work of the jobs of the App Builder: a version written, built and tried; an answer written; a version taken back; the source backed up; an app removed.</summary>
public sealed partial class BuilderService
{
    /// <summary>
    /// Writes, builds and tries one version (the job in the builder's lane): the AI writes the files (live on the page), MatOS checks them, builds the image and starts it
    /// once (<see cref="BuilderSmoke"/>); what is refused, a failed build and a failed start go back to the AI (<see cref="BuilderRules.MaxFixes"/> times). The source is
    /// kept as a zip in the app's volume; an installed app is then updated to it (unless it waits for the person). Stop ends it.
    /// </summary>
    public async Task RunBuildAsync(long builtAppId, int number, long jobId, Action<string> log, CancellationToken ct)
    {
        var app = await TrackedAsync(builtAppId, ct) ?? throw new InvalidOperationException("The app does not exist (any more).");
        var version = app.Versions.First(v => v.Number == number);
        var live = _live.Start(app.Id, number, null, ct);
        var work = live.Token;
        var checks = new List<BuildCheck>();
        try
        {
            version.State = BuildState.Writing;
            version.JobId = jobId;
            await _db.SaveChangesAsync(work);

            var switches = SwitchesOf(app, version);
            var before = version.BasedOn is { } basedOn ? await ReadTreeAsync(app, basedOn, work) : new Dictionary<string, string>(StringComparer.Ordinal);
            var previous = version.BasedOn is { } b ? BuilderManifest.FromJson(app.Versions.First(v => v.Number == b).ManifestJson) : null;
            var stack = previous?.Stack is { Length: > 0 } kept ? kept : app.Stack;
            var fromLog = version.Context?.Contains(LogMarker, StringComparison.Ordinal) == true;
            var task = previous is null ? BuilderTask.New : fromLog ? BuilderTask.Log : BuilderTask.Change;
            var input = new InstructionInput(task, app.Slug, stack, switches, _toolkit.Version, _toolkit.Icons);
            var history = BuilderConversation.History(app.Versions, app.Messages, beforeVersion: number);
            var messages = new List<ChatMessage>
            {
                new("system", BuilderInstructions.Compose(input)),
                new("user", previous is null ? BuilderPrompts.New(version.Prompt, app.Name == app.Slug ? string.Empty : app.Name, switches, version.Context)
                                             : BuilderPrompts.Change(previous, before, version.Prompt, switches, history, version.Context)),
            };

            if (!_toolkit.Available && switches.MatUi)
            {
                throw new InvalidOperationException("The files of MatUi are missing in MatOS, and the look of this app is MatUi.");
            }

            var current = before;
            var manifest = previous;
            string? summary = null;
            var fixes = 0;
            while (true)
            {
                live.NewAttempt(fixes);
                live.Phase = fixes == 0 ? "Writing" : $"Fixing ({fixes} of {BuilderRules.MaxFixes})";
                log(fixes == 0 ? "The AI writes the app ..." : $"The AI fixes it (attempt {fixes} of {BuilderRules.MaxFixes}) ...");
                var reported = 0;
                var answer = await _ai.ChatAsync(messages, log, delta =>
                {
                    live.Append(delta);
                    if (live.Length - reported >= 8000)
                    {
                        reported = live.Length;
                        log($"… {reported / 1000} KB written");
                    }
                }, app.Model, work);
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

                // The person may have changed the app meanwhile (its icon, its settings): read it again.
                await _db.Entry(app).ReloadAsync(work);

                // The person's icon stays, whatever the AI drew.
                if (app.IconLocked && app.IconSvg is { } icon)
                {
                    tree[BuilderChecks.Icon] = icon;
                }

                log($"{parsed.Files.Count} file(s) written, {parsed.Deletes.Count} removed; the source has {tree.Count} file(s).");
                _logger.LogInformation("The AI wrote version {Version} of {App}: {Written} file(s) written, {Removed} removed, {Files} in all", number, app.Slug,
                    parsed.Files.Count, parsed.Deletes.Count, tree.Count);
                problems.AddRange(BuilderChecks.Check(tree));
                checks = [new BuildCheck("The source", problems.Count == 0 ? BuildCheck.Ok : BuildCheck.Failed, problems.Count == 0 ? $"{tree.Count} files, checked." : problems[0])];
                string? buildOutput = null;
                string? startLog = null;
                if (problems.Count == 0)
                {
                    version.State = BuildState.Building;
                    live.Phase = "Building";
                    await _db.SaveChangesAsync(work);
                    var (built, output) = await BuildImageAsync(app, number, tree, switches, log, work);
                    if (built)
                    {
                        _logger.LogInformation("Built the image of version {Version} of {App}", number, app.Slug);
                        var image = BuiltEntry.ImageOf(app.Slug, number);
                        checks.Add(new BuildCheck("The image", BuildCheck.Ok, await ImageSizeAsync(image, work)));
                        live.Phase = "Trying";
                        var smoke = await _smoke.RunAsync(app.Slug, number, image, manifest!, log, work);
                        checks.AddRange(smoke.Checks);
                        if (smoke.Passed)
                        {
                            _logger.LogInformation("Version {Version} of {App} passed the smoke test", number, app.Slug);
                            checks.Add(new BuildCheck("The icon", BuildCheck.Ok, app.IconLocked ? "Yours, kept." : "Drawn by the AI, checked."));
                            version.Fixes = fixes;
                            await _db.Entry(app).ReloadAsync(work);
                            await FinishAsync(app, version, before, tree, manifest!, summary, switches, checks, log, work);
                            return;
                        }

                        log("It did not start as it should: " + smoke.Problem);
                        _logger.LogWarning("Version {Version} of {App} failed the smoke test: {Problem}", number, app.Slug, smoke.Problem);
                        problems.Add(smoke.Problem!);
                        startLog = smoke.Log.Length > 0 ? smoke.Log : "(the app wrote nothing to its log)";
                        await _cli.RunAsync(["image", "rm", image], ct: CancellationToken.None);
                    }
                    else
                    {
                        _logger.LogWarning("The image of version {Version} of {App} could not be built", number, app.Slug);
                        checks.Add(new BuildCheck("The image", BuildCheck.Failed, "docker build failed."));
                        buildOutput = output;
                    }
                }
                else
                {
                    _logger.LogWarning("The source of version {Version} of {App} was refused: {Problem}", number, app.Slug, problems[0]);
                    foreach (var problem in problems)
                    {
                        log("Refused: " + problem);
                    }
                }

                if (++fixes > BuilderRules.MaxFixes)
                {
                    throw new InvalidOperationException(startLog is not null ? "The app did not start as it should: " + problems[^1]
                        : problems.Count > 0 ? "The source the AI wrote was refused: " + problems[0]
                        : "The image could not be built. The log of the job has the errors of docker build.");
                }

                current = tree;
                version.State = BuildState.Writing;
                version.ChecksJson = BuildCheck.ToJson(checks);
                await _db.SaveChangesAsync(work);
                var fixInput = input with { Task = BuilderTask.Fix, Stack = manifest?.Stack is { Length: > 0 } s ? s : stack };
                messages = [new("system", BuilderInstructions.Compose(fixInput)), new("user", BuilderPrompts.Fix(manifest, tree, problems, buildOutput, version.Prompt, startLog))];
            }
        }
        catch (OperationCanceledException) when (live.StopRequested && !ct.IsCancellationRequested && version.State != BuildState.Built)
        {
            version.State = BuildState.Failed;
            version.Error = "Stopped by you.";
            version.ChecksJson = checks.Count > 0 ? BuildCheck.ToJson(checks) : version.ChecksJson;
            await _db.SaveChangesAsync(CancellationToken.None);
            throw new InvalidOperationException("Stopped by you.");
        }
        catch (Exception ex) when ((ex is not OperationCanceledException || !ct.IsCancellationRequested) && version.State != BuildState.Built)
        {
            version.State = BuildState.Failed;
            version.Error = Truncate(ex.Message, 1900);
            version.ChecksJson = checks.Count > 0 ? BuildCheck.ToJson(checks) : version.ChecksJson;
            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            _live.End(app.Id, live);
        }
    }

    /// <summary>
    /// Writes an answer of the AI (the job in the builder's lane): a reply to the person's question, or the plan of a new app with its questions. Nothing is built; the
    /// words come live on the page. Stop ends it.
    /// </summary>
    public async Task RunTalkAsync(long builtAppId, long messageId, long jobId, Action<string> log, CancellationToken ct)
    {
        var app = await TrackedAsync(builtAppId, ct) ?? throw new InvalidOperationException("The app does not exist (any more).");
        var message = app.Messages.FirstOrDefault(m => m.Id == messageId) ?? throw new InvalidOperationException("The message does not exist (any more).");
        var live = _live.Start(app.Id, null, message.Id, ct);
        try
        {
            message.State = BuilderMessageState.Writing;
            message.JobId = jobId;
            await _db.SaveChangesAsync(live.Token);

            var asked = app.Messages.Where(m => m.Id < message.Id && m.Kind is BuilderMessageKind.Ask or BuilderMessageKind.Describe).OrderByDescending(m => m.Id).FirstOrDefault();
            var task = message.Kind == BuilderMessageKind.Plan ? BuilderTask.Plan : BuilderTask.Ask;
            var manifest = BuilderManifest.FromJson(app.ManifestJson);
            var stack = manifest?.Stack is { Length: > 0 } s ? s : app.Stack;
            var tree = app.CurrentVersion > 0 && task == BuilderTask.Ask ? await ReadTreeAsync(app, app.CurrentVersion, live.Token) : new Dictionary<string, string>();
            var input = new InstructionInput(task, app.Slug, stack, app.Switches, _toolkit.Version, _toolkit.Icons);
            var user = task == BuilderTask.Plan
                ? BuilderPrompts.Plan(asked?.Text ?? app.Description, app.Name == app.Slug ? string.Empty : app.Name, app.Stack, app.Switches)
                : BuilderPrompts.Ask(manifest, tree, app.Description, app.Switches, BuilderConversation.History(app.Versions, app.Messages, beforeMessage: asked?.Id ?? message.Id),
                    asked?.Text ?? string.Empty);

            live.Phase = task == BuilderTask.Plan ? "Planning" : "Answering";
            log(task == BuilderTask.Plan ? "The AI plans the app ..." : "The AI answers ...");
            var answer = await _ai.ChatAsync([new("system", BuilderInstructions.Compose(input)), new("user", user)], log, live.Append, app.Model, live.Token);
            var reply = BuilderReplies.Parse(answer.Text);
            if (reply.Text.Length == 0 && reply.Questions.Count == 0)
            {
                throw new InvalidOperationException("The AI gave no answer. Ask again, maybe in other words.");
            }

            message.Text = reply.Text.Length > 0 ? reply.Text : "I have a few questions first.";
            message.QuestionsJson = BuilderQuestion.ToJson(reply.Questions);
            message.SuggestionsJson = task == BuilderTask.Plan ? null : BuilderQuestion.ListToJson(reply.Suggestions);
            message.Tokens = answer.Tokens;
            message.State = BuilderMessageState.Done;
            message.Error = null;
            await _db.SaveChangesAsync(CancellationToken.None);
            log($"The AI answered ({reply.Questions.Count} question(s), {reply.Suggestions.Count} suggestion(s)).");
        }
        catch (OperationCanceledException) when (live.StopRequested && !ct.IsCancellationRequested)
        {
            message.State = BuilderMessageState.Failed;
            message.Error = "Stopped by you.";
            await _db.SaveChangesAsync(CancellationToken.None);
            throw new InvalidOperationException("Stopped by you.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            message.State = BuilderMessageState.Failed;
            message.Error = Truncate(ex.Message, 1900);
            await _db.SaveChangesAsync(CancellationToken.None);
            throw;
        }
        finally
        {
            _live.End(app.Id, live);
        }
    }

    /// <summary>Takes an earlier version back: its image (built again from its zip when it is gone), its entry, and an update of the installed app.</summary>
    public async Task RunUseAsync(long builtAppId, int number, Action<string> log, CancellationToken ct)
    {
        var live = _live.Start(builtAppId, number, null, ct);
        live.Phase = $"Taking version {number} back";
        try
        {
            await UseAsync(builtAppId, number, log, live.Token);
        }
        finally
        {
            _live.End(builtAppId, live);
        }
    }

    private async Task UseAsync(long builtAppId, int number, Action<string> log, CancellationToken ct)
    {
        var app = await TrackedAsync(builtAppId, ct) ?? throw new InvalidOperationException("The app does not exist (any more).");
        var version = app.Versions.First(v => v.Number == number);
        var tree = await ReadTreeAsync(app, number, ct);
        var image = BuiltEntry.ImageOf(app.Slug, number);
        if (await _docker.GetImageIdAsync(image, ct) is null)
        {
            log($"The image of version {number} is gone: it is built again from its source.");
            var (built, _) = await BuildImageAsync(app, number, tree, SwitchesOf(app, version), log, ct);
            if (!built)
            {
                throw new InvalidOperationException($"Version {number} could not be built again. The log has the errors of docker build.");
            }
        }

        app.CurrentVersion = number;
        app.ManifestJson = version.ManifestJson;
        if (!app.IconLocked)
        {
            app.IconSvg = tree.GetValueOrDefault(BuilderChecks.Icon) is { } icon && SvgIcon.Problem(icon) is null ? icon : app.IconSvg;
        }

        app.Name = BuilderManifest.FromJson(version.ManifestJson) is { } manifest ? NameOf(app, manifest) : app.Name;
        if (await InstalledOfAsync(app, ct) is not null)
        {
            app.AppliedVersion = number;
        }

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
        if (await _matdock.GetStatusAsync(ct) is not { ApiVersion: >= Engines.MatDockClient.PlansApiVersion })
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
        var app = await TrackedAsync(builtAppId, ct) ?? throw new InvalidOperationException("The app does not exist (any more).");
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
                _logger.LogWarning(ex, "MatDock did not remove the source volume {Volume} of {App}", app.SourceVolume, app.Slug);
                log($"Warning: MatDock did not remove the volume {app.SourceVolume}: {ex.Message}");
            }
            else
            {
                _logger.LogDebug(ex, "The source volume {Volume} of {App} was gone already", app.SourceVolume, app.Slug);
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
        string? summary, BuilderSwitches switches, List<BuildCheck> checks, Action<string> log, CancellationToken ct)
    {
        var zip = SourceArchive.Write(tree);
        try
        {
            await _matdock.MakeFolderAsync(app.SourceVolume, "versions", ct);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 409", StringComparison.Ordinal))
        {
            // The folder is there already.
            _logger.LogDebug(ex, "The folder of the versions of {App} is there already", app.Slug);
        }

        await _matdock.UploadFileAsync(app.SourceVolume, ZipPath(version.Number), new MemoryStream(zip), zip.Length, overwrite: true, ct);
        log($"The source of version {version.Number} is kept in the volume {app.SourceVolume} ({zip.Length / 1024} KB).");

        // The manifest stays the AI's: the person's words (the locks) are laid over it where it is shown and in the entry, so an empty field gives it back.
        manifest.Summary = summary ?? manifest.Summary;
        version.State = BuildState.Built;
        version.Image = BuiltEntry.ImageOf(app.Slug, version.Number);
        version.ManifestJson = manifest.ToJson();
        version.Summary = Truncate(manifest.Summary, 1900);
        version.FileCount = tree.Count;
        version.ChangedCount = TextDiff.Compare(before, tree).Count;
        version.Error = null;
        version.ChecksJson = BuildCheck.ToJson(checks);
        version.SwitchesJson = JsonSerializer.Serialize(switches);

        SetSwitches(app, switches);
        app.CurrentVersion = version.Number;
        app.ManifestJson = version.ManifestJson;
        app.IconSvg = tree[BuilderChecks.Icon];
        app.Name = NameOf(app, manifest);

        // An app that runs follows the new version unless it waits for the person; one whose install failed takes it at once (Retry installs it).
        var installedApp = await InstalledOfAsync(app, ct);
        var running = installedApp is { Lifecycle: AppLifecycle.Installed };
        if (installedApp is not null && (!running || app.AutoApply))
        {
            app.AppliedVersion = version.Number;
        }

        await _db.SaveChangesAsync(ct);

        // Committed: what follows must not be stopped half-way (the version is built either way).
        WriteEntry(app);
        await WriteHistoryAsync(app, CancellationToken.None);
        log($"Version {version.Number} of {app.Name} is built.");
        _logger.LogInformation("Version {Version} of {App} is built ({Fixes} fix(es))", version.Number, app.Slug, version.Fixes);
        if (running && !app.AutoApply)
        {
            log($"The installed app stays on version {app.AppliedVersion} until you apply version {version.Number}.");
        }
        else
        {
            await QueueUpdateAsync(app, log, CancellationToken.None);
        }

        await PruneImagesAsync(app, log);
    }

    /// <summary>The name of an app: the person's (Settings), else the one given at the start, else the AI's.</summary>
    private static string NameOf(BuiltApp app, BuilderManifest manifest)
        => BuilderLocks.FromJson(app.LocksJson).Name is { } locked ? locked
            : app.Name != app.Slug || manifest.Name.Length == 0 ? app.Name
            : manifest.Name;

    /// <summary>The images of old versions removed (the newest few, the current and the applied stay; an old one is built again from its zip when it is used).</summary>
    private async Task PruneImagesAsync(BuiltApp app, Action<string> log)
    {
        var built = app.Versions.Where(v => v.State == BuildState.Built).Select(v => v.Number).ToList();
        foreach (var number in BuilderRules.ImagesToPrune(built, app.CurrentVersion, app.AppliedVersion))
        {
            var removed = await _cli.RunAsync(["image", "rm", BuiltEntry.ImageOf(app.Slug, number)], ct: CancellationToken.None);
            if (removed.Success)
            {
                log($"The image of version {number} is removed (its source stays; it is built again when it is used).");
            }
        }
    }

    private async Task<string?> ImageSizeAsync(string image, CancellationToken ct)
    {
        var inspect = await _cli.RunAsync(["image", "inspect", "--format", "{{.Size}}", image], ct: ct);
        return inspect.Success && long.TryParse(inspect.StdOut.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes)
            ? $"{bytes / 1024d / 1024d:0} MB, built on this machine."
            : null;
    }

    /// <summary>An installed app is updated to the version it should run (<see cref="BuiltApp.AppliedVersion"/>) by a job in the main lane (it deploys).</summary>
    private async Task QueueUpdateAsync(BuiltApp app, Action<string> log, CancellationToken ct)
    {
        if (await InstalledOfAsync(app, ct) is not { Lifecycle: AppLifecycle.Installed } installed)
        {
            return;
        }

        var jobId = await _jobs.EnqueueAsync(JobKind.Update, $"Update {installed.Name} to version {app.AppliedVersion}", installed, AppJobs.Update(installed.Id, backupFirst: false), ct);
        log($"{installed.Name} is updated to version {app.AppliedVersion} by job {jobId}.");
    }

    /// <summary>Writes the files into a folder of their own (with MatUi's files when the look is MatUi) and runs <c>docker build</c>; the folder goes afterwards.</summary>
    private async Task<(bool Built, string Output)> BuildImageAsync(BuiltApp app, int number, IReadOnlyDictionary<string, string> tree, BuilderSwitches switches, Action<string> log,
        CancellationToken ct)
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

            if (switches.MatUi)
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
            catch (IOException ex)
            {
                // Left for the next build to overwrite: it has a folder of its own anyway.
                _logger.LogDebug(ex, "The build folder {Folder} could not be removed", folder);
            }
        }
    }

    /// <summary>
    /// The entry of the app written into the builder's folder of the catalog, which is read again: of the version the installed app runs (<see cref="BuiltApp.AppliedVersion"/>),
    /// else of the version the app is on.
    /// </summary>
    private void WriteEntry(BuiltApp app)
    {
        var number = app.InstalledAppId is not null && app.AppliedVersion > 0 ? app.AppliedVersion : app.CurrentVersion;
        if (RenderEntry(app, number) is not { } yaml)
        {
            return;
        }

        Directory.CreateDirectory(_paths.BuilderCatalogPath);
        File.WriteAllText(EntryPath(app.Slug), yaml.Replace("\r\n", "\n", StringComparison.Ordinal));
        _catalog.Reload();
    }

    private string EntryPath(string slug) => Path.Combine(_paths.BuilderCatalogPath, BuiltEntry.CatalogId(slug) + ".yml");

    /// <summary><c>builder.json</c> in the volume: the app, its switches, every version with its prompt and the conversation (so the volume says what it holds, also restored elsewhere).</summary>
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
            conversation = app.Messages.Where(m => m.State == BuilderMessageState.Done).OrderBy(m => m.Id).Select(m => new
            {
                kind = m.Kind.ToString().ToLowerInvariant(),
                text = m.Text,
                createdAt = m.CreateDate,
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
            _logger.LogWarning(ex, "The history of {App} could not be kept in its source volume", app.Slug);
        }
    }
}
