using MatOS.Core;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Nodes;
using MatOS.Core.Updates;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Settings;

/// <summary>
/// Settings, Updates (docs/ARCHITECTURE.md "Settings, Updates"): one page for every update. On top how many wait, *Check now* (MatOS, every computer and the apps
/// at once) and *Update all* (<see cref="UpdateAll"/>: the apps, the nodes, this computer, MatOS last); below a block each for MatOS, this computer, every node
/// (<see cref="HostBlock"/>, <c>Shared/_HostBlock</c>) and the apps (every app with its own *Update*, a choice for *Update selected*, its automatic choice), and
/// the automatic updates at the end.
/// </summary>
public class UpdatesModel : PageModel
{
    private readonly SystemConfigService _config;
    private readonly SelfUpdateService _self;
    private readonly JobService _jobs;
    private readonly MatOSDbContext _db;
    private readonly HostUpdateService _host;
    private readonly UpdateScreenCache _screen;
    private readonly AppUpdateService _appUpdates;
    private readonly MatOS.Core.Catalog.CatalogService _catalog;
    private readonly UpdateBatches _batches;
    private readonly HostRestartService _restart;
    private readonly NodeService _nodes;

    public UpdatesModel(SystemConfigService config, SelfUpdateService self, JobService jobs, MatOSDbContext db, HostUpdateService host, UpdateScreenCache screen, AppUpdateService appUpdates,
        MatOS.Core.Catalog.CatalogService catalog, UpdateBatches batches, HostRestartService restart, NodeService nodes)
    {
        _restart = restart;
        _batches = batches;
        _config = config;
        _self = self;
        _jobs = jobs;
        _db = db;
        _host = host;
        _screen = screen;
        _appUpdates = appUpdates;
        _catalog = catalog;
        _nodes = nodes;
    }

    public sealed class InputModel
    {
        public string? Mode { get; set; } = UpdateMode.Recommended;

        /// <summary>The start of the window (<c>HH:mm</c>); posted only while the mode is not off (a dependent field), so never required by binding.</summary>
        public string? WindowStart { get; set; } = "03:00";

        public bool BackupFirst { get; set; } = true;

        /// <summary>The night installs the updates of this computer and of the nodes too (off unless chosen).</summary>
        public bool HostUpdates { get; set; }

        /// <summary>And restarts a computer when an update needs it (off unless chosen).</summary>
        public bool HostRestart { get; set; }
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    [TempData] public string? StatusMessage { get; set; }

    /// <summary>*Restart…* met tasks that wait or run: the question whether to restart anyway, naming them (<see cref="HostRestartRules.AskMessage"/>).</summary>
    [TempData] public string? RestartAsk { get; set; }

    /// <summary>The tasks the question named (their ids, <see cref="HostRestartRules.SeenValue"/>): Restart anyway sends them back, and a task started since is asked about.</summary>
    [TempData] public string? RestartSeen { get; set; }

    /// <summary>The node the question is about (its id), or null for this computer.</summary>
    [TempData] public string? RestartNode { get; set; }

    /// <summary>The block the question is about (this computer, or the node of <see cref="RestartNode"/>).</summary>
    public HostBlock? RestartAskBlock => RestartNode is { } id && long.TryParse(id, out var node) ? NodeBlocks.FirstOrDefault(b => b.Node == node) : Local;

    /// <summary>MatOS can restart this computer (MatDock answers about it): *Restart this computer…* is offered in its block, always.</summary>
    public bool RestartOffered => Local.RestartOffered;

    /// <summary>The restart only pretends here (Development: MatDock is never asked).</summary>
    public bool RestartSimulated => _host.Simulated;

    public UpdateSettings Settings { get; private set; } = new();

    public string Version => AppVersion.Current;

    /// <summary>The job of a self-update that waits or runs, or null.</summary>
    public Job? Running { get; private set; }

