using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Integrations;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.People;

/// <summary>
/// The form of a person of MatIdentity (LIST-01: the page of a person is <see cref="PersonModel"/>, this is its form): name, user name, e-mail, whether they may sign in
/// and whether they are an administrator, the password (an invitation or a starting password for a new person, a new one only when asked for), and the groups of a new
/// person. Written to MatIdentity through SCIM; Delete is here too.
/// </summary>
public class EditModel : PageModel
{
    /// <summary>A new person gets an invitation to their address.</summary>
    public const string Invite = "invite";

    /// <summary>A new person signs in with a starting password.</summary>
    public const string StartPassword = "start";

    private readonly MatIdentityPeople _people;
    private readonly UserService _users;

    public EditModel(MatIdentityPeople people, UserService users)
    {
        _people = people;
        _users = users;
    }

    [BindProperty(SupportsGet = true, Name = "id")]
    public string? Id { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool IsEdit => !string.IsNullOrEmpty(Id);

    public IdentityPerson? Person { get; private set; }

    /// <summary>Every group of MatIdentity, by name (what a new person can join).</summary>
    public IReadOnlyList<IdentityGroup> Groups { get; private set; } = [];

    /// <summary>The names of the apps by client id (the line of a group).</summary>
    public IReadOnlyDictionary<string, string> AppNames { get; private set; } = new Dictionary<string, string>();

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Please enter a user name.")]
        [StringLength(128)]
        public string UserName { get; set; } = string.Empty;

        [Required(ErrorMessage = "Please enter a name.")]
        [StringLength(256)]
        public string DisplayName { get; set; } = string.Empty;

        [EmailAddress(ErrorMessage = "This is not an e-mail address.")]
        [StringLength(256)]
        public string? Email { get; set; }

        public bool IsActive { get; set; } = true;

        public bool Administrator { get; set; }

        /// <summary>A new person: <see cref="Invite"/> or <see cref="StartPassword"/>.</summary>
        public string PasswordMode { get; set; } = Invite;

        /// <summary>A person who is there: a new password is set (else the fields are not even shown).</summary>
        public bool SetPassword { get; set; }

        [StringLength(256)]
        public string? Password { get; set; }

        [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
        public string? ConfirmPassword { get; set; }

        /// <summary>The groups of a new person: their ids as the picker posts them (joined by a comma).</summary>
        public string? Groups { get; set; }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return IsEdit ? NotFound() : RedirectToPage("/People/Index");
        }

        if (Person is { } person)
        {
            Input = new InputModel
            {
                UserName = person.UserName,
                DisplayName = person.DisplayName,
                Email = person.Email,
                IsActive = person.Active,
                Administrator = person.Administrator,
            };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (!await LoadAsync())
        {
            return NotFound();
        }

        // The password counts only where the form asks for one: a starting password of a new person, or a new one that is asked for.
        var wantsPassword = IsEdit ? Input.SetPassword : Input.PasswordMode == StartPassword;
        if (!wantsPassword)
        {
            Input.Password = Input.ConfirmPassword = null;
            ModelState.Remove("Input.ConfirmPassword");
        }

        if (!IsEdit && !wantsPassword && string.IsNullOrWhiteSpace(Input.Email))
        {
            ModelState.AddModelError("Input.Email", "Give an e-mail address for the invitation, or set a starting password.");
        }

        if (wantsPassword && string.IsNullOrEmpty(Input.Password))
        {
            ModelState.AddModelError("Input.Password", IsEdit ? "Please enter the new password." : "Please enter a starting password.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var input = new IdentityPersonInput(Input.UserName.Trim(), Input.DisplayName.Trim(), Input.Email?.Trim(), Input.IsActive, Input.Administrator,
            wantsPassword ? Input.Password : null);
        try
        {
            var actor = await PeopleView.ActorAsync(this, _users);
            var saved = IsEdit ? await _people.UpdatePersonAsync(Id!, input, actor, ct) : await _people.CreatePersonAsync(input, actor, ct);
            var joined = new List<string>();
            if (!IsEdit)
            {
                foreach (var group in PeopleView.SplitIds(Input.Groups).Select(id => Groups.FirstOrDefault(g => g.Id == id)).OfType<IdentityGroup>())
                {
                    await _people.AddMembersAsync(group.Id, [saved.Subject], actor, ct);
                    joined.Add(group.Name);
                }

                // The row "Invite a person" of the list "Getting started" ticks off on its next look.
                HttpContext.RequestServices.GetRequiredService<MatOS.Core.Setup.GettingStartedService>().Forget();
            }

            HttpContext.RequestServices.GetRequiredService<PersonAccess>().Forget(saved.Subject);
            if (IsEdit && (!Input.IsActive || input.Password is not null || (Person!.Administrator && !Input.Administrator)))
            {
                // MatIdentity says it, too, but only once: a notice that is lost would leave the keys of their devices.
                await HttpContext.RequestServices.GetRequiredService<DeviceRevocation>().EndAllAsync(saved.Subject, CancellationToken.None);
            }

            this.Audit(IsEdit ? "person.change" : "person.create", saved.UserName, IsEdit
                ? (Input.Administrator ? "Administrator" : "Person") + (Input.IsActive ? string.Empty : ", deactivated") + (input.Password is null ? string.Empty : ", a new password")
                : (input.Password is null ? "Invited by mail" : "With a starting password") + (joined.Count == 0 ? string.Empty : ", in " + string.Join(", ", joined)));
            IsError = false;
            if (IsEdit)
            {
                StatusMessage = "Saved.";
                return Redirect(PeopleView.PersonHref(saved.Subject));
            }

            StatusMessage = (input.Password is null ? $"{saved.DisplayName} is created; MatIdentity sends the invitation to {saved.Email}." : $"{saved.DisplayName} is created.")
                + " Now give them their apps.";
            return Redirect(PeopleView.PersonHref(saved.Subject, "apps"));
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            this.AuditFailed(IsEdit ? "person.change" : "person.create", Input.UserName, ex.Message);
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
            var name = (await _people.PersonAsync(Id!, ct))?.UserName ?? Id;
            await _people.DeletePersonAsync(Id!, await PeopleView.ActorAsync(this, _users), ct);
            HttpContext.RequestServices.GetRequiredService<PersonAccess>().Forget(Id!);
            await HttpContext.RequestServices.GetRequiredService<DeviceRevocation>().EndAllAsync(Id!, CancellationToken.None);
            this.Audit("person.delete", name);
            StatusMessage = "The person is deleted, and signed out of every app.";
            IsError = false;
            return RedirectToPage("/People/Index");
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
            return Redirect(PeopleView.PersonHref(Id!));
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
                Person = await _people.PersonAsync(Id!, ct);
                return Person is not null;
            }

            Groups = [.. (await _people.GroupsAsync(ct)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
            AppNames = (await _people.AppsAsync(ct)).ToDictionary(a => a.ClientId, a => a.Name, StringComparer.Ordinal);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            ModelState.AddModelError(string.Empty, "MatIdentity could not be read: " + ex.Message);
            return !IsEdit;
        }
    }
}
