using System.Globalization;
using System.Text;
using MatOS.Core.Configuration;
using MatOS.Core.Logging;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Settings;

/// <summary>
/// Settings, Logs (docs/ARCHITECTURE.md "Logging"): the kept log of MatOS (filtered by level, area, time and a search, an entry opened in full, downloaded as
/// text or JSON lines), the audit log (who did what) and the settings of both (the levels, per area as well, and how long things are kept).
/// </summary>
public class LogsModel : PageModel
{
    public const int PageSize = 50;

    /// <summary>The most lines a download takes (the newest of the filter).</summary>
    public const int DownloadLimit = 50_000;

    private readonly LogStore _store;
    private readonly LogLevels _levels;
    private readonly LogSink _sink;
    private readonly SystemConfigService _config;
    private readonly AuditLog _audit;
    private readonly ILogger<LogsModel> _logger;

    public LogsModel(LogStore store, LogLevels levels, LogSink sink, SystemConfigService config, AuditLog audit, ILogger<LogsModel> logger)
    {
        _logger = logger;
        _store = store;
        _levels = levels;
        _sink = sink;
        _config = config;
        _audit = audit;
    }

    /// <summary><c>log</c>, <c>audit</c> or <c>settings</c>.</summary>
    public string View { get; private set; } = "log";

    public ListView<LogRecord>? Log { get; private set; }

    public ListView<AuditRecord>? Audit { get; private set; }

    public TabBarModel Tabs { get; private set; } = new();

    /// <summary>The address of the download of what is shown (the same filter).</summary>
    public string DownloadUrl(string format)
    {
        var query = Request.Query
            .Where(q => q.Key is not ("handler" or "page" or "format"))
            .Select(q => Uri.EscapeDataString(q.Key) + "=" + Uri.EscapeDataString(q.Value.ToString()))
            .Append("format=" + Uri.EscapeDataString(format));
        return "/Settings/Logs?handler=Download&" + string.Join('&', query);
    }

    public long FileBytes => _store.SizeBytes;

    public long Dropped => _sink.Dropped;

    [BindProperty]
    public string Level { get; set; } = nameof(LogLevel.Information);

    [BindProperty]
    public Dictionary<string, string> Areas { get; set; } = new();

    [BindProperty]
    public int KeepDays { get; set; } = LogSettings.DefaultKeepDays;

    [BindProperty]
    public int AuditKeepDays { get; set; } = LogSettings.DefaultAuditKeepDays;

    [BindProperty]
    public int JobKeepDays { get; set; } = LogSettings.DefaultJobKeepDays;

    [BindProperty]
    public int MaxMegabytes { get; set; } = LogSettings.DefaultMaxMegabytes;

    /// <summary>The choices of the time filter: the value of the query and the span it means.</summary>
    public static IReadOnlyList<(string Value, string Label, TimeSpan Span)> Times { get; } =
    [
        ("1h", "The last hour", TimeSpan.FromHours(1)),
        ("24h", "The last 24 hours", TimeSpan.FromHours(24)),
        ("7d", "The last 7 days", TimeSpan.FromDays(7)),
        ("30d", "The last 30 days", TimeSpan.FromDays(30)),
    ];

    /// <summary>The levels of the filter: what is shown is this level and the more serious ones.</summary>
    public static IReadOnlyList<LogLevel> FilterLevels { get; } = [LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error];

    public static string LevelLabel(LogLevel level) => level switch
    {
        LogLevel.Trace => "Trace",
        LogLevel.Debug => "Debug",
        LogLevel.Information => "Info",
        LogLevel.Warning => "Warning",
        LogLevel.Error => "Error",
        LogLevel.Critical => "Critical",
        _ => level.ToString(),
    };

    public static string LevelPill(LogLevel level) => level switch
    {
        LogLevel.Critical or LogLevel.Error => "mat-pill mat-pill--error",
        LogLevel.Warning => "mat-pill mat-pill--warn",
        LogLevel.Information => "mat-pill mat-pill--info",
        _ => "mat-pill mat-pill--plain",
    };

    public static string OutcomePill(AuditOutcome outcome) => outcome switch
    {
        AuditOutcome.Failed => "mat-pill mat-pill--error",
        AuditOutcome.Denied => "mat-pill mat-pill--warn",
        _ => "mat-pill mat-pill--ok",
    };

    public static string OutcomeLabel(AuditOutcome outcome) => outcome switch
    {
        AuditOutcome.Failed => "Failed",
        AuditOutcome.Denied => "Refused",
        _ => "Done",
    };

