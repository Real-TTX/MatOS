using MatOS.Core.Builder;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Pages.Builder;

/// <summary>
/// One app of the builder, its conversation with the AI (docs/ARCHITECTURE.md "The App Builder", "The conversation"): what the person asked and what came of it (a
/// version with its summary and checks, an answer with its questions and suggestions) in the order of their time, the AI at work live, and the composer at the
/// bottom that asks (Ask), builds (Build), fixes from the log of the installed app (Fix), chooses the model (Model) or stops the AI (Stop). The head's actions
/// (Apply, Back up, Remove) post here too.
/// </summary>
public class AppModel : BuilderPageModel
{
    public AppModel(BuilderService builder, JobService jobs) : base(builder, jobs)
    {
    }

    public override string ActiveTab => "conversation";

    [BindProperty]
    public string? Prompt { get; set; }

    /// <summary>What the composer does: <c>build</c> or <c>ask</c> (its two radios); <c>log</c>, a change from the log of the installed app, is the button Fix now.</summary>
    [BindProperty]
    public string? Mode { get; set; }

    /// <summary>The answers to the questions of an answer of the AI: the chosen suggestion, and the person's own words beside it (they win).</summary>
    [BindProperty]
    public List<string?> Answers { get; set; } = [];

    [BindProperty]
    public List<string?> Others { get; set; } = [];

    public IReadOnlyList<ConversationItem> Timeline { get; private set; } = [];

    public async Task<IActionResult> OnGetAsync(long id, string? ask)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        if (ask is { Length: > 0 and < 300 } file && string.IsNullOrEmpty(Prompt))
        {
            Prompt = $"About the file {file}: ";
            Mode = "ask";
        }

        return Page();
    }

    public async Task<IActionResult> OnPostPromptAsync(long id)
    {
        var ct = HttpContext.RequestAborted;
        var outcome = Mode switch
        {
            "ask" => await Builder.AskAsync(id, Prompt, ct),
            "log" => await Builder.FixFromLogAsync(id, Prompt, ct),
            _ => await Builder.PromptAsync(id, Prompt, ct),
        };
        return await SentAsync(id, outcome);
    }

    /// <summary>Fix from its log (the composer's button): the text in the box goes with it as the request; an empty box asks to find and fix what goes wrong.</summary>
    public async Task<IActionResult> OnPostFixAsync(long id)
        => await SentAsync(id, await Builder.FixFromLogAsync(id, Prompt, HttpContext.RequestAborted));

    /// <summary>The model of the app, chosen with the chip of the composer (empty: the model of the binding).</summary>
    public async Task<IActionResult> OnPostModelAsync(long id, string? model)
    {
        var outcome = await Builder.SetModelAsync(id, model, HttpContext.RequestAborted);
        return Done(id, outcome.Error, "The model is set: the next answer and version use it.");
    }

    public async Task<IActionResult> OnPostAnswerAsync(long id, long messageId, bool build)
    {
        var answers = new List<string?>();
        for (var i = 0; i < Math.Max(Answers.Count, Others.Count); i++)
        {
            var own = i < Others.Count ? Others[i] : null;
            answers.Add(!string.IsNullOrWhiteSpace(own) ? own : i < Answers.Count ? Answers[i] : null);
        }

        var outcome = await Builder.AnswerAsync(id, messageId, answers, build, HttpContext.RequestAborted);
        return outcome.Error is null ? RedirectToPage("/Builder/App", null, new { id }, "live") : Done(id, outcome.Error, null);
    }

    /// <summary>A change the AI suggested, built as it is.</summary>
    public async Task<IActionResult> OnPostSuggestionAsync(long id, string? suggestion)
    {
        var outcome = await Builder.PromptAsync(id, suggestion, HttpContext.RequestAborted);
        return outcome.Error is null ? RedirectToPage("/Builder/App", null, new { id }, "live") : Done(id, outcome.Error, null);
    }

    public async Task<IActionResult> OnPostStopAsync(long id)
    {
        var outcome = await Builder.StopAsync(id, HttpContext.RequestAborted);
        return Done(id, outcome.Error, "Stopped: the app stays on the version it was on.");
    }

    public async Task<IActionResult> OnPostUseAsync(long id, int number)
    {
        var outcome = await Builder.UseVersionAsync(id, number, HttpContext.RequestAborted);
        return Done(id, outcome.Error, $"Version {number} is being taken back: the app follows in a moment.");
    }

    public async Task<IActionResult> OnPostApplyAsync(long id)
    {
        var outcome = await Builder.ApplyAsync(id, HttpContext.RequestAborted);
        return Done(id, outcome.Error, "The installed app is being updated to the newest version.");
    }

    public async Task<IActionResult> OnPostBackupAsync(long id)
    {
        var outcome = await Builder.BackupAsync(id, HttpContext.RequestAborted);
        return outcome.Error is null ? RedirectToPage("/Jobs/Details", new { id = outcome.JobId }) : Done(id, outcome.Error, null);
    }

    public async Task<IActionResult> OnPostRemoveAsync(long id)
    {
        var outcome = await Builder.RemoveAsync(id, HttpContext.RequestAborted);
        return outcome.Error is null ? RedirectToPage("/Jobs/Details", new { id = outcome.JobId }) : Done(id, outcome.Error, null);
    }

    /// <summary>What a message of the composer came to: the conversation with the AI at work, or the page again with the reason under the box (the text stays).</summary>
    private async Task<IActionResult> SentAsync(long id, BuilderOutcome outcome)
    {
        if (outcome.Error is not null)
        {
            ModelState.AddModelError(nameof(Prompt), outcome.Error);
            return await LoadAsync(id) ? Page() : NotFound();
        }

        return RedirectToPage("/Builder/App", null, new { id }, "live");
    }

    private new async Task<bool> LoadAsync(long id)
    {
        if (!await base.LoadAsync(id))
        {
            return false;
        }

        Timeline = BuilderConversation.Timeline(App.Versions, App.Messages);

        // Nothing built and nothing said yet but a failed first version: the description again, maybe in other words.
        if (App.CurrentVersion == 0 && App.Messages.Count == 0 && string.IsNullOrEmpty(Prompt))
        {
            Prompt = App.Description;
        }

        return true;
    }
}
