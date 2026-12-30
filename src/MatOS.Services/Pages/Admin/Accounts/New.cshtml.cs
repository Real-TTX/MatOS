using System.ComponentModel.DataAnnotations;
using MatOS.Services.Admin;
using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Services.Pages.Admin.Accounts;

/// <summary>
/// A Mattiverse account made by an administrator, for a person who cannot sign up (no System mail, a mail that does not arrive): the page shows a
/// link once, the administrator passes it on, and the person chooses the password with it. The administrator never knows a password.
/// </summary>
public sealed class NewModel(AccountAdmin admin) : PageModel
{
    [BindProperty]
    [Required(ErrorMessage = "Please enter an e-mail address.")]
    [StringLength(256)]
    [EmailAddress(ErrorMessage = "Please enter an e-mail address.")]
    public string Email { get; set; } = "";

    /// <summary>The link, in the answer to the form only: never in a cookie or an address of the admin area.</summary>
    public string? Link { get; private set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var (link, problem) = await admin.InviteAsync(Email, User.Email(), HttpContext.RequestAborted);
        if (problem is not null)
        {
            ModelState.AddModelError(nameof(Email), problem);
        }

        Link = link;
        return Page();
    }
}
