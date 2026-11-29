using System.ComponentModel.DataAnnotations;
using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>The link of "Forgot your password?": a new password, and every session of the account ends.</summary>
public sealed class ResetModel(CloudAccounts accounts) : PortalPageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    [BindProperty]
    public InputModel Input { get; set; } = new();

    public bool Valid { get; private set; }

    public bool Done { get; private set; }

    public sealed class InputModel
    {
        [Required(ErrorMessage = "Please choose a password.")]
        [StringLength(128)]
        [DataType(DataType.Password)]
        public string Password { get; set; } = "";

        [DataType(DataType.Password)]
        [Compare(nameof(Password), ErrorMessage = "The passwords do not match.")]
        public string ConfirmPassword { get; set; } = "";
    }

    public async Task OnGetAsync() => Valid = await accounts.IsValidTokenAsync(Token, Data.AccountTokenPurpose.Reset, HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostAsync()
    {
        Valid = await accounts.IsValidTokenAsync(Token, Data.AccountTokenPurpose.Reset, HttpContext.RequestAborted);
        if (!Valid || !ModelState.IsValid)
        {
            return Page();
        }

        if (await accounts.ResetAsync(Token, Input.Password, HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError("Input.Password", problem);
            return Page();
        }

        Done = true;
        return Page();
    }
}
