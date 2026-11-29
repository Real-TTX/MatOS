using MatOS.Services.Cloud;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>Ends the session on the server and the cookie (a POST from the menu; the page itself only offers the button).</summary>
public sealed class SignOutModel(CloudAccounts accounts) : PortalPageModel
{
    public void OnGet()
    {
    }

    public async Task<IActionResult> OnPostAsync()
    {
        await accounts.EndSessionAsync(User.AccountToken(), HttpContext.RequestAborted);
        await HttpContext.SignOutAsync(PortalAuth.Scheme);
        return Redirect("/account/signin");
    }
}
