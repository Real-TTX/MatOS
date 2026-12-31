using System.ComponentModel.DataAnnotations;
using MatOS.Services.Admin;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Services.Pages.Admin;

/// <summary>
/// The first administrator, with the setup code of the log (<see cref="FirstAdmin"/>). Only while no account exists: after that the gate
/// (<see cref="AdminArea.GateAsync"/>) leads to the admin area instead.
/// </summary>
[AllowAnonymous]
public sealed class SetupModel(AdminAccounts accounts, FirstAdmin first) : PageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Please enter the setup code.")]
        [StringLength(64)]
        public string Code { get; set; } = "";

        [Required(ErrorMessage = "Please enter your e-mail address.")]
        [StringLength(256)]
        [EmailAddress(ErrorMessage = "Please enter an e-mail address.")]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Please choose a password.")]
        [MinLength(AdminAccounts.MinPasswordLength, ErrorMessage = "The password must be at least 8 characters.")]
        [StringLength(256)]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [Required(ErrorMessage = "Please enter the password again.")]
        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
        public string ConfirmPassword { get; set; } = "";
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var ct = HttpContext.RequestAborted;
        User? user = null;
        // The account and the end of the code belong together: a browser that goes away in between must not leave the one without the other.
        if (!await first.UseAsync(Input.Code, async () => user = await accounts.CreateAsync(Input.Email, "Administrator", Input.Password, CancellationToken.None), ct))
        {
            ModelState.AddModelError("Input.Code", "This is not the setup code.");
            return Page();
        }

        var session = await accounts.StartSessionAsync(user!, Request.Headers.UserAgent.ToString(), HttpContext.ClientIp().ToString(), ct);
        await HttpContext.SignInAsync(AdminAuth.Scheme, AdminAuth.Principal(user!, session.Token), new AuthenticationProperties { IsPersistent = true });
        return LocalRedirect(AdminArea.Path);
    }
}