    public static string Time(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public void OnGet()
    {
        View = Request.Query["view"].ToString() switch
        {
            "audit" => "audit",
            "settings" => "settings",
            _ => "log",
        };
        Tabs = TabsFor(View);
        switch (View)
        {
            case "audit":
                LoadAudit();
                break;
            case "settings":
                var settings = _levels.Current;
                Level = settings.Level;
                Areas = new Dictionary<string, string>(settings.Areas);
                KeepDays = settings.KeepDays;
                AuditKeepDays = settings.AuditKeepDays;
                JobKeepDays = settings.JobKeepDays;
                MaxMegabytes = settings.MaxMegabytes;
                break;
            default:
                LoadLog();
                break;
        }
    }

    /// <summary>What is shown, as a file: the log as text or JSON lines, the audit log as text.</summary>
    public IActionResult OnGetDownload()
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);
        if (Request.Query["view"] == "audit")
        {
            var entries = _store.QueryAudit(AuditQueryOf(Request) with { Skip = 0, Take = DownloadLimit, Descending = false });
            _audit.Record("logs.download", "The audit log", $"{entries.Items.Count} entries");
            return File(Encoding.UTF8.GetBytes(LogFormat.AuditText(entries.Items)), "text/plain; charset=utf-8", $"matos-audit-{stamp}.txt");
        }

