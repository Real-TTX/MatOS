using MatOS.Core.Builder;
using MatOS.Core.Entities;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Builder;

/// <summary>The App Builder: the apps it wrote (docs/ARCHITECTURE.md "The App Builder").</summary>
public class IndexModel : PageModel
{
    private const int PageSize = 20;

    private readonly BuilderService _builder;
    private readonly BuilderAi _ai;

    public IndexModel(BuilderService builder, BuilderAi ai)
    {
        _builder = builder;
        _ai = ai;
    }

    public ListView<BuiltApp> List { get; private set; } = default!;

    /// <summary>Why the builder cannot work now (MatDock), or null.</summary>
    public string? Problem { get; private set; }

    /// <summary>The app that gives the builder its AI, or null: then the page asks for MatAi.</summary>
    public string? AiProvider { get; private set; }

    public bool Busy => List.Items.Any(BuilderService.Busy);

    /// <summary>The installed apps the built ones run as (an app uninstalled on its own page is no longer one of them).</summary>
    public HashSet<long> Installed { get; private set; } = [];

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        Problem = await _builder.ProblemAsync(ct);
        AiProvider = (await _ai.ProviderAsync(ct))?.Name;

        var q = ListQuery.Text(Request, "q");
        var all = await _builder.ListAsync(ct);
        Installed = await _builder.InstalledIdsAsync(ct);
        var matching = all.Where(a => q is null || a.Name.Contains(q, StringComparison.OrdinalIgnoreCase) || a.Description.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        var toolbar = new ToolbarModel
        {
            Id = "builder",
            Action = "/Builder",
            Label = "Built apps",
            Search = q,
            SearchPlaceholder = "Search the apps",
            SearchField = true,
            Total = all.Count,
            Matching = matching.Count,
            Noun = all.Count == 1 ? "app" : "apps",
        };
        var (items, pager) = ListQuery.Slice(matching, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<BuiltApp> { Items = items.ToList(), Toolbar = toolbar, Pager = pager };
    }

    /// <summary>The state of an app in a word, and the tone of its pill.</summary>
    public static (string Text, string Pill) StateOf(BuiltApp app, bool installed)
    {
        if (app.Messages.Any(m => m.State is BuilderMessageState.Waiting or BuilderMessageState.Writing))
        {
            return (app.Messages.Any(m => m.Kind == BuilderMessageKind.Plan && m.State != BuilderMessageState.Done) ? "Planning" : "Answering", "mat-pill--busy");
        }

        var newest = app.Versions.OrderByDescending(v => v.Number).FirstOrDefault();
        return newest?.State switch
        {
            BuildState.Queued or BuildState.Writing => ("Writing", "mat-pill--busy"),
            BuildState.Building => ("Building", "mat-pill--busy"),
            null when app.Messages.Any(m => m.Kind == BuilderMessageKind.Plan && m.State == BuilderMessageState.Done) => ("Planned", "mat-pill--info"),
            BuildState.Failed when app.CurrentVersion == 0 => ("Failed", "mat-pill--error"),
            _ when installed => ("Installed", "mat-pill--ok"),
            _ when app.CurrentVersion > 0 => ("Built", "mat-pill--info"),
            _ => ("Failed", "mat-pill--error"),
        };
    }

    /// <summary>The last word of the conversation of an app, short: what the AI said or did last (or what was asked, while it works).</summary>
    public static string LastLine(BuiltApp app)
    {
        var last = BuilderConversation.Timeline(app.Versions, app.Messages).LastOrDefault();
        var text = last?.Version is { } v ? v.State switch
            {
                BuildState.Built => v.Summary ?? $"Version {v.Number} was built.",
                BuildState.Failed => v.Error ?? $"Version {v.Number} failed.",
                _ => v.Prompt,
            }
            : last?.Message is { } m ? (m.State == BuilderMessageState.Done ? m.Text : m.Error ?? string.Empty)
            : app.Description;
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= 140 ? text : text[..140].TrimEnd() + " …";
    }
}
