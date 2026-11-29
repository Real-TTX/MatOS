using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Services.Pages.Account;

/// <summary>The link that makes a new e-mail address the account's (sent to that address from the settings of the account).</summary>
public sealed class EmailModel(CloudAccounts accounts) : PortalPageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    public bool Valid { get; private set; }

    public bool Done { get; private set; }

    public async Task OnGetAsync() => Valid = await accounts.IsValidTokenAsync(Token, Data.AccountTokenPurpose.Email, HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostAsync()
    {
        Done = await accounts.ConfirmEmailAsync(Token, HttpContext.RequestAborted) is not null;
        Valid = Done;
        return Done ? Page() : new PageResult { StatusCode = StatusCodes.Status400BadRequest };
    }
}