    /// <summary>MatOS is on its way to a new version (the job runs, or the helper has not reported yet): the page waits for it.</summary>
    public bool Restarting => Running is not null || Settings.Pending is not null;

    /// <summary>The last automatic run, for its log.</summary>
    public Job? LastAutomatic { get; private set; }

    public string? HelperLog { get; private set; }

    public DateTime NextWindow => UpdateWindow.NextStart(Settings, DateTime.Now);

    /// <summary>This computer's block: its updates as MatDock answered just now (or the last answer when it did not), what runs for it.</summary>
    public HostBlock Local { get; private set; } = HostBlock.Build(HostTarget.Local, new HostUpdateState(), [], false, false, null, [], false, DateTime.UtcNow);

    /// <summary>A block per node (not this machine), by name; a node that is offline is not asked and says so.</summary>
    public List<HostBlock> NodeBlocks { get; private set; } = [];

    /// <summary>The updates of this computer, as MatDock answered just now (or the last answer when it did not).</summary>
    public HostUpdateState Host => Local.State;

    /// <summary>A check or an install of this computer that waits or runs (its log is the job's), or null.</summary>
    public Job? HostJob => Local.Job;

    /// <summary>Updates are installed on this computer: by a job of this MatOS, one whose end nobody saw yet (MatOS restarted with Docker), or Update all in that part.</summary>
    public bool HostInstalling => Local.Installing;

    /// <summary>The computer restarts: the page waits for it (data-await-restart).</summary>
    public bool HostRestarting => Local.Restarting;

    public bool HostBusy => Local.Busy;

    /// <summary>A job of several updates that waits or runs (*Update all*, the night) will update this computer: it is not offered on its own meanwhile.</summary>
    public bool HostInLine => Local.InLine;

    /// <summary>A job of several updates that waits or runs will update MatOS last: *Update MatOS* waits for it.</summary>
    public bool SelfInLine { get; private set; }

    /// <summary>*Update all* waits or runs (whichever job the page follows): not a second one.</summary>
    public bool UpdateAllActive { get; private set; }

    /// <summary>Why MatOS cannot update this computer, in plain words, or null (<see cref="UpdateBadges.HostReason"/>).</summary>
    public string? HostReason => Local.Reason;

    /// <summary>An app or engine with what was last found about its updates, what the automatic updates do with it, and its state on the page.</summary>
    public sealed record AppRow(InstalledApp App, AppUpdateState? State, string Policy, string Effective, string? Icon, UpdateBadge Badge)
    {
        /// <summary>Something new was found (whatever its choice for the night: off is about the night, this page shows what is there).</summary>
        public bool Pending => State?.Pending == true;

        /// <summary>Its update waits or runs: no second one.</summary>
        public bool Busy => Badge.Key is UpdateBadges.Updating or UpdateBadges.Queued;
    }

    /// <summary>Every installed app and engine, in the order of the night (the engines first).</summary>
    public List<AppRow> Apps { get; private set; } = [];

    /// <summary>The apps that have something new (Update all takes them).</summary>
    public List<AppRow> Waiting => Apps.Where(a => a.Pending).ToList();

    /// <summary>A look for updates of the apps that waits or runs, or null.</summary>
    public Job? AppsCheckJob { get; private set; }

    /// <summary>An update of several apps, *Update all* or the night, that waits or runs (the page follows its log), or null.</summary>
    public Job? BatchJob { get; private set; }

    /// <summary>Which part <see cref="BatchJob"/> is in: <c>apps</c>, <c>nodes</c>, <c>host</c> or <c>matos</c>; null without one.</summary>
    public string? BatchPhase { get; private set; }

    /// <summary>The node <see cref="BatchJob"/> updates now (in its part <c>nodes</c>), or null.</summary>
    public string? BatchNode { get; private set; }

    /// <summary>How far the apps of <see cref="BatchJob"/> are: done, in all, the one now (from its log).</summary>
    public (int Done, int Total, string? Current) AppsProgress { get; private set; }

