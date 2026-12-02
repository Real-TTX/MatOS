using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Integrations;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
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
    private readonly UserService _users;

    public GroupEditModel(MatIdentityPeople people, UserService users)
    {
        _people = people;
        _users = users;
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

        var ct = HttpContext.RequestAborted;
        try
        {
            var actor = await PeopleView.ActorAsync(this, _users);
            if (IsEdit)
            {
                var renamed = await _people.RenameGroupAsync(Id!, Name.Trim(), actor, ct);
                this.Audit("group.change", renamed.Name, Group!.Name == renamed.Name ? "Saved" : "Renamed from " + Group.Name);
                StatusMessage = "Saved.";
                IsError = false;
                return Redirect(PeopleView.GroupHref(renamed.Id));
            }

            var known = People.Select(p => p.Subject).ToHashSet(StringComparer.Ordinal);
            var members = PeopleView.SplitIds(Members).Where(known.Contains).ToList();
            var saved = await _people.SaveGroupAsync(null, Name.Trim(), members, actor, ct);
            this.Audit("group.create", saved.Name, PeopleView.Count(members.Count, "member"));
            PersonAccess.ForgetEveryone();
            StatusMessage = $"The group {saved.Name} is created. Now give it its apps.";
            IsError = false;
            return Redirect(PeopleView.GroupHref(saved.Id, "apps"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            ModelState.AddModelError(string.Empty, ex.Message);
            return Page();
        }
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!IsEdit)
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        try
        {
            var name = (await _people.GroupAsync(Id!, ct))?.Name ?? Id;
            await _people.DeleteGroupAsync(Id!, await PeopleView.ActorAsync(this, _users), ct);
            this.Audit("group.delete", name);
            PersonAccess.ForgetEveryone();
            StatusMessage = "The group is deleted; its members keep what they were given themselves.";
            IsError = false;
            return RedirectToPage("/People/Groups");
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
            return Redirect(PeopleView.GroupHref(Id!));
        }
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
