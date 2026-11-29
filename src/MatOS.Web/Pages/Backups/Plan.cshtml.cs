using System.ComponentModel.DataAnnotations;
using System.Globalization;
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
/// Makes or changes a backup plan in one guided form (docs/ARCHITECTURE.md "Backup plans"): 1 what (all apps, chosen apps, chosen volumes), 2 when (a preset in
/// words, by hand only, or cron) and what is kept, 3 where (this machine or a target).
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

        /// <summary><c>last</c>: the last N; <c>tiers</c>: daily, weekly, monthly.</summary>
        public string KeepMode { get; set; } = "tiers";

        [Range(1, PlanKeep.Max, ErrorMessage = "Keep between 1 and 1000.")]
        public int KeepLast { get; set; } = 7;

        [Range(0, PlanKeep.Max, ErrorMessage = "Between 0 and 1000.")]
        public int KeepDaily { get; set; } = 7;

        [Range(0, PlanKeep.Max, ErrorMessage = "Between 0 and 1000.")]
        public int KeepWeekly { get; set; } = 4;

        [Range(0, PlanKeep.Max, ErrorMessage = "Between 0 and 1000.")]
        public int KeepMonthly { get; set; }

        /// <summary>"0" this machine, else a target's id.</summary>
        public string Target { get; set; } = "0";

        public bool StopApps { get; set; } = true;

        public bool Enabled { get; set; } = true;
    }

    public async Task<IActionResult> OnGetAsync(string? id, long? target)
    {
        await LoadAsync();
        if (!string.IsNullOrEmpty(id))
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
        }

        // Back from "Add a target": the new one is chosen.
        if (target is { } made && Targets.Any(t => t.Id == made))
        {
            Input.Target = Value(made);
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await LoadAsync();
        var input = ToPlanInput();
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

        StatusMessage = $"The plan {input.Name} was saved.";
        return RedirectToPage("/Backups/Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!string.IsNullOrEmpty(Input.Id))
        {
            await _backups.DeletePlanAsync(Input.Id, HttpContext.RequestAborted);
            StatusMessage = "The plan was deleted. Its backups are kept.";
        }

        return RedirectToPage("/Backups/Index");
    }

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
            Input.Volumes.Where(VolumePaths.IsVolumeName).Distinct().ToList());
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
        var keep = Input.KeepMode == "last" ? PlanKeep.LastOf(Input.KeepLast) : new PlanKeep(0, Input.KeepDaily, Input.KeepWeekly, Input.KeepMonthly);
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
        KeepMode = plan.Keep.Tiered ? "tiers" : "last",
        KeepLast = Math.Max(plan.Keep.Last, 1),
        KeepDaily = plan.Keep.Tiered ? plan.Keep.Daily : 7,
        KeepWeekly = plan.Keep.Tiered ? plan.Keep.Weekly : 4,
        KeepMonthly = plan.Keep.Tiered ? plan.Keep.Monthly : 0,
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

    private static string Value(long? id) => id?.ToString(CultureInfo.InvariantCulture) ?? "0";
}