    /// <summary>Any update or look that waits or runs: the live parts of the page read themselves again.</summary>
    public bool AnyBusy => BatchJob is not null || AppsCheckJob is not null || HostBusy || NodeBlocks.Any(b => b.Busy) || Restarting || Apps.Any(a => a.Busy);

    /// <summary>What *Update all* would do now.</summary>
    public UpdateAllPlan Plan { get; private set; } = new([], false, 0, false, false);

    public UpdateBadge SelfBadge { get; private set; } = new(UpdateBadges.Unknown, string.Empty, string.Empty);

    public UpdateBadge HostBadge => Local.Badge;

    public UpdateBadge AppsBadge { get; private set; } = new(UpdateBadges.Unknown, string.Empty, string.Empty);

    /// <summary>The headline of the summary: updates, else what went wrong, else up to date (<see cref="UpdateAll.Headline"/>).</summary>
    public UpdateHeadline Headline { get; private set; } = new(string.Empty, string.Empty);

    /// <summary>The lines under the headline: what did not work or could not be checked, and where to look (<see cref="UpdateAll.Notes"/>).</summary>
    public List<string> Notes { get; private set; } = [];

    /// <summary>The oldest of the looks (MatOS, each computer MatOS can look at, the apps), or null when one never looked.</summary>
    public DateTime? CheckedAt { get; private set; }

    /// <summary>The apps chosen for *Update selected*.</summary>
    [BindProperty]
    public List<long> Chosen { get; set; } = [];

    /// <summary>The automatic choice of one app (its row's details).</summary>
    [BindProperty]
    public string? Policy { get; set; }

    public async Task OnGetAsync()
    {
        await LoadAsync();
        Input = new InputModel
        {
            Mode = Settings.Chosen ? Settings.EffectiveMode : UpdateMode.Recommended,
            WindowStart = Settings.WindowStart.ToString("HH:mm"),
            BackupFirst = Settings.BackupFirst,
            HostUpdates = Settings.HostUpdates,
            HostRestart = Settings.HostRestart,
        };
    }

    // ------------------------------------------------------------------ the whole page

    /// <summary>*Check now*: MatOS at once (a short look at its registry), this computer, each node MatDock reaches and the apps as jobs.</summary>
    public async Task<IActionResult> OnPostCheckAllAsync()
    {
        await LoadAsync();
        var ct = HttpContext.RequestAborted;
        var said = new List<string>();
        var error = false;
        if (!Restarting)
        {
            var check = await _self.CheckAsync(ct);
            said.Add(check.Error is { } failed ? $"MatOS could not check for a newer version: {failed}" : check.Available ? "A newer MatOS is there." : "MatOS is up to date.");
            error = check.Error is not null;
        }

        var looking = new List<string>();
        foreach (var block in new[] { Local }.Concat(NodeBlocks))
        {
            if (block.Job is null && !block.Restarting && block.State.Reach == HostReach.Ok && block.State.Supported)
            {
                await _jobs.EnqueueAsync(JobKind.Update, HostUpdateService.CheckTitleOf(block.Target), null, HostUpdateService.CheckJob(block.Node), ct);
                looking.Add(block.Target.Words);
            }
        }

        if (AppsCheckJob is null)
        {
            await _jobs.EnqueueAsync(JobKind.Update, AppUpdateService.CheckJobTitle, null, AppUpdateService.CheckJob(), ct);
            looking.Add("the apps");
        }

        if (looking.Count > 0)
        {
            said.Add($"Looking for updates of {Join(looking)}; this can take a minute.");
        }

        StatusMessage = string.Join(" ", said);
        TempData["IsError"] = error;
        return RedirectToPage();
    }

    private static string Join(IReadOnlyList<string> parts)
        => parts.Count <= 1 ? string.Concat(parts) : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];

