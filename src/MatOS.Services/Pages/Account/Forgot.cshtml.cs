using System.ComponentModel.DataAnnotations;
using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>"Forgot your password?": a link by mail; the page says the same whether an account has the address or not.</summary>
public sealed class ForgotModel(CloudAccounts accounts) : PortalPageModel
{
    [BindProperty]
    [Required(ErrorMessage = "Please enter your e-mail address.")]
    [StringLength(254)]
    public string Email { get; set; } = "";

    public bool Sent { get; private set; }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        await accounts.ForgotAsync(Email, HttpContext.RequestAborted);
        Sent = true;
        return Page();
    }
}
