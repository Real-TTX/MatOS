using System.ComponentModel.DataAnnotations;
using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>
/// The sign-in of the portal: e-mail and password, then the second step when the account has one (the same page, with a protected ticket of five
/// minutes in the form, never in the address). Limited per address, per account and for everybody (<see cref="Admin.AccountGuard"/>).
/// </summary>
public sealed class SignInModel(CloudAccounts accounts) : PortalPageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public string? ErrorMessage { get; private set; }

    /// <summary>The ticket of the second step: set while the page asks for the code.</summary>
    public string? Ticket { get; private set; }

    public bool Unconfirmed { get; private set; }

    public bool Resent { get; private set; }

    public string ReturnQuery => PortalReturn.Query(ReturnUrl);

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Please enter your e-mail address.")]
        [StringLength(256)]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Please enter your password.")]
        [StringLength(256)]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        public bool RememberMe { get; set; } = true;
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var current = await HttpContext.AuthenticateAsync(PortalAuth.Scheme);
        return current.Succeeded ? LocalRedirect(PortalReturn.Safe(ReturnUrl)) : Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!ModelState.IsValid)
        {
            return Page();
        }

        var result = await accounts.SignInAsync(Input.Email, Input.Password, HttpContext.ClientIp(), HttpContext.RequestAborted);
        if (result.Account is not { } account)
        {
            ErrorMessage = result.Error;
            Unconfirmed = result.Unconfirmed;
            return Page();
        }

        if (result.NeedsSecondStep)
        {
            Ticket = accounts.SecondStepTicket(account, Input.RememberMe);
            return Page();
        }

        return await StartAsync(account, Input.RememberMe);
    }

    public async Task<IActionResult> OnPostCodeAsync(string? ticket, string? code)
    {
        var (account, remember, error) = await accounts.SecondStepAsync(ticket, code, HttpContext.ClientIp(), HttpContext.RequestAborted);
        if (account is null)
        {
            ErrorMessage = error;
            // A wrong code may be tried again on the same ticket while it lasts (the guard counts every try).
            Ticket = error is not null && error.StartsWith("The code", StringComparison.Ordinal) ? ticket : null;
            return Page();
        }

        return await StartAsync(account, remember);
    }

    public async Task<IActionResult> OnPostResendAsync(string? email)
    {
        await accounts.ResendConfirmationAsync(email, HttpContext.RequestAborted);
        Input.Email = email ?? "";
        Resent = true;
        return Page();
    }

    private async Task<IActionResult> StartAsync(Data.Account account, bool remember)
    {
        var token = await accounts.StartSessionAsync(account, Request.Headers.UserAgent.ToString(), HttpContext.ClientIp(), HttpContext.RequestAborted);
        await PortalAuth.SignInAsync(HttpContext, account, token, remember);
        return LocalRedirect(PortalReturn.Safe(ReturnUrl));
    }
}
