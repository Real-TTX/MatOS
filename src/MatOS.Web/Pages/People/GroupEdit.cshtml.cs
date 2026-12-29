using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Integrations;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.People;

/// <summary>
/// The form of a group of MatIdentity (LIST-01: the page of a group is <see cref="GroupModel"/>, this is its form): its name, and the first members of a new group.
/// A rename is one PATCH of the name (the members are not sent again); Delete is here too.
/// </summary>
public class GroupEditModel : PageModel
{
    private readonly MatIdentityPeople _people;
    private readonly PeopleCommands _commands;

    public GroupEditModel(MatIdentityPeople people, PeopleCommands commands)
    {
        _people = people;
        _commands = commands;
    }

    [BindProperty(SupportsGet = true, Name = "id")]
    public string? Id { get; set; }

    public bool IsEdit => !string.IsNullOrEmpty(Id);

    [BindProperty]
    [Required(ErrorMessage = "Please enter a name.")]
    [StringLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The first members of a new group: their subjects as the picker posts them (joined by a comma).</summary>
    [BindProperty]
    public string? Members { get; set; }

    public IdentityGroup? Group { get; private set; }

    /// <summary>Every person of MatIdentity, by name (what a new group can start with).</summary>
    public IReadOnlyList<IdentityPerson> People { get; private set; } = [];

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return IsEdit ? NotFound() : RedirectToPage("/People/Groups");
        }

        if (Group is { } group)
        {
            Name = group.Name;
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await _commands.SaveGroupAsync(HttpContext, IsEdit ? Id : null, Name.Trim(), PeopleView.SplitIds(Members));
        if (!result.Ok)
        {
            ModelState.AddModelError(string.Empty, result.Message);
            return Page();
        }

        StatusMessage = result.Message;
        IsError = false;
        return Redirect(PeopleView.GroupHref(result.Id!, IsEdit ? null : "apps"));
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!IsEdit)
        {
            return NotFound();
        }

        var result = await _commands.DeleteGroupAsync(HttpContext, Id!);
        StatusMessage = result.Message;
        IsError = !result.Ok;
        return result.Ok ? RedirectToPage("/People/Groups") : Redirect(PeopleView.GroupHref(Id!));
    }

    private async Task<bool> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (!await _people.IsAvailableAsync(ct))
        {
            return false;
        }

        try
        {
            if (IsEdit)
            {
                Group = await _people.GroupAsync(Id!, ct);
                return Group is not null;
            }

            People = [.. (await _people.PeopleAsync(ct)).OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)];
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            ModelState.AddModelError(string.Empty, "MatIdentity could not be read: " + ex.Message);
            return !IsEdit;
        }
    }
}
