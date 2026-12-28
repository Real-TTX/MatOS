using MatOS.Web.Infrastructure;
using MatOS.Core.Logging;
using System.ComponentModel.DataAnnotations;
using MatOS.Core.Entities;
using MatOS.Core.Users;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.Users;

/// <summary>The form of an account of MatOS (a tab of People): how it signs in, its name, role and state, a new password; Delete (not one's own account, LIST-08).</summary>
public class EditModel : PageModel
{
    private readonly UserService _userService;
    private readonly DeviceRevocation _devices;

    public EditModel(UserService userService, DeviceRevocation devices)
    {
        _devices = devices;
        _userService = userService;
    }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool IsEdit => Input.Id is > 0;

    /// <summary>The account as it is stored (how it signs in, its dates); null for a new one.</summary>
    public User? Account { get; private set; }

    /// <summary>The account is the one signed in now: it cannot delete itself.</summary>
    public bool IsOwn => IsEdit && User.GetUserId() == Input.Id;

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public class InputModel
    {
        public long? Id { get; set; }

        [Required(ErrorMessage = "Please enter a username.")]
        [StringLength(128)]
        [RegularExpression(@"^[A-Za-z0-9._@-]+$", ErrorMessage = "Only letters, digits and . _ @ - are allowed.")]
        [Display(Name = "Username")]
        public string Username { get; set; } = string.Empty;

        [StringLength(256)]
        [Display(Name = "Display name")]
        public string? DisplayName { get; set; }

        [Display(Name = "Role")]
        public UserRole Role { get; set; } = UserRole.User;

        [Display(Name = "Active")]
        public bool IsActive { get; set; } = true;

        [MinLength(8, ErrorMessage = "The password must be at least 8 characters.")]
        [DataType(DataType.Password)]
        [Display(Name = "Password")]
        public string? Password { get; set; }

        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
        [Display(Name = "Confirm password")]
        public string? ConfirmPassword { get; set; }
    }

    public async Task<IActionResult> OnGetAsync(long? id)
    {
        if (id is > 0)
        {
            var user = await _userService.GetAsync(id.Value, HttpContext.RequestAborted);
            if (user is null)
            {
                return NotFound();
            }

            Account = user;
            Input = new InputModel
            {
                Id = user.Id,
                Username = user.Username,
                DisplayName = user.DisplayName,
                Role = user.Role,
                IsActive = user.IsActive
            };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (IsEdit)
        {
            Account = await _userService.GetAsync(Input.Id!.Value, HttpContext.RequestAborted);
        }

        if (!IsEdit && string.IsNullOrEmpty(Input.Password))
        {
            ModelState.AddModelError("Input.Password", "Please set a password.");
        }

        if (Input.Role == UserRole.Anonymous)
        {
            ModelState.AddModelError("Input.Role", "The \"Anonymous\" role is reserved for link shares.");
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        var displayName = Input.DisplayName ?? string.Empty;

        if (IsEdit)
        {
            var updated = await _userService.UpdateAsync(
                Input.Id!.Value, displayName, Input.Role, Input.IsActive, Input.Password, HttpContext.RequestAborted);
            if (!updated)
            {
                return NotFound();
            }

            // A new password, or an account that is switched off: the devices of the person have to sign in again.
            if (!Input.IsActive || !string.IsNullOrEmpty(Input.Password))
            {
                await _devices.EndAllAsync(Input.Id.Value, HttpContext.RequestAborted);
            }

            this.Audit("user.change", Input.Username, $"{Input.Role}" + (Input.IsActive ? string.Empty : ", deactivated") + (string.IsNullOrEmpty(Input.Password) ? string.Empty : ", a new password"));
            StatusMessage = "Account saved.";
        }
        else
        {
            if (await _userService.UsernameExistsAsync(Input.Username.Trim(), null, HttpContext.RequestAborted))
            {
                ModelState.AddModelError("Input.Username", "This username is already taken.");
                return Page();
            }

            await _userService.CreateAsync(Input.Username, displayName, Input.Password!, Input.Role, mustChangePassword: false, HttpContext.RequestAborted);
            this.Audit("user.create", Input.Username.Trim(), Input.Role.ToString());
            StatusMessage = "Account created.";
        }

        IsError = false;
        return RedirectToPage("/Users/Index");
    }

    public async Task<IActionResult> OnPostDeleteAsync(long id)
    {
        if (User.GetUserId() == id)
        {
            StatusMessage = "You cannot delete your own account.";
            IsError = true;
            return RedirectToPage(new { id });
        }

        var user = await _userService.GetAsync(id, HttpContext.RequestAborted);
        var deleted = user is not null && await _userService.DeleteAsync(id, HttpContext.RequestAborted);
        if (deleted)
        {
            this.Audit("user.delete", user!.Username);
        }

        StatusMessage = deleted ? "Account deleted." : "Account not found.";
        IsError = !deleted;
        return RedirectToPage("/Users/Index");
    }
}
