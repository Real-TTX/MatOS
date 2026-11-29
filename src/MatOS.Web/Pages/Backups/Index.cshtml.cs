using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Backups;

/// <summary>
/// The backups in one page (docs/ARCHITECTURE.md "Backup plans"): the plans (what, when, where, the last and the next run, Run now, Pause, Edit, Delete) and
/// below them the history of the backups with Restore, Download and Delete.
/// </summary>
public class IndexModel : PageModel
{
    private const int PageSize = 15;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] BackupSorts = ["created", "size", "subject"];

    private readonly MatOSDbContext _db;
    private readonly BackupHub _backups;
    private readonly CatalogService _catalog;
    private readonly BackupTargetService _targets;
    private readonly JobService _jobs;
    private readonly MatDockClient _matdock;

    public IndexModel(MatOSDbContext db, BackupHub backups, CatalogService catalog, BackupTargetService targets, JobService jobs, MatDockClient matdock)
    {
        _db = db;
        _backups = backups;
        _catalog = catalog;
        _targets = targets;
        _jobs = jobs;
        _matdock = matdock;
    }

    public List<BackupPlan> Plans { get; private set; } = new();

    public ListView<BackupItem> History { get; private set; } = null!;

    public Dictionary<string, string> AppNames { get; private set; } = new();

    public Dictionary<long, string> TargetNames { get; private set; } = new();

    /// <summary>The target a plan of one click would use (the default one, else the first); null without targets.</summary>
    public BackupTarget? QuickTarget { get; private set; }

    public long TotalSize { get; private set; }

    /// <summary>MatDock runs apps but does not answer: its backups and plans cannot be listed right now.</summary>
    public bool MatDockSilent { get; private set; }

    /// <summary>MatDock answers but is older than the backup plans: a plan does what the schedules did before.</summary>
    public bool EngineOld { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public TabBarModel Tabs => TabsFor("overview");

    /// <summary>The tabs of the backups: the overview (plans and history) and the targets (its own page, /Backups/Targets).</summary>
    public static TabBarModel TabsFor(string active) => new()
    {
        Tabs =
        [
            new TabItem { Title = "Plans and history", Href = "/Backups", Icon = "save", Active = active == "overview" },
            new TabItem { Title = "Targets", Href = "/Backups/Targets", Icon = "hard-drive", Active = active == "targets" },
        ],
    };

    public string? IconOf(string catalogId) => _catalog.IconOf(catalogId);

    public string AppNameOf(string slug) => AppNames.GetValueOrDefault(slug, slug);

    /// <summary>The next run in the zone of the plan (the one its times are of), else in the time of this computer.</summary>
    public static string NextRunText(BackupPlan plan, DateTime nextUtc)
        => !plan.When.IsUtc && TimeZoneInfo.TryFindSystemTimeZoneById(plan.When.TimeZone!, out var zone)
            ? TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(nextUtc, DateTimeKind.Utc), zone).ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : Support.Format.DateTimeLocal(nextUtc);

    /// <summary>Where a plan keeps its backups, in words.</summary>
    public string WhereOf(BackupPlan plan) => plan.TargetId is { } id ? TargetNames.GetValueOrDefault(id, "a target that was removed") : "This machine";

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        AppNames = await _db.InstalledApps.AsNoTracking().ToDictionaryAsync(a => a.Slug, a => a.Name, ct);
        var matdockApps = await _db.InstalledApps.AnyAsync(a => a.Engine == "matdock", ct);
        var matdockUp = await _backups.ForEngine("matdock").IsAvailableAsync(ct);
        MatDockSilent = matdockApps && !matdockUp;
        EngineOld = matdockUp && !await _matdock.HasPlansAsync(ct);

        // One engine at a time: the clients share the request's context.
        Plans = await _backups.ListPlansAsync(ct);
        var targets = await _targets.ListAsync(ct);
        TargetNames = targets.ToDictionary(t => t.Id, t => t.Name);
        QuickTarget = targets.FirstOrDefault();
        await BuildHistoryAsync(ct);
    }

    private async Task BuildHistoryAsync(CancellationToken ct)
    {
        var all = await _backups.ListAsync(ct);
        var q = ListQuery.Text(Request, "q");
        var subject = ListQuery.Text(Request, "of");
        var plan = ListQuery.Text(Request, "plan");
        var statusText = ListQuery.Text(Request, "status");
        var sort = ListQuery.Text(Request, "sort") is { } s && BackupSorts.Contains(s) ? s : "created";
        var descending = ListQuery.Descending(Request, defaultDescending: sort != "subject");

        IEnumerable<BackupItem> query = all;
        if (subject is not null)
        {
            query = query.Where(b => SubjectKey(b) == subject);
        }

        if (plan is not null)
        {
            query = query.Where(b => (b.PlanName ?? "") == (plan == "-" ? "" : plan));
        }

        if (Enum.TryParse<BackupStatus>(statusText, out var status))
        {
            query = query.Where(b => b.Status == status);
        }
        else
        {
            statusText = null;
        }

        if (q is not null)
        {
            query = query.Where(b => b.Subject.Contains(q, Ic) || (b.Note?.Contains(q, Ic) ?? false) || (b.PlanName?.Contains(q, Ic) ?? false));
        }

        var filtered = query.ToList();
        TotalSize = filtered.Where(b => b.Status == BackupStatus.Succeeded).Sum(b => b.SizeBytes);

        Func<BackupItem, object> key = sort switch
        {
            "size" => b => b.SizeBytes,
            "subject" => b => b.Subject.ToLowerInvariant(),
            _ => b => b.CreatedUtc,
        };
        var list = (descending ? filtered.OrderByDescending(key) : filtered.OrderBy(key)).ThenByDescending(b => b.CreatedUtc).ToList();

        var planNames = all.Select(b => b.PlanName).Distinct().OrderBy(n => n ?? "").ToList();
        var toolbar = new ToolbarModel
        {
            Id = "backups",
            Action = "/Backups",
            Label = "Backups",
            Search = q,
            SearchPlaceholder = "Search backups",
            SearchField = true,
            Filters =
            [
                new FilterField("of", "App or volume", all.Select(b => (Key: SubjectKey(b), Label: b.IsVolume ? $"Volume {b.Volume}" : AppNameOf(b.AppSlug)))
                    .DistinctBy(x => x.Key).OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).Select(x => new FilterOption(x.Key, x.Label)).ToList(), subject),
                new FilterField("plan", "Plan", planNames.Select(n => new FilterOption(n ?? "-", n ?? "By hand")).ToList(), plan),
                new FilterField("status", "Status", Enum.GetValues<BackupStatus>().Select(k => new FilterOption(k.ToString(), k.ToString())).ToList(), statusText),
            ],
            SortOptions = [new("created", "Created"), new("size", "Size"), new("subject", "App or volume")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "created",
            DefaultDescending = true,
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "backup" : "backups",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        History = new ListView<BackupItem> { Items = items, Toolbar = toolbar, Pager = pager };
    }

    /// <summary>The key of the filter "App or volume": <c>app:&lt;slug&gt;</c> or <c>volume:&lt;name&gt;</c>.</summary>
    public static string SubjectKey(BackupItem b) => b.IsVolume ? "volume:" + b.Volume : "app:" + b.AppSlug;

    /// <summary>Run now: a job runs the plan (also a paused one) and shows its log.</summary>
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

    public async Task<IActionResult> OnPostPauseAsync(string id, bool resume)
    {
        try
        {
            await _backups.SetPlanEnabledAsync(id, resume, HttpContext.RequestAborted);
            StatusMessage = resume ? "The plan runs again on its schedule." : "The plan is paused: it does not run on its own until you resume it. Run now still works.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
        {
            StatusMessage = ex is InvalidOperationException ioe ? BackupTargetService.Reason(ioe) : ex.Message;
            IsError = true;
        }

        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeletePlanAsync(string id)
    {
        await _backups.DeletePlanAsync(id, HttpContext.RequestAborted);
        StatusMessage = "The plan was deleted. Its backups are kept.";
        return RedirectToPage();
    }

    /// <summary>The plan of one click: all apps every night to the target.</summary>
    public async Task<IActionResult> OnPostNightlyAsync(string? zone)
    {
        var problem = await Support.BackupPlans.MakeNightlyAsync(HttpContext.RequestServices, zone, HttpContext.RequestAborted);
        StatusMessage = problem ?? "All apps are backed up every night now.";
        IsError = problem is not null;
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDeleteAsync(string id)
    {
        await _backups.DeleteAsync(id, HttpContext.RequestAborted);
        StatusMessage = "The backup was deleted.";
        return RedirectToPage();
    }

    /// <summary>Streams a backup as a tar file, so it can be copied off the host.</summary>
    public async Task<IActionResult> OnGetDownloadAsync(string id)
    {
        var download = await _backups.OpenDownloadAsync(id, HttpContext.RequestAborted);
        if (download is null)
        {
            return NotFound();
        }

        Response.ContentType = "application/x-tar";
        Response.Headers.ContentDisposition = $"attachment; filename=\"{download.FileName}\"";
        await download.WriteToAsync(Response.Body, HttpContext.RequestAborted);
        return new EmptyResult();
    }
}
