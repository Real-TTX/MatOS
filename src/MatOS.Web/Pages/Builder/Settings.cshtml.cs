using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Builder;
using MatOS.Core.Catalog;
using MatOS.Core.Jobs;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Pages.Builder;

/// <summary>
/// What the person sets of a built app themselves (docs/ARCHITECTURE.md "The App Builder", "Settings"): its name, tagline, description, category and colour (kept
/// whatever the AI answers), whether new versions are applied at once, the model of MatAi, its icon, what it uses of the family (a new version is written for a
/// change), and the values of its options in the installed app.
/// </summary>
public class SettingsModel : BuilderPageModel
{
    private readonly BuilderAi _ai;
    private readonly CatalogService _catalog;

    public SettingsModel(BuilderService builder, JobService jobs, BuilderAi ai, CatalogService catalog) : base(builder, jobs)
    {
        _ai = ai;
        _catalog = catalog;
    }

    public override string ActiveTab => "settings";

    [BindProperty]
    public SettingsInput Input { get; set; } = new();

    [BindProperty]
    public SwitchesInput Uses { get; set; } = new();

    [BindProperty]
    public Dictionary<string, string?> Options { get; set; } = new();

    public IReadOnlyList<string> Models { get; private set; } = [];

    /// <summary>The options of the installed app (the visible variables of its entry), or empty.</summary>
    public IReadOnlyList<CatalogVariable> Variables { get; private set; } = [];

    public BuilderLocks Locks { get; private set; } = new();

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (!await LoadAllAsync(id))
        {
            return NotFound();
        }

        Input = new SettingsInput
        {
            Name = Locks.Name,
            Tagline = Locks.Tagline,
            Description = Locks.Description,
            Category = Locks.Category,
            Accent = Locks.Accent,
            AutoApply = App.AutoApply,
            Model = App.Model,
        };
        var s = App.Switches;
        Uses = new SwitchesInput { MatUi = s.MatUi, Identity = s.Identity, Ai = s.Ai, Mail = s.Mail, Notify = s.Notify, Platform = s.Platform };
        Options = (await Builder.OptionValuesAsync(App, HttpContext.RequestAborted)).ToDictionary(p => p.Key, p => (string?)p.Value);
        return Page();
    }

    public async Task<IActionResult> OnPostSaveAsync(long id)
    {
        var (outcome, errors) = await Builder.SaveSettingsAsync(id, new BuilderSettingsInput(Input.Name, Input.Tagline, Input.Description, Input.Category, Input.Accent, Input.AutoApply, Input.Model),
            HttpContext.RequestAborted);
        if (errors.Count > 0)
        {
            foreach (var (field, message) in errors)
            {
                ModelState.AddModelError($"Input.{field}", message);
            }

            return await LoadAllAsync(id) ? Page() : NotFound();
        }

        if (outcome.Error is null)
        {
            this.Audit("builder.settings", Input.Name, "Name, look, model and how versions are applied");
        }

        return Done(id, outcome.Error, outcome.JobId is null ? "Settings saved." : "Settings saved: the installed app is deployed again with them.", "/Builder/Settings");
    }

    public async Task<IActionResult> OnPostIconAsync(long id, IFormFile? icon)
    {
        if (icon is null || icon.Length == 0)
        {
            return Done(id, "Choose an SVG file.", null, "/Builder/Settings");
        }

        if (icon.Length > SvgIcon.MaxBytes)
        {
            return Done(id, $"The icon is larger than {SvgIcon.MaxBytes / 1024} KB.", null, "/Builder/Settings");
        }

        using var reader = new StreamReader(icon.OpenReadStream());
        var outcome = await Builder.SetIconAsync(id, await reader.ReadToEndAsync(HttpContext.RequestAborted), HttpContext.RequestAborted);
        return Done(id, outcome.Error, "The icon is yours now: every version keeps it.", "/Builder/Settings");
    }

    public async Task<IActionResult> OnPostIconResetAsync(long id)
    {
        var outcome = await Builder.SetIconAsync(id, null, HttpContext.RequestAborted);
        return Done(id, outcome.Error, "The AI draws the icon again with the next version.", "/Builder/Settings");
    }

    public async Task<IActionResult> OnPostSwitchesAsync(long id)
    {
        var outcome = await Builder.SetSwitchesAsync(id, new BuilderSwitches(Uses.MatUi, Uses.Identity, Uses.Ai, Uses.Mail, Uses.Notify, Uses.Platform), HttpContext.RequestAborted);
        if (outcome.Error is not null)
        {
            return Done(id, outcome.Error, null, "/Builder/Settings");
        }

        return outcome.JobId is null ? Done(id, null, "Saved: the first version is written with them.", "/Builder/Settings") : RedirectToPage("/Builder/App", null, new { id }, "live");
    }

    public async Task<IActionResult> OnPostOptionsAsync(long id)
    {
        var (outcome, _) = await Builder.SetOptionsAsync(id, Options, HttpContext.RequestAborted);
        return Done(id, outcome.Error, "The options are saved: the installed app is deployed again with them.", "/Builder/Settings");
    }

    private async Task<bool> LoadAllAsync(long id)
    {
        if (!await LoadAsync(id))
        {
            return false;
        }

        Locks = BuilderLocks.FromJson(App.LocksJson);
        Models = await _ai.ModelsAsync(HttpContext.RequestAborted);
        Variables = IsInstalled && _catalog.Get(Installed!.CatalogId) is { } entry ? entry.Variables.Where(v => !v.Hidden).ToList() : [];
        return true;
    }

    public sealed class SettingsInput
    {
        [StringLength(BuilderRules.MaxName)]
        public string? Name { get; set; }

        [StringLength(90)]
        public string? Tagline { get; set; }

        [StringLength(600)]
        public string? Description { get; set; }

        public string? Category { get; set; }

        [RegularExpression("^#[0-9a-fA-F]{6}$", ErrorMessage = "A colour as #rrggbb.")]
        public string? Accent { get; set; }

        public bool AutoApply { get; set; } = true;

        [StringLength(120)]
        public string? Model { get; set; }
    }

    public sealed class SwitchesInput
    {
        public bool MatUi { get; set; }

        public bool Identity { get; set; }

        public bool Ai { get; set; }

        public bool Mail { get; set; }

        public bool Notify { get; set; }

        public bool Platform { get; set; }
    }
}
