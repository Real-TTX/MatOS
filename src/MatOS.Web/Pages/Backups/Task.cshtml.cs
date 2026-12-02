using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Web.Controls;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// One backup task, like a task of Hyper Backup (docs/ARCHITECTURE.md "Backup tasks"): its head with Back up now, Restore, Edit and a menu (Pause, Delete), and
/// the tabs Overview (its state and a chart of its runs and their sizes), Versions (the version browser: an app or a volume, then its versions to restore),
/// Settings (what, where, when, how long, the integrity check) and Log (its runs and the jobs of MatOS that ran it).
/// </summary>
public class TaskModel : PageModel
{
    private static readonly string[] TabNames = ["overview", "versions", "settings", "log"];

    /// <summary>How many runs the chart of the overview shows.</summary>
    public const int ChartRuns = 24;

    private readonly MatOSDbContext _db;
    private readonly BackupHub _backups;
    private readonly JobService _jobs;
    private readonly CatalogService _catalog;

    public TaskModel(MatOSDbContext db, BackupHub backups, JobService jobs, CatalogService catalog)
    {
        _db = db;
        _backups = backups;
        _jobs = jobs;
        _catalog = catalog;
    }

    public BackupBoard Board { get; private set; } = null!;

    public BackupTaskView Current { get; private set; } = null!;

    public string Tab { get; private set; } = "overview";

    /// <summary>The apps and volumes of the task (the version browser).</summary>
    public List<TaskSubject> Subjects { get; private set; } = new();

    /// <summary>The app or volume chosen in the version browser.</summary>
    public TaskSubject? Subject { get; private set; }

    /// <summary>Its versions, newest first (the ones that failed too: they say why).</summary>
    public List<BackupItem> Versions { get; private set; } = new();

    /// <summary>The jobs of MatOS that ran the plan (Back up now), newest first.</summary>
    public List<Job> Jobs { get; private set; } = new();

    /// <summary>The bars of the chart: the newest runs, oldest first.</summary>
    public List<ChartBar> Chart { get; private set; } = new();

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    /// <summary>A bar of the chart: its height in percent of the largest run, its tone, what it says, and whether its date is written under it.</summary>
    public sealed record ChartBar(int Percent, string Tone, string Label, string Title, bool ShowLabel);

    public TabBarModel Tabs => new()
    {
        Tabs =
        [
            Item("overview", "Overview", "bar-chart"),
            Item("versions", "Versions", "layers"),
            Item("settings", "Settings", "settings"),
            Item("log", "Log", "list"),
        ],
    };

    private TabItem Item(string tab, string title, string icon) => new()
    {
        Title = title,
        Icon = icon,
        Href = $"/Backups/Task?id={Uri.EscapeDataString(Current.Id)}" + (tab == "overview" ? "" : "&tab=" + tab),
        Active = Tab == tab,
        Badge = tab == "versions" && Current.Versions > 0 ? Current.Versions.ToString(System.Globalization.CultureInfo.InvariantCulture) : null,
    };

    public string? IconOf(string catalogId) => string.IsNullOrEmpty(catalogId) ? null : _catalog.IconOf(catalogId);

    /// <summary>The address of this page on a tab (and an app or volume of the version browser).</summary>
    public string Here(string tab, string? of = null)
        => $"/Backups/Task?id={Uri.EscapeDataString(Current.Id)}&tab={tab}" + (of is null ? "" : "&of=" + Uri.EscapeDataString(of));

    public async Task<IActionResult> OnGetAsync(string id, string? tab, string? of)
    {
        Board = await BackupBoard.LoadAsync(HttpContext.RequestServices, HttpContext.RequestAborted);
        if (Board.Find(id) is not { } task)
        {
            return NotFound();
        }

        Current = task;
        Tab = TabNames.Contains(tab) ? tab! : "overview";
        Subjects = BackupTasks.Subjects(task.Items);
        Subject = Subjects.FirstOrDefault(s => s.Key == of) ?? Subjects.FirstOrDefault();
        if (Subject is not null)
        {
            Versions = task.Items.Where(i => BackupTasks.SubjectKey(i) == Subject.Key).OrderByDescending(i => i.CreatedUtc).ToList();
        }

        Chart = BuildChart(task.Runs);
        if (task.Plan is { } plan && Tab == "log")
        {
            var title = $"Run the backup plan {plan.Name}";
            Jobs = await _db.Jobs.AsNoTracking().Where(j => j.Title == title).OrderByDescending(j => j.Id).Take(20).ToListAsync(HttpContext.RequestAborted);
        }

        return Page();
    }

    /// <summary>
    /// The newest runs as bars (<see cref="BackupTasks.Chart"/>) with their date and what each did. Up to 8 bars each has its date; more have one every fourth,
    /// counted from the newest, so the dates never run into each other.
    /// </summary>
    public static List<ChartBar> BuildChart(IReadOnlyList<BackupRunGroup> runs)
    {
        var bars = BackupTasks.Chart(runs, ChartRuns);
        var step = bars.Count <= 8 ? 1 : 4;
        return bars.Select((b, i) => new ChartBar(b.Percent, b.Tone, b.Run.StartedUtc.ToLocalTime().ToString("MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                $"{Format.DateTimeLocal(b.Run.StartedUtc)}: {BackupBoard.RunText(b.Run)}", (bars.Count - 1 - i) % step == 0))
            .ToList();
    }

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

    /// <summary>Pauses or resumes a task MatOS made (never one set up outside MatOS: it is only changed where it was made).</summary>
    public async Task<IActionResult> OnPostPauseAsync(string id, bool resume)
    {
        var plan = await _backups.GetPlanAsync(id, HttpContext.RequestAborted);
        if (plan is null || !plan.Ours)
        {
            return NotFound();
        }

        try
        {
            await _backups.SetPlanEnabledAsync(id, resume, HttpContext.RequestAborted);
            StatusMessage = resume ? "The task runs again on its schedule." : "The task is paused: it does not run on its own until you resume it. Back up now still works.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            StatusMessage = ex is InvalidOperationException ioe ? BackupTargetService.Reason(ioe) : ex.Message;
            IsError = true;
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeletePlanAsync(string id)
    {
        var plan = await _backups.GetPlanAsync(id, HttpContext.RequestAborted);
        if (plan is null || !plan.Ours)
        {
            return NotFound();
        }

        await _backups.DeletePlanAsync(id, HttpContext.RequestAborted);
        StatusMessage = $"The task {plan.Name} was deleted. Its backups are kept: find them under All backups.";
        return RedirectToPage("/Backups/Index");
    }

    /// <summary>Deletes one version from the version browser and comes back to it.</summary>
    public async Task<IActionResult> OnPostDeleteBackupAsync(string id, string backup, string? of)
    {
        await _backups.DeleteAsync(backup, HttpContext.RequestAborted);
        StatusMessage = "The version was deleted.";
        var board = await BackupBoard.LoadAsync(HttpContext.RequestServices, HttpContext.RequestAborted);
        if (board.Find(id) is null)
        {
            // the last of the backups by hand: the task is gone with it
            return RedirectToPage("/Backups/Index");
        }

        return Redirect($"/Backups/Task?id={Uri.EscapeDataString(id)}&tab=versions" + (of is null ? "" : "&of=" + Uri.EscapeDataString(of)));
    }
}
