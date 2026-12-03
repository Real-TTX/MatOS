using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using MatOS.Core.Backups;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Setup;
using MatOS.Core.Volumes;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// Makes or changes a backup task (a plan) in a wizard (docs/ARCHITECTURE.md "Backup tasks"): 1 what (all apps, chosen apps, chosen volumes), 2 where (this machine
/// or a target), 3 when (a preset in words, by hand only, or cron), 4 how long (Smart recycle, tiers of my own, the last N), 5 the summary with the name.
/// </summary>
public class PlanModel : PageModel
{
    private readonly BackupHub _backups;
    private readonly MatOSDbContext _db;
    private readonly BackupTargetService _targets;
    private readonly VolumeService _volumes;
    private readonly SystemConfigService _config;

    public PlanModel(BackupHub backups, MatOSDbContext db, BackupTargetService targets, VolumeService volumes, SystemConfigService config)
    {
        _backups = backups;
        _db = db;
        _targets = targets;
        _volumes = volumes;
        _config = config;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public List<InstalledApp> Apps { get; private set; } = new();

    /// <summary>The volumes a plan can back up (this machine); empty when the engine has none to offer.</summary>
    public List<VolumeView> Volumes { get; private set; } = new();

    public List<BackupTarget> Targets { get; private set; } = new();

    public bool IsEdit => !string.IsNullOrEmpty(Input.Id);

    /// <summary>The zone the times are of, for the form (the plan's, else the browser's when it is known).</summary>
    public string ZoneLabel => string.IsNullOrEmpty(Input.TimeZone) ? "the time zone of your browser" : Input.TimeZone;

    [TempData] public string? StatusMessage { get; set; }

    /// <summary>The summary of the last step as the server writes it (js/backups.js keeps it in step with the fields).</summary>
    public (string What, string Where, string When, string Keep) Summary
    {
        get
        {
            var chosen = string.Join(", ", Input.Apps.Select(slug => Apps.FirstOrDefault(a => a.Slug == slug)?.Name ?? slug).Concat(Input.Volumes));
            var what = Input.What != "chosen" ? "All apps, also the ones installed later" : chosen.Length > 0 ? chosen : "Nothing chosen yet";
            var where = Targets.FirstOrDefault(t => Value(t.Id) == Input.Target)?.Name ?? "This machine";
            var minute = TimeSpan.TryParse(Input.Time, CultureInfo.InvariantCulture, out var time) ? (int)time.TotalMinutes : 3 * 60;
            var when = new PlanWhen(Input.Repeat, minute, Input.Weekday, Input.DayOfMonth, Input.Cron).Describe();
            var keep = KeepOf(Input).Describe();
            return (what, where, when, Input.KeepMode is "last" or "tiers" ? keep : "Smart recycle: " + char.ToLowerInvariant(keep[0]) + keep[1..]);
        }
    }

    public class InputModel
    {
        /// <summary><c>&lt;engine&gt;:&lt;id&gt;</c> of an existing plan; empty for a new one.</summary>
        public string? Id { get; set; }

        [StringLength(200, ErrorMessage = "The name is at most 200 characters.")]
        public string? Name { get; set; }

        /// <summary><c>all</c>: every app, also those installed later; <c>chosen</c>: the apps and volumes ticked below.</summary>
        public string What { get; set; } = "all";

        public List<string> Apps { get; set; } = new();

        public List<string> Volumes { get; set; } = new();

        public PlanRepeat Repeat { get; set; } = PlanRepeat.Daily;

        public string Time { get; set; } = "03:00";

        public DayOfWeek Weekday { get; set; } = DayOfWeek.Sunday;

        [Range(1, 28, ErrorMessage = "Choose a day from 1 to 28.")]
        public int DayOfMonth { get; set; } = 1;

        public string? Cron { get; set; }

        /// <summary>The IANA zone of the times (the browser fills it in for a new plan).</summary>
        public string? TimeZone { get; set; }

        /// <summary><c>smart</c>: Smart recycle (<see cref="PlanKeep.Tiers"/>); <c>tiers</c>: daily, weekly, monthly as chosen; <c>last</c>: the last N.</summary>
        public string KeepMode { get; set; } = "smart";

        [Range(1, PlanKeep.Max, ErrorMessage = "Keep between 1 and 1000.")]
        public int KeepLast { get; set; } = 7;

        [Range(0, PlanKeep.Max, ErrorMessage = "Between 0 and 1000.")]
        public int KeepDaily { get; set; } = 7;

        [Range(0, PlanKeep.Max, ErrorMessage = "Between 0 and 1000.")]
        public int KeepWeekly { get; set; } = 4;

        [Range(0, PlanKeep.Max, ErrorMessage = "Between 0 and 1000.")]
        public int KeepMonthly { get; set; } = 6;

        /// <summary>"0" this machine, else a target's id.</summary>
        public string Target { get; set; } = "0";

        public bool StopApps { get; set; } = true;

        public bool Enabled { get; set; } = true;
    }

    /// <summary>The key of the form kept while a target is added (<see cref="OnPostAddTargetAsync"/>), read once when the wizard comes back.</summary>
    private const string DraftKey = "BackupTaskDraft";

    /// <summary>
    /// <paramref name="app"/>: a new task for that app (the tab Backups of an app offers it). <paramref name="draft"/>: back from "Add a target", the form as it
    /// was (<paramref name="target"/> the target just made, chosen).
    /// </summary>
    public async Task<IActionResult> OnGetAsync(string? id, long? target, string? app, bool draft = false)
    {
        await LoadAsync();
        var keptForm = draft && TempData[DraftKey] is string kept ? JsonSerializer.Deserialize<InputModel>(kept) : null;
        if (keptForm is not null)
        {
            Input = keptForm;
            StartStep = 2;
        }
        else if (!string.IsNullOrEmpty(id))
        {
            var plan = await _backups.GetPlanAsync(id, HttpContext.RequestAborted);
            if (plan is null || !plan.Ours)
            {
                return NotFound();
            }

            Input = FromPlan(plan);
        }
        else
        {
            var defaults = (await _config.GetAsync(HttpContext.RequestAborted)).Backups;
            Input.StopApps = defaults.StopContainers;
            Input.Target = Value(Targets.FirstOrDefault(t => t.IsDefault)?.Id);
            if (app is not null && Apps.Any(a => a.Slug == app))
            {
                Input.What = "chosen";
                Input.Apps = [app];
            }

            await FitDefaultsAsync();
        }

        // The kept form is gone (read already, or its cookie expired): the wizard says so and starts from the task or the defaults.
        DraftLost = draft && keptForm is null;

        if (IsEdit && keptForm is not null)
        {
            // a draft of an edited task keeps its id; it must still be one of MatOS's own
            if (await _backups.GetPlanAsync(Input.Id!, HttpContext.RequestAborted) is not { Ours: true })
            {
                return NotFound();
            }
        }

        // Back from "Add a target": the new one is chosen.
        if (target is { } made && Targets.Any(t => t.Id == made))
        {
            Input.Target = Value(made);
        }

        return Page();
    }

    /// <summary>
    /// The defaults of a new task fitted to where it will run: Smart recycle and a target need the backup engine; a task of an app MatOS runs itself (MatDock
    /// among them), or with an older engine, keeps the last N, and on this machine for MatOS's own runner.
    /// </summary>
    private async Task FitDefaultsAsync()
    {
        var what = Input.What == "chosen" ? new PlanWhat(false, Input.Apps, []) : PlanWhat.Everything;
        var probe = new PlanInput { Name = "probe", What = what, Keep = PlanKeep.Tiers, TargetId = BackupDestination.Parse(Input.Target).TargetId };
        if (await _backups.CannotSaveAsync(probe, Apps, HttpContext.RequestAborted) is null)
        {
            return;
        }

        Input.KeepMode = "last";
        probe.Keep = PlanKeep.LastOf(Input.KeepLast);
        if (await _backups.CannotSaveAsync(probe, Apps, HttpContext.RequestAborted) is not null)
        {
            Input.Target = "0";
        }
    }

    /// <summary>The step the wizard opens on (0: the toolkit's choice: the first, the summary of an edited task, a step with an error).</summary>
    public int StartStep { get; private set; }

    /// <summary>Back from "Add a target" without the form that was kept: what was chosen before has to be chosen again.</summary>
    public bool DraftLost { get; private set; }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        var existing = IsEdit ? await OwnPlanAsync() : null;
        if (IsEdit && existing is null)
        {
            return NotFound();
        }

        var input = ToPlanInput();

        // A task keeps its name: its versions and its log are found by it (BackupTasks.Belongs), and the engine knows a schedule only by its name.
        if (existing is not null)
        {
            input.Name = existing.Name;
            Input.Name = existing.Name;
        }
        else
        {
            // A new task has a name of its own: MatDock replaces a schedule of the same name, and the backups of a task of that name would become its own.
            var taken = await Support.BackupPlans.TakenNamesAsync(_backups, HttpContext.RequestAborted);
            if (string.IsNullOrWhiteSpace(Input.Name))
            {
                input.Name = Support.BackupPlans.Free(input.Name, taken);
            }
            else if (taken.Contains(input.Name))
            {
                ModelState.AddModelError("Input.Name", $"A task, or the backups of one, already has the name {input.Name}: please choose another.");
            }
        }

        if (ModelState.IsValid && await _backups.CannotSaveAsync(input, Apps, HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError(string.Empty, problem);
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        try
        {
            await _backups.SavePlanAsync(input, Apps, HttpContext.RequestAborted);
            HttpContext.RequestServices.GetRequiredService<GettingStartedService>().Forget();
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            ModelState.AddModelError(string.Empty, ex is InvalidOperationException ioe ? BackupTargetService.Reason(ioe) : ex.Message);
            return Page();
        }

        StatusMessage = $"The task {input.Name} was saved.";
        return RedirectToPage("/Backups/Index");
    }

    /// <summary>"Add a target" in step 2: the form is kept for one request and the target editor comes back to the wizard with it.</summary>
    public async Task<IActionResult> OnPostAddTargetAsync()
    {
        if (IsEdit && await OwnPlanAsync() is null)
        {
            return NotFound();
        }

        ModelState.Clear();
        TempData[DraftKey] = JsonSerializer.Serialize(Input);
        var back = "/Backups/Plan?draft=true" + (IsEdit ? "&id=" + Uri.EscapeDataString(Input.Id!) : "");
        return Redirect("/Backups/TargetEdit?returnUrl=" + Uri.EscapeDataString(back));
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!string.IsNullOrEmpty(Input.Id))
        {
            if (await OwnPlanAsync() is null)
            {
                return NotFound();
            }

            await _backups.DeletePlanAsync(Input.Id, HttpContext.RequestAborted);
            StatusMessage = "The task was deleted. Its backups are kept.";
        }

        return RedirectToPage("/Backups/Index");
    }

    /// <summary>The plan of the posted id when MatOS made it; null for one set up outside MatOS (it is only changed and deleted where it was made).</summary>
    private async Task<BackupPlan?> OwnPlanAsync()
        => await _backups.GetPlanAsync(Input.Id!, HttpContext.RequestAborted) is { Ours: true } plan ? plan : null;

    /// <summary>The form as a plan; a time that cannot be read is an error of its field. A blank name is made from what and when.</summary>
    private PlanInput ToPlanInput()
    {
        var minute = 3 * 60;
        if (Input.Repeat is PlanRepeat.Daily or PlanRepeat.Weekly or PlanRepeat.Monthly)
        {
            if (TimeSpan.TryParse(Input.Time, CultureInfo.InvariantCulture, out var time) && time >= TimeSpan.Zero && time < TimeSpan.FromDays(1))
            {
                minute = (int)time.TotalMinutes;
            }
            else
            {
                ModelState.AddModelError("Input.Time", "Please enter a time like 03:00.");
            }
        }

        if (Input.Repeat == PlanRepeat.Cron && PlanWhen.CronProblem(Input.Cron) is { } cron)
        {
            ModelState.AddModelError("Input.Cron", cron);
        }

        var all = Input.What != "chosen";
        var what = new PlanWhat(all, all ? [] : Input.Apps.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList(),
            Input.Volumes.Where(VolumePaths.IsVolumeName).Where(v => !Volumes.Any(x => x.Name == v && IsShare(x))).Distinct().ToList());
        if (all)
        {
            what = what with { Volumes = [] };
        }
        else if (what.IsEmpty)
        {
            ModelState.AddModelError("Input.What", "Tick at least one app or volume, or choose All apps.");
        }

        var when = new PlanWhen(Input.Repeat, minute, Input.Weekday, Input.DayOfMonth, Input.Repeat == PlanRepeat.Cron ? Input.Cron?.Trim() : null,
            Support.BackupPlans.Zone(Input.TimeZone));
        var keep = KeepOf(Input);
        var name = string.IsNullOrWhiteSpace(Input.Name) ? PlanInput.SuggestName(what, when, slug => Apps.FirstOrDefault(a => a.Slug == slug)?.Name ?? slug) : Input.Name.Trim();
        return new PlanInput
        {
            Id = Input.Id,
            Name = name,
            What = what,
            When = when,
            Keep = keep,
            TargetId = BackupDestination.Parse(Input.Target).TargetId,
            StopApps = Input.StopApps,
            Enabled = Input.Enabled,
        };
    }

    /// <summary>A plan as the form shows it.</summary>
    public static InputModel FromPlan(BackupPlan plan) => new()
    {
        Id = plan.Id,
        Name = plan.Name,
        What = plan.What.AllApps ? "all" : "chosen",
        Apps = plan.What.Apps.ToList(),
        Volumes = plan.What.Volumes.ToList(),
        Repeat = plan.When.Repeat,
        Time = PlanWhen.Clock(plan.When.MinuteOfDay),
        Weekday = plan.When.Weekday,
        DayOfMonth = plan.When.DayOfMonth,
        Cron = plan.When.Repeat == PlanRepeat.Cron ? plan.When.Cron : null,
        TimeZone = plan.When.IsUtc ? "UTC" : plan.When.TimeZone,
        KeepMode = plan.Keep == PlanKeep.Tiers ? "smart" : plan.Keep.Tiered ? "tiers" : "last",
        KeepLast = Math.Max(plan.Keep.Last, 1),
        KeepDaily = plan.Keep.Tiered ? plan.Keep.Daily : 7,
        KeepWeekly = plan.Keep.Tiered ? plan.Keep.Weekly : 4,
        KeepMonthly = plan.Keep.Tiered ? plan.Keep.Monthly : 6,
        Target = Value(plan.TargetId),
        StopApps = plan.StopApps,
        Enabled = plan.Enabled,
    };

    private async Task LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        Apps = await _db.InstalledApps.AsNoTracking().Where(a => a.Lifecycle == AppLifecycle.Installed).OrderBy(a => a.Name).ToListAsync(ct);
        Targets = await _targets.ListAsync(ct);
        try
        {
            Volumes = await _volumes.IsAvailableAsync(ct) ? await _volumes.ListAsync(sizes: false, ct) : [];
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            Volumes = [];
        }
    }

    /// <summary>What the form keeps: Smart recycle, the tiers as typed, or the last N.</summary>
    public static PlanKeep KeepOf(InputModel input) => input.KeepMode switch
    {
        "last" => PlanKeep.LastOf(input.KeepLast),
        "tiers" => new PlanKeep(0, input.KeepDaily, input.KeepWeekly, input.KeepMonthly),
        _ => PlanKeep.Tiers,
    };

    private static string Value(long? id) => id?.ToString(CultureInfo.InvariantCulture) ?? "0";

    /// <summary>A volume on a network share: its data is kept elsewhere, the engine leaves it out of a backup, so a task does not offer it.</summary>
    public static bool IsShare(VolumeView volume) => volume.Kind is VolumeKind.Smb or VolumeKind.Nfs;

    /// <summary>
    /// The mark of a field the server found wrong (<c>is-invalid</c>), so the toolkit's wizard opens on the step that holds it (it looks for the mark), and
    /// its message is seen; empty when the field is right.
    /// </summary>
    public string Invalid(string key) => ModelState.TryGetValue(key, out var entry) && entry.Errors.Count > 0 ? "is-invalid" : string.Empty;
}
