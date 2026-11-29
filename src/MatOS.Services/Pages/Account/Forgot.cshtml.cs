using System.ComponentModel.DataAnnotations;
using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>"Forgot your password?": a link by mail; the page says the same whether an account has the address or not.</summary>
public sealed class ForgotModel(CloudAccounts accounts, IMailSender sender) : PortalPageModel
{
    [BindProperty]
    [Required(ErrorMessage = "Please enter your e-mail address.")]
    [StringLength(254)]
    public string Email { get; set; } = "";

    public bool Sent { get; private set; }

    /// <summary>No System mail is set up: no link could go out, and the page says so.</summary>
    public bool Closed { get; private set; }

    public async Task OnGetAsync() => Closed = !await sender.CanSendAsync(HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostAsync()
    {
        Closed = !await sender.CanSendAsync(HttpContext.RequestAborted);
        if (Closed)
        {
            return Page();
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        await accounts.ForgotAsync(Email, HttpContext.RequestAborted);
        Sent = true;
        return Page();
    }
}
