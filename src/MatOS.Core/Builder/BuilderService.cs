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
using MatOS.Core.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Builder;

/// <summary>What a request of a page came to: the job it queued, or why not.</summary>
public sealed record BuilderOutcome(long? JobId, string? Error)
{
    public static BuilderOutcome Refused(string error) => new(null, error);
}

/// <summary>What the person sets on the page Settings of a built app.</summary>
public sealed record BuilderSettingsInput(string? Name, string? Tagline, string? Description, string? Category, string? Accent, bool AutoApply, string? Model);

/// <summary>
/// The App Builder (docs/ARCHITECTURE.md "The App Builder"): the apps it wrote, their versions and the conversation about them, and the work on them. A page asks for
/// something here; the work runs as a job: writing, building and trying a version, or an answer of the AI, in the builder's lane (<see cref="RunBuildAsync"/>,
/// <see cref="RunTalkAsync"/>), what deploys an app (install, update, remove) in the main lane through <see cref="AppService"/> like any app.
/// </summary>
public sealed partial class BuilderService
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
    private readonly BuilderSmoke _smoke;
    private readonly BuilderLive _live;
    private readonly DockerCli _cli;
    private readonly DockerService _docker;
    private readonly RuntimeReader _runtime;
    private readonly ISecretProtector _protector;
    private readonly string? _subnets;
    private readonly ILogger<BuilderService> _logger;

    public BuilderService(MatOSDbContext db, JobService jobs, AppService apps, MatDockClient matdock, ComposeFiles files, CatalogService catalog, AppPaths paths, BuilderAi ai,
        BuilderToolkit toolkit, BuilderSmoke smoke, BuilderLive live, DockerCli cli, DockerService docker, RuntimeReader runtime, ISecretProtector protector,
        Microsoft.Extensions.Options.IOptions<MatOSOptions> options, ILogger<BuilderService> logger)
    {
        _logger = logger;
        _db = db;
        _jobs = jobs;
        _apps = apps;
        _matdock = matdock;
        _files = files;
        _catalog = catalog;
        _paths = paths;
        _ai = ai;
        _toolkit = toolkit;
        _smoke = smoke;
        _live = live;
        _cli = cli;
        _docker = docker;
        _runtime = runtime;
        _protector = protector;
        _subnets = options.Value.BuilderSubnets;
    }

    public Task<List<BuiltApp>> ListAsync(CancellationToken ct = default)
        => _db.BuiltApps.AsNoTracking().Include(a => a.Versions).Include(a => a.Messages).AsSplitQuery().OrderByDescending(a => a.UpdateDate).ToListAsync(ct);

    public Task<BuiltApp?> GetAsync(long id, CancellationToken ct = default)
        => _db.BuiltApps.AsNoTracking().Include(a => a.Versions).Include(a => a.Messages).AsSplitQuery().FirstOrDefaultAsync(a => a.Id == id, ct);

    private Task<BuiltApp?> TrackedAsync(long id, CancellationToken ct)
        => _db.BuiltApps.Include(a => a.Versions).Include(a => a.Messages).AsSplitQuery().FirstOrDefaultAsync(a => a.Id == id, ct);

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
            _logger.LogDebug(ex, "MatDock did not answer the App Builder's check");
            return "MatDock does not answer, and the App Builder keeps the source of every app in a volume of MatDock. Look at MatDock (System), then come back.";
        }
    }

    /// <summary>Whether an app may be asked for something now: no version of it is being written or built and no answer is being written.</summary>
    public static bool Busy(BuiltApp app)
        => app.Versions.Any(v => v.State is BuildState.Queued or BuildState.Writing or BuildState.Building)
           || app.Messages.Any(m => m.State is BuilderMessageState.Waiting or BuilderMessageState.Writing);

    /// <summary>Whether a job of the builder works on the app or waits for its turn (a version taken back too, which the database does not show).</summary>
    public bool Engaged(long id) => _live.Get(id) is not null || _live.IsQueued(id);

    /// <summary>The live work of an app now (the page's live view), or null.</summary>
    public LiveWork? Live(long id) => _live.Get(id);

    // ------------------------------------------------------------------ the requests of the pages

    /// <summary>Records a new app, makes the volume of its source, and queues its plan (when the person asked to plan first) or its first version.</summary>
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
            _logger.LogWarning(ex, "MatDock did not make the source volume {Volume} of the new app {App}", volume, slug);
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
        _db.BuiltApps.Add(app);
        _logger.LogInformation("A new app {App} in the App Builder ({Stack}, planned first: {PlanFirst})", slug, app.Stack, request.PlanFirst);
        if (request.PlanFirst)
        {
            app.Messages.Add(new BuiltMessage { Kind = BuilderMessageKind.Describe, Text = app.Description });
            var plan = new BuiltMessage { Kind = BuilderMessageKind.Plan, State = BuilderMessageState.Waiting };
            app.Messages.Add(plan);
            await _db.SaveChangesAsync(ct);
            return (app, await QueueTalkAsync(app, plan, $"Plan {app.Name} with the AI", ct), errors);
        }

        app.Versions.Add(new BuiltVersion { Number = 1, Prompt = app.Description });
        await _db.SaveChangesAsync(ct);
        return (app, await QueueBuildAsync(app, 1, $"Write and build {app.Name}", ct), errors);
    }

    /// <summary>
    /// Queues a new version of an app: what the person asks to change, on the version the app is on. <paramref name="context"/> goes to the AI and not on the page (the
    /// log of the app); <paramref name="switches"/> are the switches the version is written for when they change.
    /// </summary>
    public async Task<BuilderOutcome> PromptAsync(long id, string? prompt, CancellationToken ct = default, string? context = null, BuilderSwitches? switches = null)
    {
        if (BuilderRules.CheckPrompt(prompt) is { } problem)
        {
            return BuilderOutcome.Refused(problem);
        }

        var app = await TrackedAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (Busy(app) || Engaged(app.Id))
        {
            return BuilderOutcome.Refused("The AI is working on this app: wait until it is done, or stop it.");
        }

        var basedOn = app.Versions.FirstOrDefault(v => v.Number == app.CurrentVersion && v.State == BuildState.Built);
        var number = NextNumber(app);
        app.Versions.Add(new BuiltVersion
        {
            Number = number,
            Prompt = prompt!.Trim(),
            BasedOn = basedOn?.Number,
            Context = context,
            SwitchesJson = switches is null ? null : JsonSerializer.Serialize(switches),
        });
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(await QueueBuildAsync(app, number, $"Write and build version {number} of {app.Name}", ct), null);
    }

    /// <summary>Asks the AI a question about the app (or the idea of it): no version is built; the answer comes as a message, maybe with questions and suggestions.</summary>
    public async Task<BuilderOutcome> AskAsync(long id, string? question, CancellationToken ct = default)
    {
        if (BuilderRules.CheckPrompt(question) is { } problem)
        {
            return BuilderOutcome.Refused(problem == "Say what should change." ? "Say what you want to know." : problem);
        }

        var app = await TrackedAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (Busy(app) || Engaged(app.Id))
        {
            return BuilderOutcome.Refused("The AI is working on this app: wait until it is done, or stop it.");
        }

        app.Messages.Add(new BuiltMessage { Kind = BuilderMessageKind.Ask, Text = question!.Trim() });
        var reply = new BuiltMessage { Kind = BuilderMessageKind.Reply, State = BuilderMessageState.Waiting };
        app.Messages.Add(reply);
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(await QueueTalkAsync(app, reply, $"Answer a question about {app.Name}", ct), null);
    }

    /// <summary>
    /// Answers the questions of an answer of the AI: for a plan, the first version is built with the plan and the answers; for a reply, the answers go back as a
    /// question (<paramref name="build"/> false) or as a change (true).
    /// </summary>
    public async Task<BuilderOutcome> AnswerAsync(long id, long messageId, IReadOnlyList<string?> answers, bool build, CancellationToken ct = default)
    {
        var app = await TrackedAsync(id, ct);
        var message = app?.Messages.FirstOrDefault(m => m.Id == messageId);
        if (app is null || message is null || message.State != BuilderMessageState.Done)
        {
            return BuilderOutcome.Refused("That answer of the AI does not exist (any more).");
        }

        if (message.Answers is not null)
        {
            return BuilderOutcome.Refused("These questions are answered already.");
        }

        var questions = BuilderQuestion.FromJson(message.QuestionsJson);
        var text = BuilderReplies.Answers(questions, answers);
        if (message.Kind != BuilderMessageKind.Plan)
        {
            var said = "My answers:\n" + text;
            var outcome = build ? await PromptAsync(id, said, ct) : await AskAsync(id, said, ct);
            if (outcome.Error is null)
            {
                message.Answers = text;
                await _db.SaveChangesAsync(ct);
            }

            return outcome;
        }

        if (Busy(app) || Engaged(app.Id))
        {
            return BuilderOutcome.Refused("The AI is working on this app: wait until it is done, or stop it.");
        }

        var number = NextNumber(app);
        var built = app.Versions.FirstOrDefault(v => v.Number == app.CurrentVersion && v.State == BuildState.Built);
        app.Versions.Add(new BuiltVersion
        {
            Number = number,
            Prompt = built is null ? app.Description : "Build the plan, with my answers.",
            BasedOn = built?.Number,
            Context = BuilderPrompts.PlanContext(message.Text, text),
        });
        message.BuiltAs = number;
        message.Answers = text;
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(await QueueBuildAsync(app, number, $"Write and build {(number == 1 ? app.Name : $"version {number} of {app.Name}")}", ct), null);
    }

    /// <summary>A change asked from the log of the installed app: its last lines go to the AI with the request.</summary>
    public async Task<BuilderOutcome> FixFromLogAsync(long id, string? prompt, CancellationToken ct = default)
    {
        var app = await GetAsync(id, ct);
        if (app is null || await InstalledOfAsync(app, ct) is not { } installed)
        {
            return BuilderOutcome.Refused("The app is not installed, so it has no log yet.");
        }

        string log;
        try
        {
            log = await _runtime.GetAppLogsAsync(_files.UiHost(installed), installed.NodeId, BuilderPrompts.MaxLogLines, ct);
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            _logger.LogWarning(ex, "The log of {App} could not be read for a fix", installed.Slug);
            return BuilderOutcome.Refused("The log of the app could not be read: " + ex.Message);
        }

        if (string.IsNullOrWhiteSpace(log))
        {
            return BuilderOutcome.Refused("The log of the app is empty: there is nothing to fix from it.");
        }

        var request = string.IsNullOrWhiteSpace(prompt) ? "Something goes wrong in the app: find it in its log and fix it." : prompt.Trim();
        return await PromptAsync(id, request, ct, BuilderPrompts.LogContext(log) + "\n" + LogMarker);
    }

    /// <summary>The mark of a version asked from the log (its context): it is written with <see cref="BuilderTask.Log"/>.</summary>
    public const string LogMarker = "(from the log of the installed app)";

    /// <summary>Stops what the AI does for the app: the job running now, or the one waiting for its turn.</summary>
    public async Task<BuilderOutcome> StopAsync(long id, CancellationToken ct = default)
    {
        if (_live.Stop(id))
        {
            return new BuilderOutcome(null, null);
        }

        if (_live.TakeQueued(id) is { } queued && await _jobs.CancelQueuedAsync(queued, "Stopped by you before it started.", ct))
        {
            var app = await TrackedAsync(id, ct);
            foreach (var version in app?.Versions.Where(v => v.State == BuildState.Queued) ?? [])
            {
                version.State = BuildState.Failed;
                version.Error = "Stopped by you before it started.";
            }

            foreach (var message in app?.Messages.Where(m => m.State == BuilderMessageState.Waiting) ?? [])
            {
                message.State = BuilderMessageState.Failed;
                message.Error = "Stopped by you before it started.";
            }

            await _db.SaveChangesAsync(ct);
            return new BuilderOutcome(null, null);
        }

        return BuilderOutcome.Refused("Nothing runs for this app now.");
    }

    /// <summary>Takes an earlier version back (undo): its image, or a build of its source, becomes the version of the app (and of the installed app).</summary>
    public async Task<BuilderOutcome> UseVersionAsync(long id, int number, CancellationToken ct = default)
    {
        var app = await TrackedAsync(id, ct);
        var version = app?.Versions.FirstOrDefault(v => v.Number == number);
        if (app is null || version is null)
        {
            return BuilderOutcome.Refused("That version does not exist.");
        }

        if (version.State != BuildState.Built)
        {
            return BuilderOutcome.Refused("Only a version that was built can be used.");
        }

        if (Busy(app) || Engaged(app.Id))
        {
            return BuilderOutcome.Refused("The AI is working on this app: wait until it is done, or stop it.");
        }

        if (app.CurrentVersion == number && (app.InstalledAppId is null || app.AppliedVersion == number))
        {
            return BuilderOutcome.Refused($"{app.Name} is on version {number} already.");
        }

        var job = await _jobs.EnqueueAsync(JobKind.Build, $"Use version {number} of {app.Name}", null, BuilderJobs.Use(app.Id, number), ct, JobLane.Builder);
        _live.Queued(app.Id, job);
        return new BuilderOutcome(job, null);
    }

    /// <summary>Applies the version the app is on to the installed app (when new versions wait for the person, <see cref="BuiltApp.AutoApply"/> off).</summary>
    public async Task<BuilderOutcome> ApplyAsync(long id, CancellationToken ct = default)
    {
        var app = await TrackedAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (await InstalledOfAsync(app, ct) is not { Lifecycle: AppLifecycle.Installed } installed)
        {
            return BuilderOutcome.Refused($"{app.Name} is not installed.");
        }

        if (app.AppliedVersion == app.CurrentVersion)
        {
            return BuilderOutcome.Refused($"{installed.Name} runs version {app.CurrentVersion} already.");
        }

        app.AppliedVersion = app.CurrentVersion;
        await _db.SaveChangesAsync(ct);
        WriteEntry(app);
        return new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Update, $"Update {installed.Name} to version {app.CurrentVersion}", installed, AppJobs.Update(installed.Id, backupFirst: false), ct), null);
    }

    /// <summary>Installs the version the app is on, like an app of the store, with the values of its options (the person saw what will be installed on the page Review).</summary>
    public async Task<BuilderOutcome> InstallAsync(long id, CancellationToken ct = default, IReadOnlyDictionary<string, string?>? values = null)
    {
        var app = await TrackedAsync(id, ct);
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

        var missing = BuilderManifest.FromJson(app.ManifestJson)?.OptionList
            .Where(o => o.Required && string.IsNullOrWhiteSpace(values?.GetValueOrDefault(o.Key)) && string.IsNullOrEmpty(o.Default))
            .Select(o => o.Label).ToList() ?? [];
        if (missing.Count > 0)
        {
            return BuilderOutcome.Refused($"{string.Join(", ", missing)}: the app needs {(missing.Count == 1 ? "this option" : "these options")}.");
        }

        app.AppliedVersion = app.CurrentVersion;
        WriteEntry(app);
        var result = await _apps.PrepareInstallAsync(new InstallRequest(BuiltEntry.CatalogId(app.Slug), app.Slug, app.Name, values ?? new Dictionary<string, string?>()), ct);
        if (!result.Succeeded)
        {
            return BuilderOutcome.Refused(string.Join(" ", result.Errors));
        }

        var installedApp = result.App!;
        app.InstalledAppId = installedApp.Id;
        await _db.SaveChangesAsync(ct);
        var installJob = await _jobs.EnqueueAsync(JobKind.Install, $"Install {installedApp.Name}", installedApp, AppJobs.Install(installedApp.Id), ct);
        _logger.LogInformation("The install of the built app {App} is queued as job {JobId}", installedApp.Slug, installJob);
        return new BuilderOutcome(installJob, null);
    }

    /// <summary>
    /// Saves what the person set on the page Settings: what the AI keeps (name, tagline, description, category, accent: an empty field gives it back to the AI),
    /// whether new versions are applied at once, and the model. The entry is written again; an installed app is deployed again when its entry changed.
    /// </summary>
    public async Task<(BuilderOutcome Outcome, Dictionary<string, string> Errors)> SaveSettingsAsync(long id, BuilderSettingsInput input, CancellationToken ct = default)
    {
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var app = await TrackedAsync(id, ct);
        if (app is null)
        {
            return (BuilderOutcome.Refused("The app does not exist (any more)."), errors);
        }

        var locks = new BuilderLocks
        {
            Name = Clean(input.Name, BuilderRules.MaxName),
            Tagline = Clean(input.Tagline, 90),
            Description = Clean(input.Description, 600),
            Category = string.IsNullOrWhiteSpace(input.Category) ? null : BuilderManifest.Categories.FirstOrDefault(c => c == input.Category),
            Accent = string.IsNullOrWhiteSpace(input.Accent) ? null : input.Accent.Trim().ToLowerInvariant(),
        };
        if (input.Name is { Length: > BuilderRules.MaxName })
        {
            errors["Name"] = $"At most {BuilderRules.MaxName} characters.";
        }

        if (!string.IsNullOrWhiteSpace(input.Category) && locks.Category is null)
        {
            errors["Category"] = "Choose a category of the store.";
        }

        if (locks.Accent is { } accent && !System.Text.RegularExpressions.Regex.IsMatch(accent, "^#[0-9a-f]{6}$"))
        {
            errors["Accent"] = "A colour as #rrggbb.";
        }

        var (model, modelError) = BuilderRules.CleanModel(input.Model);
        if (modelError is not null)
        {
            errors["Model"] = modelError;
        }

        if (errors.Count > 0)
        {
            return (BuilderOutcome.Refused("Check the fields."), errors);
        }

        var before = RenderEntry(app);
        app.LocksJson = locks.ToJson();
        app.AutoApply = input.AutoApply;
        app.Model = model;
        // The manifest stays the AI's; the locks are laid over it where it is shown and in the entry (an empty field gives the AI's back).
        app.Name = locks.Name ?? (BuilderManifest.FromJson(app.ManifestJson)?.Name is { Length: > 0 } theirs ? theirs : app.Name);

        await _db.SaveChangesAsync(ct);
        WriteEntry(app);
        if (before != RenderEntry(app) && await InstalledOfAsync(app, ct) is { Lifecycle: AppLifecycle.Installed } installed)
        {
            return (new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Redeploy, $"Apply the settings of {installed.Name}", installed, AppJobs.Redeploy(installed.Id), ct), null), errors);
        }

        return (new BuilderOutcome(null, null), errors);

        static string? Clean(string? value, int max)
        {
            var text = string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Replace("'", "’", StringComparison.Ordinal);
            return text.Length == 0 ? null : text.Length > max ? text[..max] : text;
        }
    }

    /// <summary>
    /// The model the AI writes and answers with for this app, chosen in the composer of the conversation (empty: the model of the binding). Only the model is saved:
    /// the entry does not name it, so nothing is written again or deployed.
    /// </summary>
    public async Task<BuilderOutcome> SetModelAsync(long id, string? model, CancellationToken ct = default)
    {
        var (clean, error) = BuilderRules.CleanModel(model);
        if (error is not null)
        {
            return BuilderOutcome.Refused(error);
        }

        var app = await TrackedAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        app.Model = clean;
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(null, null);
    }

    /// <summary>Switches capabilities of the family on or off: a new version is written for them (the code changes with them).</summary>
    public async Task<BuilderOutcome> SetSwitchesAsync(long id, BuilderSwitches switches, CancellationToken ct = default)
    {
        var app = await GetAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        var stack = BuilderManifest.FromJson(app.ManifestJson)?.Stack is { Length: > 0 } s ? s : app.Stack;
        if (stack == BuilderStacks.Static && BuilderInstructions.NeedsServer(switches))
        {
            return BuilderOutcome.Refused("A static page has no server of its own: it cannot have the MatUi look, the sign-in, AI, mail, notifications or /api.");
        }

        if (BuilderRules.SwitchPrompt(app.Switches, switches) is not { } prompt)
        {
            return BuilderOutcome.Refused("Nothing was switched.");
        }

        if (app.CurrentVersion == 0)
        {
            var tracked = (await TrackedAsync(id, ct))!;
            SetSwitches(tracked, switches);
            await _db.SaveChangesAsync(ct);
            return new BuilderOutcome(null, null);
        }

        return await PromptAsync(id, prompt, ct, switches: switches);
    }

    /// <summary>The icon the person gives (an SVG, checked as the AI's): every version keeps it. Null gives the icon back to the AI (the next version draws it).</summary>
    public async Task<BuilderOutcome> SetIconAsync(long id, string? svg, CancellationToken ct = default)
    {
        var app = await TrackedAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (svg is null)
        {
            app.IconLocked = false;
            await _db.SaveChangesAsync(ct);
            return new BuilderOutcome(null, null);
        }

        if (SvgIcon.Problem(svg) is { } problem)
        {
            return BuilderOutcome.Refused("The icon cannot be used: " + problem);
        }

        app.IconSvg = svg;
        app.IconLocked = true;
        await _db.SaveChangesAsync(ct);
        return new BuilderOutcome(null, null);
    }

    /// <summary>
    /// The values of the options of the installed app, changed (an empty secret keeps the one it has), then the app deployed again. Returns what is wrong with them,
    /// or the job.
    /// </summary>
    public async Task<(BuilderOutcome Outcome, List<string> Errors)> SetOptionsAsync(long id, IReadOnlyDictionary<string, string?> values, CancellationToken ct = default)
    {
        var errors = new List<string>();
        var app = await GetAsync(id, ct);
        if (app is null || await InstalledOfAsync(app, ct) is not { } view || _catalog.Get(view.CatalogId) is not { } catalog)
        {
            return (BuilderOutcome.Refused("The app is not installed."), errors);
        }

        var installed = await _db.InstalledApps.FirstAsync(a => a.Id == view.Id, ct);
        var existing = AppVariables.Deserialize(catalog, installed.VariablesJson, _protector);
        var input = catalog.Variables.Where(v => !v.Hidden).ToDictionary(v => v.Key, v => values.GetValueOrDefault(v.Key));
        var resolved = AppVariables.Resolve(catalog, input, existing, errors);
        if (errors.Count > 0)
        {
            return (BuilderOutcome.Refused(string.Join(" ", errors)), errors);
        }

        installed.VariablesJson = AppVariables.Serialize(catalog, resolved, _protector);
        await _db.SaveChangesAsync(ct);
        return (new BuilderOutcome(await _jobs.EnqueueAsync(JobKind.Redeploy, $"Apply the options of {installed.Name}", installed, AppJobs.Redeploy(installed.Id), ct), null), errors);
    }

    /// <summary>The values of the options of the installed app as the page Settings shows them (secrets never: empty).</summary>
    public async Task<Dictionary<string, string>> OptionValuesAsync(BuiltApp app, CancellationToken ct = default)
    {
        if (await InstalledOfAsync(app, ct) is not { } installed || _catalog.Get(installed.CatalogId) is not { } catalog)
        {
            return new Dictionary<string, string>();
        }

        var values = AppVariables.Deserialize(catalog, installed.VariablesJson, _protector);
        return catalog.Variables.Where(v => !v.Hidden && !v.IsSecret).ToDictionary(v => v.Key, v => values.GetValueOrDefault(v.Key) ?? string.Empty);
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
        var app = await GetAsync(id, ct);
        if (app is null)
        {
            return BuilderOutcome.Refused("The app does not exist (any more).");
        }

        if (Busy(app) || Engaged(app.Id))
        {
            return BuilderOutcome.Refused("The AI is working on this app: stop it first.");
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
        => SourceArchive.Read(await ReadZipAsync(app, number, ct));

    /// <summary>The zip of a version as it is kept in the app's volume (the download of its source).</summary>
    public async Task<byte[]> ReadZipAsync(BuiltApp app, int number, CancellationToken ct = default)
    {
        using var download = await _matdock.DownloadFileAsync(app.SourceVolume, ZipPath(number), ct);
        using var memory = new MemoryStream();
        await download.Body.CopyToAsync(memory, ct);
        return memory.ToArray();
    }

    /// <summary>The catalog entry of the version the app is on (what the page Review shows), or null before one was built.</summary>
    public string? RenderEntry(BuiltApp app) => RenderEntry(app, app.CurrentVersion);

    /// <summary>The catalog entry of a version (its manifest, the switches it was written for), or null when it was not built.</summary>
    public string? RenderEntry(BuiltApp app, int number)
    {
        var version = app.Versions.FirstOrDefault(v => v.Number == number && v.State == BuildState.Built);
        var manifest = number == app.CurrentVersion ? BuilderManifest.FromJson(app.ManifestJson) : BuilderManifest.FromJson(version?.ManifestJson);
        if (manifest is not null)
        {
            BuilderLocks.FromJson(app.LocksJson).Apply(manifest);
        }

        return manifest is not null && number > 0 && version is not null
            ? BuiltEntry.Render(new BuiltEntryInput(app.Slug, manifest, SwitchesOf(app, version), BuiltEntry.ImageOf(app.Slug, number), app.SourceVolume, number,
                BuiltEntry.SubnetFor(_subnets, app.Id)))
            : null;
    }

    /// <summary>The switches a version was written for (kept with it since the switches can change), else the app's.</summary>
    public static BuilderSwitches SwitchesOf(BuiltApp app, BuiltVersion? version)
    {
        if (version?.SwitchesJson is { Length: > 0 } json)
        {
            try
            {
                return JsonSerializer.Deserialize<BuilderSwitches>(json) ?? app.Switches;
            }
            catch (JsonException)
            {
                return app.Switches;
            }
        }

        return app.Switches;
    }

    public static string ZipPath(int number) => $"versions/{number}.zip";

    public const string HistoryFile = "builder.json";

    private static int NextNumber(BuiltApp app) => app.Versions.Count == 0 ? 1 : app.Versions.Max(v => v.Number) + 1;

    private static void SetSwitches(BuiltApp app, BuilderSwitches s)
    {
        app.UseMatUi = s.MatUi;
        app.UseIdentity = s.Identity;
        app.UseAi = s.Ai;
        app.UseMail = s.Mail;
        app.UseNotify = s.Notify;
        app.UsePlatform = s.Platform;
    }

    private async Task<long> QueueBuildAsync(BuiltApp app, int number, string title, CancellationToken ct)
    {
        // The job writes its id into the version when it starts (RunBuildAsync): a write here would race the builder's lane for SQLite's lock.
        var job = await _jobs.EnqueueAsync(JobKind.Build, title, null, BuilderJobs.Build(app.Id, number), ct, JobLane.Builder);
        _live.Queued(app.Id, job);
        return job;
    }

    private async Task<long> QueueTalkAsync(BuiltApp app, BuiltMessage message, string title, CancellationToken ct)
    {
        var job = await _jobs.EnqueueAsync(JobKind.Build, title, null, BuilderJobs.Talk(app.Id, message.Id), ct, JobLane.Builder);
        _live.Queued(app.Id, job);
        return job;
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
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunBuildAsync(builtAppId, number, ctx.JobId, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> Talk(long builtAppId, long messageId)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunTalkAsync(builtAppId, messageId, ctx.JobId, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> Use(long builtAppId, int number)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunUseAsync(builtAppId, number, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> BackupSource(long builtAppId)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunBackupSourceAsync(builtAppId, ctx.Log, ctx.Cancellation);

    public static Func<JobContext, Task> Remove(long builtAppId)
        => ctx => ctx.Services.GetRequiredService<BuilderService>().RunRemoveAsync(builtAppId, ctx.Log, ctx.Cancellation);
}
