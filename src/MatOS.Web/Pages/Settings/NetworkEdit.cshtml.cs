using MatOS.Core.Entities;
using MatOS.Core.Networks;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Settings;

/// <summary>
/// A group of networks (docs/ARCHITECTURE.md "Networks"): made with a name (its network through MatDock, with MatOS's mark), renamed (its network stays), removed only
/// while no app is in it. The apps join a group on their tab Network or when they are installed.
/// </summary>
public class NetworkEditModel : PageModel
{
    private readonly NetworkService _networks;

    public NetworkEditModel(NetworkService networks)
    {
        _networks = networks;
    }

    /// <summary>The id of the group to change; null for a new one.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Id { get; set; }

    [BindProperty]
    public string? Name { get; set; }

    public NetworkGroup? Group { get; private set; }

    /// <summary>The apps that chose the group: while there are any it stays.</summary>
    public List<InstalledApp> Members { get; private set; } = [];

    /// <summary>Why networks cannot be made now, or null.</summary>
    public string? Unavailable { get; private set; }

    public bool IsEdit => Group is not null;

    [TempData] public string? StatusMessage { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        Name = Group?.Name;
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        if (Group is { } group)
        {
            if (await _networks.RenameGroupAsync(group.Id, Name, ct) is { } problem)
            {
                ModelState.AddModelError(nameof(Name), problem);
                return Page();
            }

            this.Audit("network.change", group.Id, Name?.Trim());
            StatusMessage = $"The group is called {Name?.Trim()} now.";
            return RedirectToPage("/Settings/Networks");
        }

        var (made, error) = await _networks.CreateGroupAsync(Name, ct);
        if (made is null)
        {
            ModelState.AddModelError(nameof(Name), error ?? "The group could not be made.");
            this.AuditFailed("network.create", Name?.Trim(), error);
            return Page();
        }

        this.Audit("network.create", made.Id, $"{made.Name} ({made.Network}{(made.Subnet is { } subnet ? ", " + subnet : string.Empty)})");
        StatusMessage = $"The group {made.Name} is made. Put apps into it on their tab Network, or when you install them.";
        return RedirectToPage("/Settings/Networks");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadAsync() || Group is not { } group)
        {
            return NotFound();
        }

        var error = await _networks.DeleteGroupAsync(group.Id, HttpContext.RequestAborted);
        HttpContext.Audit("network.delete", group.Id, error, error is null ? Core.Logging.AuditOutcome.Succeeded : Core.Logging.AuditOutcome.Failed);
        if (error is not null)
        {
            Name = group.Name;
            ModelState.AddModelError(string.Empty, error);
            return Page();
        }

        StatusMessage = $"The group {group.Name} is removed.";
        return RedirectToPage("/Settings/Networks");
    }

    private async Task<bool> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        Unavailable = await _networks.UnavailableAsync(ct);
        if (string.IsNullOrEmpty(Id))
        {
            return true;
        }

        Group = (await _networks.GroupsAsync(ct)).FirstOrDefault(g => g.Id == Id);
        if (Group is null)
        {
            return false;
        }

        Members = await _networks.AppsInGroupAsync(Group.Id, ct);
        return true;
    }
}
