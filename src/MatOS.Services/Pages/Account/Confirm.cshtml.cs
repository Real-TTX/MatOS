using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Services.Pages.Account;

/// <summary>
/// The link of the confirmation mail. Opening it shows a button (a POST does the work): a scanner of a mail program that opens every link confirms
/// nothing.
/// </summary>
public sealed class ConfirmModel(CloudAccounts accounts) : PortalPageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Token { get; set; }

    public bool Valid { get; private set; }

    public bool Done { get; private set; }

    public async Task OnGetAsync() => Valid = await accounts.IsValidTokenAsync(Token, Data.AccountTokenPurpose.Confirm, HttpContext.RequestAborted);

    public async Task<IActionResult> OnPostAsync()
    {
        Done = await accounts.ConfirmAsync(Token, HttpContext.RequestAborted) is not null;
        Valid = Done;
        return Done ? Page() : new PageResult { StatusCode = StatusCodes.Status400BadRequest };
    }
}
