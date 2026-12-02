using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Builder;

/// <summary>A new app: started from a template or a blank page, described in the person's words, with the stack and the switches of the family, planned with the AI first or written at once.</summary>
public class NewModel : PageModel
{
    private readonly BuilderService _builder;
    private readonly BuilderAi _ai;

    public NewModel(BuilderService builder, BuilderAi ai)
    {
        _builder = builder;
        _ai = ai;
    }

    [BindProperty]
    public NewInput Input { get; set; } = new();

    public string? Problem { get; private set; }

    public bool HasAi { get; private set; }

    /// <summary>The template the form was filled from, or null.</summary>
    public BuilderTemplate? Template { get; private set; }

    public async Task OnGetAsync(string? template)
    {
        if (BuilderTemplates.Find(template) is { } chosen)
        {
            Template = chosen;
            var s = chosen.Switches;
            Input = new NewInput
            {
                Name = chosen.Name,
                Description = chosen.Description,
                Stack = chosen.Stack,
                MatUi = s.MatUi,
                Identity = s.Identity,
                Ai = s.Ai,
                Mail = s.Mail,
                Notify = s.Notify,
                Platform = s.Platform,
            };
        }

        await LoadAsync();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var ct = HttpContext.RequestAborted;
        var request = new NewAppRequest(Input.Name, Input.Description, Input.Stack,
            new BuilderSwitches(Input.MatUi, Input.Identity, Input.Ai, Input.Mail, Input.Notify, Input.Platform), Input.PlanFirst);
        var (app, _, errors) = await _builder.CreateAsync(request, ct);
        if (app is null)
        {
            foreach (var (field, message) in errors)
            {
                ModelState.AddModelError(field.Length == 0 ? string.Empty : $"Input.{field}", message);
            }

            await LoadAsync();
            return Page();
        }

        this.Audit("builder.new", app.Name, Input.Stack + (Input.PlanFirst ? ", planned first" : string.Empty));
        return RedirectToPage("/Builder/App", null, new { id = app.Id }, "live");
    }

    private async Task LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        Problem = await _builder.ProblemAsync(ct);
        HasAi = await _ai.ProviderAsync(ct) is not null;
    }

    public sealed class NewInput
    {
        [StringLength(BuilderRules.MaxName)]
        public string? Name { get; set; }

        [Required(ErrorMessage = "Describe the app.")]
        [StringLength(BuilderRules.MaxDescription)]
        public string? Description { get; set; }

        public string Stack { get; set; } = BuilderStacks.Auto;

        public bool MatUi { get; set; } = true;

        public bool Identity { get; set; } = true;

        public bool Ai { get; set; }

        public bool Mail { get; set; }

        public bool Notify { get; set; }

        public bool Platform { get; set; }

        /// <summary>The AI plans the app with the person first (a plan and its questions), before anything is written.</summary>
        public bool PlanFirst { get; set; } = true;
    }
}
