using MatOS.Core.Builder;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Builder;

/// <summary>One app of the builder: its versions as a conversation (what was asked, what the AI did), the build running now, a new prompt, and Open, Install, Back up, Remove.</summary>
public class AppModel : PageModel
{
    private readonly BuilderService _builder;
    private readonly JobService _jobs;

    public AppModel(BuilderService builder, JobService jobs)
    {
        _builder = builder;
        _jobs = jobs;
    }

    public BuiltApp App { get; private set; } = default!;

    /// <summary>The installed app it runs as, or null.</summary>
    public InstalledApp? Installed { get; private set; }

    /// <summary>The version being written or built now, and its job.</summary>
    public BuiltVersion? Working { get; private set; }

    /// <summary>A job of the installed app in the main lane (its install or update), or null.</summary>
    public Job? AppJob { get; private set; }

    public BuilderManifest? Manifest { get; private set; }

    [BindProperty]
    public string? Prompt { get; set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public IReadOnlyList<BuiltVersion> Versions => App.Versions.OrderByDescending(v => v.Number).ToList();

    public async Task<IActionResult> OnGetAsync(long id)
        => await LoadAsync(id) ? Page() : NotFound();

    public async Task<IActionResult> OnPostPromptAsync(long id)
    {
        var outcome = await _builder.PromptAsync(id, Prompt, HttpContext.RequestAborted);
        if (outcome.Error is not null)
        {
            ModelState.AddModelError(nameof(Prompt), outcome.Error);
            return await LoadAsync(id) ? Page() : NotFound();
        }

        return RedirectToPage(new { id });
    }

    public Task<IActionResult> OnPostUseAsync(long id, int number)
        => Run(id, _builder.UseVersionAsync(id, number, HttpContext.RequestAborted), $"Version {number} is taken back.");

    public Task<IActionResult> OnPostBackupAsync(long id)
        => Run(id, _builder.BackupAsync(id, HttpContext.RequestAborted), "The backup runs.", toJob: true);

    public async Task<IActionResult> OnPostRemoveAsync(long id)
    {
        var outcome = await _builder.RemoveAsync(id, HttpContext.RequestAborted);
        if (outcome.Error is not null)
        {
            StatusMessage = outcome.Error;
            IsError = true;
            return RedirectToPage(new { id });
        }

        return RedirectToPage("/Jobs/Details", new { id = outcome.JobId });
    }

    private async Task<IActionResult> Run(long id, Task<BuilderOutcome> work, string started, bool toJob = false)
    {
        var outcome = await work;
        if (outcome.Error is not null)
        {
            StatusMessage = outcome.Error;
            IsError = true;
        }
        else if (toJob)
        {
            return RedirectToPage("/Jobs/Details", new { id = outcome.JobId });
        }
        else
        {
            StatusMessage = started;
        }

        return RedirectToPage(new { id });
    }

    private async Task<bool> LoadAsync(long id)
    {
        var ct = HttpContext.RequestAborted;
        if (await _builder.GetAsync(id, ct) is not { } app)
        {
            return false;
        }

        App = app;
        Installed = await _builder.InstalledOfAsync(app, ct);
        Working = app.Versions.Where(v => v.State is BuildState.Queued or BuildState.Writing or BuildState.Building).OrderByDescending(v => v.Number).FirstOrDefault();
        if (Working is null)
        {
            // A version taken back runs as a job of the builder without a version of its own.
            var job = app.Versions.Where(v => v.JobId is not null).OrderByDescending(v => v.JobId).Select(v => v.JobId!.Value).FirstOrDefault();
            if (job != 0 && await _jobs.GetAsync(job, ct) is { Status: JobStatus.Queued or JobStatus.Running } running && running.Kind == JobKind.Build)
            {
                Working = app.Versions.First(v => v.JobId == running.Id);
            }
        }

        AppJob = Installed is null ? null : await _jobs.GetActiveAsync(Installed.Id, ct);

        // Nothing built yet (the first version failed): the form offers the description again.
        if (app.CurrentVersion == 0 && string.IsNullOrEmpty(Prompt))
        {
            Prompt = app.Description;
        }
        Manifest = BuilderManifest.FromJson(app.ManifestJson);
        return true;
    }

    /// <summary>The state of a version in a word, and the tone of its pill.</summary>
    public static (string Text, string Pill) StateOf(BuiltVersion version) => version.State switch
    {
        BuildState.Queued => ("Waiting", "mat-pill--busy"),
        BuildState.Writing => ("Writing", "mat-pill--busy"),
        BuildState.Building => ("Building", "mat-pill--busy"),
        BuildState.Built => ("Built", "mat-pill--ok"),
        _ => ("Failed", "mat-pill--error"),
    };
}
