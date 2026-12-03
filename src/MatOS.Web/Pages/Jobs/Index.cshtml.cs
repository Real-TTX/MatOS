using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Jobs;

public class IndexModel : PageModel
{
    private const int PageSize = 15;

    private readonly MatOSDbContext _db;
    private readonly JobService _jobs;

    public IndexModel(MatOSDbContext db, JobService jobs)
    {
        _db = db;
        _jobs = jobs;
    }

    public ListView<Job> List { get; private set; } = default!;

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    /// <summary>How each job of the page that waits or runs is doing (how long, its last output, the line behind it).</summary>
    public Dictionary<long, JobProgress> Progress { get; } = [];

    /// <summary>The jobs that run now, whatever page of the list they are on: a queue that is stuck shows on top.</summary>
    public List<(Job Job, JobProgress Progress)> Now { get; } = [];

    public bool Busy => List.Items.Any(j => j.Status is JobStatus.Queued or JobStatus.Running);

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        var q = ListQuery.Text(Request, "q");
        var statusText = ListQuery.Text(Request, "status");
        var descending = ListQuery.Descending(Request, defaultDescending: true);

        var total = await _db.Jobs.CountAsync(ct);
        var query = _db.Jobs.AsNoTracking().AsQueryable();

        if (Enum.TryParse<JobStatus>(statusText, out var status))
        {
            query = query.Where(j => j.Status == status);
        }
        else
        {
            statusText = null;
        }

        if (q is not null)
        {
            query = query.Where(j => EF.Functions.Like(j.Title, $"%{q}%") || (j.AppSlug != null && EF.Functions.Like(j.AppSlug, $"%{q}%")));
        }

        query = descending ? query.OrderByDescending(j => j.Id) : query.OrderBy(j => j.Id);

        var matching = await query.CountAsync(ct);
        var toolbar = new ToolbarModel
        {
            Id = "jobs",
            Action = "/Jobs",
            Label = "Activity",
            Search = q,
            SearchPlaceholder = "Search activity",
            SearchField = true,
            Filters = [new FilterField("status", "Status", Enum.GetValues<JobStatus>().Select(s => new FilterOption(s.ToString(), s.ToString())).ToList(), statusText)],
            SortOptions = [new("started", "Started")],
            Sort = "started",
            Descending = descending,
            DefaultSort = "started",
            DefaultDescending = true,
            Total = total,
            Matching = matching,
            Noun = total == 1 ? "task" : "tasks",
        };

        var pages = Math.Max(1, (int)Math.Ceiling(matching / (double)PageSize));
        var page = Math.Clamp(ListQuery.Page(Request), 1, pages);
        var items = await query.Skip((page - 1) * PageSize).Take(PageSize).ToListAsync(ct);
        foreach (var job in items)
        {
            if (_jobs.ProgressOf(job) is { } progress)
            {
                Progress[job.Id] = progress;
            }
        }

        foreach (var job in await _db.Jobs.AsNoTracking().Where(j => j.Status == JobStatus.Running).OrderBy(j => j.Id).ToListAsync(ct))
        {
            if (_jobs.ProgressOf(job) is { } progress)
            {
                Now.Add((job, progress));
            }
        }

        List = new ListView<Job>
        {
            Items = items,
            Toolbar = toolbar,
            Pager = new PagerModel { Page = page, PageSize = PageSize, Total = matching, Url = toolbar.UrlWithPage },
        };
    }

    /// <summary>Cancel (an administrator): a job that waits never runs; one that runs is told to stop (<see cref="JobService.CancelAsync"/>).</summary>
    public async Task<IActionResult> OnPostCancelAsync(long id, string? returnUrl)
    {
        var job = await _jobs.GetAsync(id, HttpContext.RequestAborted);
        var done = await _jobs.CancelAsync(id, User.GetDisplayName(), HttpContext.RequestAborted);
        (StatusMessage, IsError) = done switch
        {
            JobCancel.Dropped => ($"{job!.Title} is cancelled.", false),
            JobCancel.Stopping => ($"{job!.Title} is being stopped.", false),
            _ => ("That task is not running any more.", true),
        };
        return returnUrl is not null && Url.IsLocalUrl(returnUrl) && returnUrl.StartsWith("/Jobs", StringComparison.OrdinalIgnoreCase)
            ? LocalRedirect(returnUrl)
            : RedirectToPage();
    }
}