    /// <summary>*Update all*: one job, the apps first, the nodes, this computer, MatOS last (<see cref="UpdateAll"/>).</summary>
    public async Task<IActionResult> OnPostUpdateAllAsync()
    {
        await LoadAsync();
        if (UpdateAllActive)
        {
            Say("Update all runs already; this page follows it.", true);
        }
        else if (Plan.Empty)
        {
            Say("Nothing to update. Check now looks again.", false);
        }
        else
        {
            var job = await _jobs.EnqueueAsync(JobKind.Update, UpdateAll.JobTitle, null, UpdateAll.Job(Plan, Settings.BackupFirst), HttpContext.RequestAborted);
            _batches.Set(job, Plan.Batch);
            if (Plan.LocksScreen)
            {
                _screen.Invalidate();
            }

            Say($"Updating {UpdateAll.Parts(Plan)}." + (AnyBusy ? " It starts when the task before it is done." : string.Empty), false);
        }

        return RedirectToPage();
    }

    // ------------------------------------------------------------------ MatOS

    public async Task<IActionResult> OnPostUpdateAsync()
    {
        await LoadAsync();
        if (Restarting || SelfInLine)
        {
            Say(Restarting ? "MatOS updates itself already." : "MatOS is updated last by the update that runs now; this page follows it.", true);
        }
        else
        {
            await _jobs.EnqueueAsync(JobKind.Update, AutoUpdate.SelfJobTitle, null, AutoUpdate.Self(), HttpContext.RequestAborted);
            _screen.Invalidate();
        }

        return RedirectToPage(null, null, "upd-matos");
    }

    // ------------------------------------------------------------------ this computer and the nodes

    /// <summary>*Install updates* of this computer (no node) or of a node: a job; only this computer's locks the update screen.</summary>
    public async Task<IActionResult> OnPostHostInstallAsync(long? node)
    {
        await LoadAsync();
        if (BlockOf(node) is not { } block)
        {
            return NotFound();
        }

        if (block.Busy || !block.State.Manageable)
        {
            Say(block.Busy ? $"Something runs on {block.Target.Words} already; wait for it." : $"MatOS cannot install the updates of {block.Target.Words} right now.", true);
        }
        else
        {
            await _jobs.EnqueueAsync(JobKind.Update, HostUpdateService.InstallTitleOf(block.Target), null, HostUpdateService.InstallJob(node), HttpContext.RequestAborted);
            if (block.IsLocal)
            {
                _screen.Invalidate();
            }
        }

        return RedirectToPage(null, null, block.ElementId);
    }

    /// <summary>*Check now* of a node (this computer's is the one on top).</summary>
    public async Task<IActionResult> OnPostHostCheckAsync(long? node)
    {
        await LoadAsync();
        if (BlockOf(node) is not { } block)
        {
            return NotFound();
        }

        if (block.Busy || block.State.Reach != HostReach.Ok || !block.State.Supported)
        {
            Say(block.Busy ? $"Something runs on {block.Target.Words} already; wait for it." : $"MatOS cannot look at the updates of {block.Target.Words} right now.", true);
        }
        else
        {
            await _jobs.EnqueueAsync(JobKind.Update, HostUpdateService.CheckTitleOf(block.Target), null, HostUpdateService.CheckJob(node), HttpContext.RequestAborted);
            Say($"Looking for updates of {block.Target.Words}; this can take a minute.", false);
        }

        return RedirectToPage(null, null, block.ElementId);
    }

