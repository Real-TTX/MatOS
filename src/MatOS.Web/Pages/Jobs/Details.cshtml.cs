using MatOS.Core.Apps;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Jobs;

public class DetailsModel : PageModel
{
    private readonly JobService _jobs;
    private readonly AppService _apps;

    public DetailsModel(JobService jobs, AppService apps)
    {
        _jobs = jobs;
        _apps = apps;
    }

    public Job Job { get; private set; } = null!;

    /// <summary>The app the job is about, if it still exists.</summary>
    public InstalledApp? App { get; private set; }

    /// <summary>How it is doing while it waits or runs (null once it is over).</summary>
    public JobProgress? Progress { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    public async Task<IActionResult> OnGetAsync(long id)
    {
        var job = await _jobs.GetAsync(id, HttpContext.RequestAborted);
        if (job is null)
        {
            return NotFound();
        }

        Job = job;
        Progress = _jobs.ProgressOf(job);
        if (job.AppId is { } appId)
        {
            App = await _apps.GetAsync(appId, HttpContext.RequestAborted);
        }

        return Page();
    }

    /// <summary>Cancel (an administrator, <see cref="JobService.CancelAsync"/>): the page stays and follows the end.</summary>
    public async Task<IActionResult> OnPostCancelAsync(long id)
    {
        var job = await _jobs.GetAsync(id, HttpContext.RequestAborted);
        if (job is null)
        {
            return NotFound();
        }

        var done = await _jobs.CancelAsync(id, User.GetDisplayName(), HttpContext.RequestAborted);
        (StatusMessage, IsError) = done switch
        {
            JobCancel.Dropped => ($"{job.Title} is cancelled.", false),
            JobCancel.Stopping => ($"{job.Title} is being stopped.", false),
            _ => ("This task is not running any more.", true),
        };
        return RedirectToPage(new { id });
    }

    /// <summary>What came of a job that went well, in one plain sentence (the line over the buttons).</summary>
    public string Result
    {
        get
        {
            var name = App?.Name ?? "The app";
            return Job.Kind switch
            {
                JobKind.Install => $"{name} is installed.",
                JobKind.Update => $"{name} is up to date.",
                JobKind.Uninstall => $"{name} is removed.",
                JobKind.Start => $"{name} is running.",
                JobKind.Stop => $"{name} is stopped.",
                JobKind.Restart => $"{name} has started again.",
                JobKind.Backup => $"{name} is backed up.",
                JobKind.Restore => $"{name} is restored from the backup.",
                JobKind.Move => $"{name} runs on its new node.",
                JobKind.Redeploy => $"{name} runs with its new settings.",
                JobKind.Network => $"{name} runs on the networks of its choice.",
                JobKind.Provision => $"{name} is set up.",
                JobKind.Files => "The files are done.",
                JobKind.Volume => "The volume is copied.",
                JobKind.Source => "The source is fetched: its apps are in the store.",
                _ => "Done.",
            };
        }
    }
}
