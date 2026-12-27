using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Jobs;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Settings;

/// <summary>MatDock, Matcad, Matddns, MatIdentity and MatSMTP: which of them are there, whether their API answers, and where to open them.</summary>
public class EnginesModel : PageModel
{
    private readonly SystemConfigService _config;
    private readonly EngineOverview _engines;
    private readonly MatDockEngine _matdockEngine;
    private readonly AppReconciler _reconciler;
    private readonly JobService _jobs;
    private readonly FrameLink _frames;

    public EnginesModel(SystemConfigService config, EngineOverview engines, MatDockEngine matdockEngine, AppReconciler reconciler, JobService jobs, FrameLink frames)
    {
        _frames = frames;
        _config = config;
        _engines = engines;
        _matdockEngine = matdockEngine;
        _reconciler = reconciler;
        _jobs = jobs;
    }

    public SystemConfig Config { get; private set; } = new();
    public IReadOnlyList<EngineRow> Rows { get; private set; } = [];

    /// <summary>Are the apps deployed through MatDock (else MatOS runs them itself)?</summary>
    public bool DeployedByMatDock { get; private set; }

    /// <summary>The addresses of MatOS the engines get as MAT_FRAME_ANCESTORS (with their next update), so the window of the home screen may show them.</summary>
    public IReadOnlyList<string> FrameOrigins { get; private set; } = [];

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Config = await _config.GetAsync(ct);
        Rows = await _engines.ListAsync(Request, askApi: true, ct);
        DeployedByMatDock = await _matdockEngine.IsAvailableAsync(ct);
        FrameOrigins = await _frames.OriginsAsync(ct);
    }

    /// <summary>Gives Matcad and Matddns the domain, the DNS account and the routes and records of all apps again.</summary>
    public async Task<IActionResult> OnPostReconnectAsync()
    {
        var jobId = await _jobs.EnqueueAsync(JobKind.Provision, "Hand the domain and the DNS account to the engines", null, AppJobs.ConnectEngines(), HttpContext.RequestAborted);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }

    /// <summary>Takes the stacks that MatDock holds for MatOS and MatOS does not know back as apps.</summary>
    public async Task<IActionResult> OnPostAdoptAsync()
    {
        var ct = HttpContext.RequestAborted;
        var log = new List<string>();
        var found = await _reconciler.ReconcileAsync(log.Add, ct);
        if (!found.Changed)
        {
            // Without an app every line is a stack or a node that was not taken over, and why.
            IsError = log.Count > 0;
            StatusMessage = log.Count == 0
                ? "MatDock holds no apps that MatOS does not know already."
                : "No app was taken over. " + (log[0].Length > 400 ? log[0][..400] + " ..." : log[0]);
            return RedirectToPage();
        }

        // The apps taken over get their route and DNS record again.
        var title = found.Adopted == 0
            ? $"Give {(found.Repaired == 1 ? "an app its address" : $"{found.Repaired} apps their addresses")} back"
            : $"Connect the {found.Adopted} app{(found.Adopted == 1 ? "" : "s")} taken over from MatDock";
        var jobId = await _jobs.EnqueueAsync(JobKind.Provision, title, null, async ctx =>
        {
            log.ForEach(ctx.Log);
            await AppJobs.ConnectEngines()(ctx);
        }, ct);
        return RedirectToPage("/Jobs/Details", new { id = jobId });
    }
}