        var lines = _store.Query(LogQueryOf(Request) with { Skip = 0, Take = DownloadLimit, Descending = false });
        var json = Request.Query["format"] == "jsonl";
        _audit.Record("logs.download", "The log", $"{lines.Items.Count} lines as {(json ? "JSON lines" : "text")}");
        return json
            ? File(Encoding.UTF8.GetBytes(LogFormat.JsonLines(lines.Items)), "application/x-ndjson; charset=utf-8", $"matos-log-{stamp}.jsonl")
            : File(Encoding.UTF8.GetBytes(LogFormat.Text(lines.Items)), "text/plain; charset=utf-8", $"matos-log-{stamp}.txt");
    }

    public async Task<IActionResult> OnPostSettingsAsync()
    {
        var settings = new LogSettings
        {
            Level = Level,
            Areas = Areas.Where(a => !string.IsNullOrEmpty(a.Value)).ToDictionary(a => a.Key, a => a.Value),
            KeepDays = KeepDays,
            AuditKeepDays = AuditKeepDays,
            JobKeepDays = JobKeepDays,
            MaxMegabytes = MaxMegabytes,
        }.Normalized();

        await _config.UpdateAsync(c => c.Logging = settings, HttpContext.RequestAborted);
        _levels.Apply(settings);
        var areas = settings.Areas.Count == 0 ? "no area of its own" : string.Join(", ", settings.Areas.Select(a => $"{a.Key} {a.Value}"));
        _audit.Record("settings.logs", "Logs", $"level {settings.Level}, {areas}; kept {settings.KeepDays} days, audit {settings.AuditKeepDays} days, jobs {settings.JobKeepDays} days, at most {settings.MaxMegabytes} MB");

        // Less to keep takes effect now, not at the next cleaning; out of the request (a VACUUM can take a while), and a failure there leaves the save as it is.
        var store = _store;
        var logger = _logger;
        _ = Task.Run(() =>
        {
            try
            {
                var (lines, entries) = store.Clean(settings, DateTime.UtcNow);
                logger.LogInformation("The log was cleaned after its settings were saved: {Lines} lines and {Entries} audit entries removed", lines, entries);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The log could not be cleaned after its settings were saved; the daily cleaning tries again");
            }
        });
        TempData["StatusMessage"] = "The settings of the log are saved. What they no longer keep is removed in the background.";
        return RedirectToPage("/Settings/Logs", new { view = "settings" });
    }

    private void LoadLog()
    {
        var query = LogQueryOf(Request);
        var levelText = ListQuery.Text(Request, "level");
        var area = ListQuery.Text(Request, "area");
        var time = ListQuery.Text(Request, "time");
        var descending = ListQuery.Descending(Request, defaultDescending: true);
        var page = Math.Max(1, ListQuery.Page(Request));
        var result = _store.Query(query with { Descending = descending, Skip = (page - 1) * PageSize, Take = PageSize });
        var pages = Math.Max(1, (int)Math.Ceiling(result.Matching / (double)PageSize));
        if (page > pages)
        {
            page = pages;
            result = _store.Query(query with { Descending = descending, Skip = (page - 1) * PageSize, Take = PageSize });
        }

        var keep = new Dictionary<string, string?> { ["view"] = null };
        foreach (var name in new[] { "app", "request", "job" })
        {
            if (ListQuery.Text(Request, name) is { } value)
            {
                keep[name] = value;
            }
        }

        var toolbar = new ToolbarModel
        {
            Id = "logs",
            Action = "/Settings/Logs",
            Label = "Log",
            Search = query.Search,
            SearchPlaceholder = "Search the log",
            SearchField = true,
            Filters =
            [
                new FilterField("level", "Level", FilterLevels.Select(l => new FilterOption(l.ToString(), LevelLabel(l) + " and above")).ToList(), query.Level is null ? null : levelText),
                new FilterField("area", "Area", LogAreas.All.Select(a => new FilterOption(a.Id, a.Name)).ToList(), LogAreas.IsKnown(area) ? area : null),
                new FilterField("time", "Time", Times.Select(t => new FilterOption(t.Value, t.Label)).ToList(), Times.Any(t => t.Value == time) ? time : null),
            ],
            SortOptions = [new("time", "Time")],
            Sort = "time",
            Descending = descending,
            DefaultSort = "time",
            DefaultDescending = true,
            Total = result.Total,
            Matching = result.Matching,
            Noun = result.Total == 1 ? "line" : "lines",
            Keep = keep.Where(k => k.Value is not null).ToDictionary(k => k.Key, k => k.Value),
        };

        Log = new ListView<LogRecord>
        {
            Items = result.Items,
            Toolbar = toolbar,
            Pager = new PagerModel { Page = page, PageSize = PageSize, Total = result.Matching, Url = toolbar.UrlWithPage },
        };
    }

    private void LoadAudit()
    {
        var query = AuditQueryOf(Request);
        var kind = ListQuery.Text(Request, "kind");
        var outcome = ListQuery.Text(Request, "outcome");
        var time = ListQuery.Text(Request, "time");
        var descending = ListQuery.Descending(Request, defaultDescending: true);
        var page = Math.Max(1, ListQuery.Page(Request));
        var result = _store.QueryAudit(query with { Descending = descending, Skip = (page - 1) * PageSize, Take = PageSize });
        var pages = Math.Max(1, (int)Math.Ceiling(result.Matching / (double)PageSize));
        if (page > pages)
        {
            page = pages;
            result = _store.QueryAudit(query with { Descending = descending, Skip = (page - 1) * PageSize, Take = PageSize });
        }

        var toolbar = new ToolbarModel
        {
            Id = "audit",
            Action = "/Settings/Logs",
            Label = "Audit log",
            Search = query.Search,
            SearchPlaceholder = "Search who, what, where",
            SearchField = true,
            Filters =
            [
                new FilterField("kind", "What", AuditActions.Kinds.Select(k => new FilterOption(k.Kind, k.Name)).ToList(), AuditActions.Kinds.Any(k => k.Kind == kind) ? kind : null),
                new FilterField("outcome", "Outcome", Enum.GetValues<AuditOutcome>().Select(o => new FilterOption(o.ToString(), OutcomeLabel(o))).ToList(), query.Outcome is null ? null : outcome),
                new FilterField("time", "Time", Times.Select(t => new FilterOption(t.Value, t.Label)).ToList(), Times.Any(t => t.Value == time) ? time : null),
            ],
            SortOptions = [new("time", "Time")],
            Sort = "time",
            Descending = descending,
            DefaultSort = "time",
            DefaultDescending = true,
            Total = result.Total,
            Matching = result.Matching,
            Noun = result.Total == 1 ? "entry" : "entries",
            Keep = ListQuery.Text(Request, "app") is { } app ? new Dictionary<string, string?> { ["view"] = "audit", ["app"] = app } : new Dictionary<string, string?> { ["view"] = "audit" },
        };

        Audit = new ListView<AuditRecord>
        {
            Items = result.Items,
            Toolbar = toolbar,
            Pager = new PagerModel { Page = page, PageSize = PageSize, Total = result.Matching, Url = toolbar.UrlWithPage },
        };
    }

    /// <summary>The filter of the log in the query: <c>q</c>, <c>level</c>, <c>area</c>, <c>time</c>, <c>app</c>, <c>request</c>, <c>job</c>.</summary>
    public static LogQuery LogQueryOf(HttpRequest request)
    {
        var level = ListQuery.Text(request, "level") is { } text && Enum.TryParse<LogLevel>(text, out var parsed) && FilterLevels.Contains(parsed) ? parsed : (LogLevel?)null;
        var area = ListQuery.Text(request, "area");
        return new LogQuery
        {
            Search = ListQuery.Text(request, "q"),
            Level = level,
            Area = LogAreas.IsKnown(area) ? area : null,
            From = FromOf(ListQuery.Text(request, "time")),
            App = ListQuery.Text(request, "app"),
            RequestId = ListQuery.Text(request, "request"),
            JobId = long.TryParse(ListQuery.Text(request, "job"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var job) ? job : null,
        };
    }

    public static AuditQuery AuditQueryOf(HttpRequest request)
    {
        var kind = ListQuery.Text(request, "kind");
        return new AuditQuery
        {
            Search = ListQuery.Text(request, "q"),
            Kind = AuditActions.Kinds.Any(k => k.Kind == kind) ? kind : null,
            Outcome = Enum.TryParse<AuditOutcome>(ListQuery.Text(request, "outcome"), out var outcome) && Enum.IsDefined(outcome) ? outcome : null,
            From = FromOf(ListQuery.Text(request, "time")),
            App = ListQuery.Text(request, "app"),
        };
    }

    private static DateTime? FromOf(string? time)
        => Times.FirstOrDefault(t => t.Value == time) is { Value: not null } choice ? DateTime.UtcNow - choice.Span : null;

    public static TabBarModel TabsFor(string view) => new()
    {
        Tabs =
        [
            new TabItem { Title = "Log", Href = "/Settings/Logs", Icon = "file-text", Active = view == "log" },
            new TabItem { Title = "Audit log", Href = "/Settings/Logs?view=audit", Icon = "shield", Active = view == "audit" },
            new TabItem { Title = "Settings", Href = "/Settings/Logs?view=settings", Icon = "sliders", Active = view == "settings" },
        ],
    };
}
