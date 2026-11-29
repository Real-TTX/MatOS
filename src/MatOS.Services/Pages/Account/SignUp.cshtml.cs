using System.ComponentModel.DataAnnotations;
using MatOS.Core.Setup;
using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>The sign-up (docs/SERVICES.md "Mattiverse accounts"): e-mail and password, then the link of the mail. It says the same for a known address.</summary>
public sealed class SignUpModel(CloudAccounts accounts, IMailSender sender) : PortalPageModel
{
    [BindProperty]
    public InputModel Input { get; set; } = new();

    [BindProperty(SupportsGet = true)]
    public string? ReturnUrl { get; set; }

    public bool Sent { get; private set; }

    public bool Closed => !sender.CanSend;

    /// <summary>The address of the portal to go on to after the sign-in (the link of a MatOS), kept through the pages.</summary>
    public string ReturnQuery => PortalReturn.Query(ReturnUrl);

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Please enter your e-mail address.")]
        [StringLength(254)]
        public string Email { get; set; } = "";

        [Required(ErrorMessage = "Please choose a password.")]
        [StringLength(128)]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
        public string ConfirmPassword { get; set; } = "";
    }

    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (AccountRules.NormalizeEmail(Input.Email) is null)
        {
            ModelState.AddModelError("Input.Email", "Please enter a valid e-mail address.");
        }
        else if (AccountRules.PasswordProblem(Input.Password, Input.Email) is { } problem)
        {
            ModelState.AddModelError("Input.Password", problem);
        }

        if (!ModelState.IsValid)
        {
            return Page();
        }

        switch (await accounts.SignUpAsync(Input.Email, Input.Password, HttpContext.ClientIp(), HttpContext.RequestAborted))
        {
            case SignUpStatus.Sent:
                Sent = true;
                Input.Email = AccountRules.NormalizeEmail(Input.Email)!;
                return Page();
            case SignUpStatus.TooMany:
                ModelState.AddModelError(string.Empty, "Too many new accounts from your connection today. Please try again tomorrow.");
                break;
            case SignUpStatus.Closed:
                break;
            default:
                ModelState.AddModelError(string.Empty, "Please check the e-mail address and the password.");
                break;
        }

        return Page();
    }
}
