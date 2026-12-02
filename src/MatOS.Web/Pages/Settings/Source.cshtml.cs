using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Sources;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Settings;

/// <summary>
/// One app source (docs/ARCHITECTURE.md "App sources"): added (no id) or changed. The form (name, the address of the repository, a branch, a folder, an access
/// token kept protected and never shown again, on or off), and for a source that is there its state: the last fetch, its apps in the store, the problems of its
/// files, Fetch now and Delete. Adding says plainly that its apps run with access to this computer's Docker.
/// </summary>
public class SourceModel : PageModel
{
    private readonly AppSourceService _sources;

    public SourceModel(AppSourceService sources)
    {
        _sources = sources;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    /// <summary>The source and what the catalog made of it; null while one is added.</summary>
    public AppSourceView? View { get; private set; }

    public bool IsEdit => View is not null;

    public int Installed => View?.Installed ?? 0;

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    public class InputModel
    {
        [Required(ErrorMessage = "Please give the source a name.")]
        [StringLength(60, ErrorMessage = "A name has at most 60 characters.")]
        public string Name { get; set; } = string.Empty;

        [Required(ErrorMessage = "Please enter the address of the repository.")]
        [StringLength(500)]
        public string Url { get; set; } = string.Empty;

        [StringLength(200)]
        public string? Branch { get; set; }

        [StringLength(300)]
        public string? Path { get; set; }

        [StringLength(1000)]
        public string? Token { get; set; }

        public bool RemoveToken { get; set; }

        public bool Enabled { get; set; } = true;
    }

    public async Task<IActionResult> OnGetAsync(long? id)
    {
        if (id is null)
        {
            return Page();
        }

        if (!await LoadAsync(id.Value))
        {
            return NotFound();
        }

        var source = View!.Source;
        Input = new InputModel { Name = source.Name, Url = source.Url, Branch = source.Branch, Path = source.Path, Enabled = source.Enabled };
        return Page();
    }

    public async Task<IActionResult> OnPostAsync(long? id)
    {
        var ct = HttpContext.RequestAborted;
        if (id is not null && !await LoadAsync(id.Value))
        {
            return NotFound();
        }

        var input = new AppSourceInput(Input.Name, Input.Url, Input.Branch, Input.Path, Input.Enabled);
        var hasToken = !Input.RemoveToken && (!string.IsNullOrWhiteSpace(Input.Token) || View?.Source.TokenProtected is not null);
        if (ModelState.IsValid)
        {
            foreach (var error in await _sources.ValidateAsync(id, input, hasToken, ct))
            {
                ModelState.AddModelError(string.Empty, error);
            }
        }

        if (!ModelState.IsValid)
        {
            Input.Token = null;
            return Page();
        }

        if (id is null)
        {
            var (source, _) = await _sources.AddAsync(input, Input.Token, ct);
            this.Audit("source.add", source.Name, input.Url);
            StatusMessage = $"{source.Name} was added and is being fetched: its apps show in the store once it is done.";
            return RedirectToPage(new { id = source.Id });
        }

        var job = await _sources.UpdateAsync(id.Value, input, Input.Token, Input.RemoveToken, ct);
        this.Audit("source.change", Input.Name.Trim(), input.Url);
        StatusMessage = job is not null ? $"{Input.Name.Trim()} was saved and is being fetched again." : $"{Input.Name.Trim()} was saved.";
        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostFetchAsync(long id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        if (await _sources.QueueFetchAsync(id, HttpContext.RequestAborted) is null)
        {
            StatusMessage = $"{View!.Source.Name} is switched off: switch it on to fetch it.";
            IsError = true;
        }
        else
        {
            StatusMessage = $"Fetching {View!.Source.Name}: this page shows when it is done.";
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostDeleteAsync(long id)
    {
        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        await _sources.DeleteAsync(id, HttpContext.RequestAborted);
        this.Audit("source.remove", View!.Source.Name);
        StatusMessage = $"{View!.Source.Name} was removed: its apps left the store.";
        return RedirectToPage("/Settings/Store");
    }

    private async Task<bool> LoadAsync(long id)
    {
        View = (await _sources.ViewsAsync(HttpContext.RequestAborted)).FirstOrDefault(v => v.Source.Id == id);
        return View is not null;
    }
}