    /// <summary>
    /// *Restart this computer…* and *Restart &lt;node&gt;…* (docs/ARCHITECTURE.md "Restart this computer"): refused while its updates are installed; while tasks
    /// wait or run the page asks first, naming them, and <paramref name="seen"/> (the tasks it named) restarts regardless, unless a task started since. For this
    /// computer the update screen then locks every page until it is back; a node locks nothing (MatOS stays) and its block says it restarts.
    /// </summary>
    public async Task<IActionResult> OnPostHostRestartAsync(string? seen, long? node)
    {
        var answer = await _restart.RestartAsync(HostRestartRules.ParseSeen(seen), HttpContext.RequestAborted, node);
        var anchor = node is { } id ? $"upd-node-{id}" : "upd-host";
        switch (answer.Outcome)
        {
            case HostRestartOutcome.Started:
                Say(answer.Message, false);
                break;
            case HostRestartOutcome.AskFirst:
                RestartAsk = answer.Message;
                RestartSeen = HostRestartRules.SeenValue(answer.Jobs);
                RestartNode = node?.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return RedirectToPage();
            default:
                Say(answer.Outcome != HostRestartOutcome.Refused ? answer.Message
                    : node is null ? $"This computer was not restarted: {answer.Message}" : $"Not restarted: {answer.Message}", true);
                break;
        }

        return RedirectToPage(null, null, anchor);
    }

    private HostBlock? BlockOf(long? node) => node is null ? Local : NodeBlocks.FirstOrDefault(b => b.Node == node);

    // ------------------------------------------------------------------ the apps

    /// <summary>*Update* of one app: every installed app, whatever the last look found (<see cref="AppUpdateRules.Request"/>).</summary>
    public async Task<IActionResult> OnPostAppUpdateAsync(long id)
    {
        await LoadAsync();
        await UpdateAppsAsync([id]);
        return RedirectToPage(null, null, "upd-apps");
    }

    /// <summary>*Update selected*: the chosen apps, one job, one after the other.</summary>
    public async Task<IActionResult> OnPostAppsUpdateAsync()
    {
        await LoadAsync();
        if (Chosen.Count == 0)
        {
            Say("Choose the apps to update first.", true);
        }
        else
        {
            await UpdateAppsAsync(Chosen);
        }

        return RedirectToPage(null, null, "upd-apps");
    }

    /// <summary>*Check this app* in the details of its row.</summary>
    public async Task<IActionResult> OnPostAppCheckAsync(long id)
    {
        await LoadAsync();
        if (Apps.FirstOrDefault(a => a.App.Id == id) is not { } row)
        {
            return NotFound();
        }

        await _jobs.EnqueueAsync(JobKind.Update, AppUpdateService.CheckJobTitle, row.App, AppUpdateService.CheckJob([id]), HttpContext.RequestAborted);
        Say($"Looking for updates of {row.App.Name}.", false);
        return RedirectToPage(null, null, "upd-apps");
    }

    /// <summary>What the automatic updates do with one app (<see cref="AppUpdatePolicy"/>).</summary>
    public async Task<IActionResult> OnPostAppPolicyAsync(long id)
    {
        await LoadAsync();
        if (Apps.FirstOrDefault(a => a.App.Id == id) is not { } row)
        {
            return NotFound();
        }

        await _appUpdates.SetPolicyAsync(id, Policy, HttpContext.RequestAborted);
        Say($"{row.App.Name}: {AppUpdatePolicy.Label(Policy)}.", false);
        return RedirectToPage(null, null, "upd-apps");
    }

    private async Task UpdateAppsAsync(IReadOnlyCollection<long> requested)
    {
        var busy = Apps.Where(a => a.Busy).Select(a => a.App.Id).ToHashSet();
        var (take, left) = AppUpdateRules.Request(Apps.Select(a => a.App.Id).ToList(), requested, busy);
        var names = Apps.ToDictionary(a => a.App.Id, a => a.App.Name);
        var later = AnyBusy ? " It starts when the task before it is done." : string.Empty;
        var ct = HttpContext.RequestAborted;
        if (take.Count == 1)
        {
            // One app is the app's own job, as on its page: the app's page and the Apps list see that it updates.
            var app = Apps.First(a => a.App.Id == take[0]).App;
            await _jobs.EnqueueAsync(JobKind.Update, $"Update {app.Name}", app, AppJobs.Update(app.Id, Settings.BackupFirst), ct);
            Say($"Updating {app.Name}." + later, false);
        }
        else if (take.Count > 1)
        {
            var job = await _jobs.EnqueueAsync(JobKind.Update, AppUpdateService.UpdateJobTitle, null, AppUpdateService.UpdateJob(take, Settings.BackupFirst), ct);
            _batches.Set(job, new UpdateBatch(take));
            Say($"Updating {take.Count} apps." + later, false);
        }

        if (left.Count > 0)
        {
            Say((take.Count > 0 ? StatusMessage + " " : string.Empty) + $"{string.Join(", ", left.Select(id => names[id]))} {(left.Count == 1 ? "is" : "are")} updating already.", take.Count == 0);
        }
        else if (take.Count == 0)
        {
            Say("That app is not installed (any more).", true);
        }
    }

