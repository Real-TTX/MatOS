using MatOS.Core.Backups;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Web.Controls;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// The backups like Synology's Hyper Backup (docs/ARCHITECTURE.md "Backup tasks"): a strip of what is protected on top, then one card per task (a plan, and
/// the backups by hand) with its state, its last and next run, its rhythm, its target and its size; Back up now and Restore on each. Every backup is on
/// /Backups/History, the places on /Backups/Targets.
/// </summary>
public class IndexModel : PageModel
{
    private readonly BackupHub _backups;
    private readonly JobService _jobs;

    public IndexModel(BackupHub backups, JobService jobs)
    {
        _backups = backups;
        _jobs = jobs;
    }

    public BackupBoard Board { get; private set; } = null!;

    /// <summary>The target a plan of one click would use (the default one, else the first); null without targets.</summary>
    public BackupTarget? QuickTarget => Board.Targets.FirstOrDefault();

    /// <summary>A task runs: the page looks again every few seconds.</summary>
    public bool AnyRunning => Board.Tasks.Any(t => t.State == TaskState.Running);

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public TabBarModel Tabs => TabsFor("tasks");

    /// <summary>The tabs of the backups: the tasks, every backup, the targets.</summary>
    public static TabBarModel TabsFor(string active) => new()
    {
        Tabs =
        [
            new TabItem { Title = "Tasks", Href = "/Backups", Icon = "save", Active = active == "tasks" },
            new TabItem { Title = "All backups", Href = "/Backups/History", Icon = "archive", Active = active == "history" },
            new TabItem { Title = "Targets", Href = "/Backups/Targets", Icon = "hard-drive", Active = active == "targets" },
        ],
    };

    public async Task OnGetAsync()
        => Board = await BackupBoard.LoadAsync(HttpContext.RequestServices, HttpContext.RequestAborted);

    /// <summary>Back up now: a job runs the plan (also a paused one) and shows its log.</summary>
    public async Task<IActionResult> OnPostRunAsync(string id)
    {
        var plan = await _backups.GetPlanAsync(id, HttpContext.RequestAborted);
        if (plan is null)
        {
            return NotFound();
        }

        var jobId = await _jobs.EnqueueAsync(JobKind.Backup, $"Run the backup plan {plan.Name}", null, AppJobs.RunPlan(plan.Id), HttpContext.RequestAborted);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    /// <summary>The plan of one click: all apps every night to the target.</summary>
    public async Task<IActionResult> OnPostNightlyAsync(string? zone)
    {
        var problem = await BackupPlans.MakeNightlyAsync(HttpContext.RequestServices, zone, HttpContext.RequestAborted);
        StatusMessage = problem ?? "All apps are backed up every night now.";
        IsError = problem is not null;
        return RedirectToPage();
    }

    /// <summary>The old address of a download (before the history had its own page).</summary>
    public IActionResult OnGetDownload(string id) => RedirectToPage("/Backups/History", "Download", new { id });
}