    // ------------------------------------------------------------------ the automatic updates

    public async Task<IActionResult> OnPostAsync()
    {
        var mode = UpdateMode.Normalize(Input.Mode);
        if (mode is null)
        {
            ModelState.AddModelError("Input.Mode", "Please choose what is updated automatically.");
        }

        // Off hides the time and the backup (they post nothing): they keep what they were.
        TimeOnly? start = null;
        if (mode is not null && mode != UpdateMode.Off)
        {
            if (TimeOnly.TryParseExact(Input.WindowStart?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], out var parsed))
            {
                start = parsed;
            }
            else
            {
                ModelState.AddModelError("Input.WindowStart", "Please enter a time like 03:00.");
            }
        }

        if (!ModelState.IsValid)
        {
            await LoadAsync();
            return Page();
        }

        await _config.UpdateAsync(c =>
        {
            c.Updates.Mode = mode;
            if (start is { } time)
            {
                c.Updates.WindowStartMinute = time.Hour * 60 + time.Minute;
                c.Updates.BackupFirst = Input.BackupFirst;
                c.Updates.HostUpdates = Input.HostUpdates;
                c.Updates.HostRestart = Input.HostUpdates && Input.HostRestart;
            }
        }, HttpContext.RequestAborted);
        StatusMessage = "Automatic updates saved.";
        return RedirectToPage(null, null, "upd-auto");
    }

    /// <summary>The automatic updates in one line, for the folded block: <c>Apps and engines, from 03:00</c>.</summary>
    public string AutoSummary => !Settings.Chosen ? "Not chosen yet"
        : Settings.EffectiveMode switch
        {
            UpdateMode.All => $"Everything, from {Settings.WindowStart:HH:mm}",
            UpdateMode.Apps => $"Apps and engines, from {Settings.WindowStart:HH:mm}",
            _ => "Off",
        };

    private void Say(string message, bool error)
    {
        StatusMessage = message;
        TempData["IsError"] = error;
    }

    private async Task LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        var now = DateTime.UtcNow;
        await _self.TakeOverResultAsync(ct);
        // An app built on this machine is never "Could not check": its kept state is put right before anything reads it (AppUpdateState.BuiltHere).
        await _appUpdates.KeepBuiltHereAsync(ct);
        // MatDock's answer about this computer and each node first (one after the other; a node that is offline is not asked): it is kept in the settings,
        // which Update all decides from.
        var host = await _host.ReadAsync(ct);
        var nodes = await _nodes.ListAsync(ct);
        var nodeStates = await _host.ReadNodesAsync(nodes, ct);
        Settings = (await _config.GetAsync(ct)).Updates;
        Settings.Host = host;
        LastAutomatic = await _db.Jobs.AsNoTracking().Where(j => j.Title == AutoUpdate.JobTitle).OrderByDescending(j => j.Id).FirstOrDefaultAsync(ct);
        HelperLog = Settings.Last is not null ? _self.ReadHelperLog() : null;

        // Every update and look that waits or runs: one query, sorted out here.
        var active = await _db.Jobs.AsNoTracking()
            .Where(j => j.Kind == JobKind.Update && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running))
            .OrderByDescending(j => j.Id).ToListAsync(ct);
        Running = active.FirstOrDefault(j => j.Title == AutoUpdate.SelfJobTitle);
        AppsCheckJob = active.FirstOrDefault(j => j.Title == AppUpdateService.CheckJobTitle && j.AppId is null);
        var checkingOne = active.Where(j => j.Title == AppUpdateService.CheckJobTitle && j.AppId is not null).Select(j => j.AppId!.Value).ToHashSet();
        var batchJobs = active.Where(j => j.AppId is null && j.Title is AppUpdateService.UpdateJobTitle or UpdateAll.JobTitle or AutoUpdate.JobTitle).ToList();
        UpdateAllActive = batchJobs.Any(j => j.Title == UpdateAll.JobTitle);
        BatchJob = batchJobs.OrderBy(j => j.Status == JobStatus.Running ? 0 : 1).FirstOrDefault();
        var installed = (await _appUpdates.InstalledAsync(ct)).Where(a => a.Lifecycle == AppLifecycle.Installed).ToList();
        string? current = null;
        var started = new HashSet<string>(StringComparer.Ordinal);
        var nodesStarted = new List<string>();
        if (BatchJob is { Status: JobStatus.Running } batch)
        {
            var log = (await _jobs.ReadLogAsync(batch.Id, 0, ct))?.Text ?? string.Empty;
            AppsProgress = AppUpdateRules.Progress(log);
            BatchPhase = batch.Title == AppUpdateService.UpdateJobTitle ? "apps" : UpdateAll.Phase(log);
            current = BatchPhase == "apps" ? AppsProgress.Current : null;
            started.UnionWith(AppUpdateRules.Started(log));
            nodesStarted = UpdateAll.NodesStarted(log);
            BatchNode = BatchPhase == "nodes" ? nodesStarted.LastOrDefault() : null;
        }
        else if (BatchJob is not null)
        {
            BatchPhase = "apps";
        }

        // What the jobs of several updates still have to do (UpdateBatches): every app of a job that waits; of the one that runs, the apps it has not begun yet
        // (none once it is past its apps), each node before its part, this computer before its part, MatOS before its part. None of it is offered a second time
        // meanwhile.
        var inLine = new HashSet<long>();
        var nodesInLine = new HashSet<long>();
        var hostInLine = false;
        foreach (var job in batchJobs)
        {
            if (_batches.Get(job.Id) is not { } parts)
            {
                continue;
            }

            var running = job.Status == JobStatus.Running && job.Id == BatchJob?.Id;
            var phase = running ? BatchPhase : null;
            if (!running || phase == "apps")
            {
                inLine.UnionWith(parts.Apps.Where(id => !running || installed.FirstOrDefault(a => a.Id == id) is not { } app || !started.Contains(app.Name)));
            }

            foreach (var id in parts.NodeIds)
            {
                var name = nodeStates.FirstOrDefault(n => n.Node.Id == id).Node?.Name;
                if (phase is null or "apps" || (phase == "nodes" && name is not null && !nodesStarted.Contains(name)))
                {
                    nodesInLine.Add(id);
                }
            }

            hostInLine |= parts.Host && phase is null or "apps" or "nodes";
            SelfInLine |= parts.Self && phase is not "matos";
        }

        var simulated = _host.Simulated;
        Local = HostBlock.Build(HostTarget.Local, host, active, hostInLine, BatchPhase == "host", await LastInstallAsync(HostTarget.Local, ct), [], simulated, now);
        var appsByNode = installed.Where(a => a.NodeId is not null).GroupBy(a => a.NodeId!.Value).ToDictionary(g => g.Key, g => g.Select(a => a.Name).Order(StringComparer.OrdinalIgnoreCase).ToList());
        NodeBlocks = [];
        foreach (var (node, state) in nodeStates)
        {
            var target = HostTarget.Of(node);
            NodeBlocks.Add(HostBlock.Build(target, state, active, nodesInLine.Contains(node.Id), BatchPhase == "nodes" && BatchNode == node.Name,
                await LastInstallAsync(target, ct), appsByNode.GetValueOrDefault(node.Id) ?? [], simulated, now));
        }

        var own = active.Where(j => j.AppId is not null && j.Title != AppUpdateService.CheckJobTitle).GroupBy(j => j.AppId!.Value).ToDictionary(g => g.Key, g => g.Any(j => j.Status == JobStatus.Running));
        var checking = AppsCheckJob is not null;
        Apps = installed
            .Select(a =>
            {
                var state = Settings.Apps.GetValueOrDefault(AppUpdatePolicy.Key(a.Id));
                var effective = AppUpdatePolicy.Effective(Settings, a.Id);
                var updating = (own.TryGetValue(a.Id, out var running) && running) || (current is not null && current == a.Name);
                var queued = !updating && (own.ContainsKey(a.Id) || inLine.Contains(a.Id));
                // Check now looks at the apps that are looked for (not off); Check this app at that one, off or not.
                var looking = (checking && effective != AppUpdatePolicy.Off) || checkingOne.Contains(a.Id);
                return new AppRow(a, state, AppUpdatePolicy.Normalize(Settings.AppPolicies.GetValueOrDefault(AppUpdatePolicy.Key(a.Id))), effective,
                    _catalog.Get(a.CatalogId)?.Icon, UpdateBadges.ForApp(state, effective, updating, queued, looking));
            })
            .ToList();

        SelfBadge = UpdateBadges.ForSelf(Settings, Running is not null || BatchPhase == "matos", SelfInLine);
        var badges = Apps.Select(a => a.Badge).ToList();
        AppsBadge = UpdateBadges.ForApps(badges, checking, Settings.AppsCheckedAt is not null);
        Plan = UpdateAll.Plan(new UpdateAllInput
        {
            Installed = Apps.Select(a => a.App.Id).ToList(),
            Settings = Settings,
            BusyApps = Apps.Where(a => a.Busy).Select(a => a.App.Id).ToHashSet(),
            HostBusy = HostBusy,
            SelfBusy = Restarting || SelfInLine || BatchPhase == "matos",
            Nodes = NodeBlocks.Select(b => new UpdateAllNodeInput(b.Node!.Value, b.Target.Name, b.Target.Online, b.State, b.Busy)).ToList(),
        });
        var summaries = NodeBlocks.Select(b => b.Summary).ToList();
        Headline = UpdateAll.Headline(Plan, SelfBadge, HostBadge, AppsBadge, summaries);
        Notes = UpdateAll.Notes(Plan, SelfBadge, HostBadge, badges.Count(b => b.Key == UpdateBadges.Failed), badges.Count(b => b.Key == UpdateBadges.Unsure), HostReason, summaries);
        // A computer counts only when MatOS can look at it at all.
        var looks = new List<DateTime?> { Settings.Check?.CheckedAt, Settings.AppsCheckedAt };
        foreach (var block in new[] { Local }.Concat(NodeBlocks).Where(b => b.State.Reach == HostReach.Ok && b.State.Supported))
        {
            looks.Add(block.State.CheckedAt);
        }

        CheckedAt = looks.Any(l => l is null) ? null : looks.Min();
        var live = AnyBusy ? "3000" : null;
        foreach (var block in new[] { Local }.Concat(NodeBlocks))
        {
            block.Live = live;
        }
    }

    /// <summary>The last install of a computer that ended (its log), unless one waits or runs.</summary>
    private async Task<Job?> LastInstallAsync(HostTarget target, CancellationToken ct)
    {
        var title = HostUpdateService.InstallTitleOf(target);
        return await _db.Jobs.AsNoTracking().Where(j => j.Title == title && j.Status != JobStatus.Queued && j.Status != JobStatus.Running)
            .OrderByDescending(j => j.Id).FirstOrDefaultAsync(ct);
    }
}
