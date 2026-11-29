using System.ComponentModel.DataAnnotations;
using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>
/// The account (docs/SERVICES.md "The portal"): who, another e-mail address, the signed-in browsers, the password, the second step, and deleting the
/// account and its data. Every change asks for the current password, counted by the guard of the sign-in.
/// </summary>
public sealed class SettingsModel(CloudAccounts accounts, CloudAddresses addresses) : PortalPageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Tab { get; set; }

    [BindProperty]
    [DataType(DataType.Password)]
    public string? Current { get; set; }

    [BindProperty]
    [DataType(DataType.Password)]
    public string? NewPassword { get; set; }

    [BindProperty]
    [DataType(DataType.Password)]
    public string? Repeat { get; set; }

    [BindProperty]
    public string? NewEmail { get; set; }

    [BindProperty]
    public bool Sure { get; set; }

    public IReadOnlyList<AccountSession> Sessions { get; private set; } = [];

    public string CurrentHash => User.AccountToken() is { } token && CloudKeys.LooksLikeToken(token) ? CloudKeys.Hash(token) : "";

    public int AddressCount { get; private set; }

    public int Limit { get; private set; }

    public int RecoveryLeft => accounts.RecoveryCodesLeft(Me);

    public TabBarModel Tabs => new()
    {
        Tabs =
        [
            new TabItem { Title = "General", Href = "/account/settings", Icon = "user", Active = Tab is not ("password" or "security" or "delete") },
            new TabItem { Title = "Password", Href = "/account/settings?tab=password", Icon = "key", Active = Tab == "password" },
            new TabItem { Title = "Second step", Href = "/account/settings?tab=security", Icon = "shield", Active = Tab == "security" },
            new TabItem { Title = "Delete", Href = "/account/settings?tab=delete", Icon = "trash", Active = Tab == "delete" },
        ],
    };

    public async Task<IActionResult> OnGetAsync() => await LoadAsync() ? Page() : Challenge(PortalAuth.Scheme);

    public async Task<IActionResult> OnPostPasswordAsync()
    {
        Tab = "password";
        if (!await LoadAsync())
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (NewPassword != Repeat)
        {
            ModelState.AddModelError(nameof(Repeat), "The passwords do not match.");
            return Page();
        }

        if (await accounts.ChangePasswordAsync(Me, Current, NewPassword, User.AccountToken(), HttpContext.ClientIp(), HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError(problem.StartsWith("The current", StringComparison.Ordinal) || problem.StartsWith("Too many", StringComparison.Ordinal) ? nameof(Current) : nameof(NewPassword), problem);
            return Page();
        }

        Flash("Your password is changed. Your other sessions were signed out.");
        return RedirectToPage(new { tab = "password" });
    }

    public async Task<IActionResult> OnPostEmailAsync()
    {
        if (!await LoadAsync())
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (await accounts.ChangeEmailAsync(Me, Current, NewEmail, HttpContext.ClientIp(), HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError(problem.Contains("password", StringComparison.OrdinalIgnoreCase) || problem.StartsWith("Too many", StringComparison.Ordinal) ? nameof(Current) : nameof(NewEmail), problem);
            return Page();
        }

        Flash("If the address is free, a link is on its way there. Your address changes when it is opened.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostEndSessionAsync(long sessionId)
    {
        if (!await LoadAsync())
        {
            return Challenge(PortalAuth.Scheme);
        }

        var ended = await accounts.EndSessionAsync(Me.Id, sessionId, HttpContext.RequestAborted);
        Flash(ended ? "The session was signed out." : "That session is gone already.", !ended);
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostSignOutOthersAsync()
    {
        if (!await LoadAsync())
        {
            return Challenge(PortalAuth.Scheme);
        }

        var count = await accounts.EndOtherSessionsAsync(Me.Id, User.AccountToken(), HttpContext.RequestAborted);
        Flash(count == 0 ? "No other session was signed in." : count == 1 ? "One other session was signed out." : $"{count} other sessions were signed out.");
        return RedirectToPage();
    }

    public async Task<IActionResult> OnPostDisableStepAsync()
    {
        Tab = "security";
        if (!await LoadAsync())
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (await accounts.DisableSecondStepAsync(Me, Current, HttpContext.ClientIp(), HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError(nameof(Current), problem);
            return Page();
        }

        Flash("The second step is off.");
        return RedirectToPage(new { tab = "security" });
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        Tab = "delete";
        if (!await LoadAsync())
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (!Sure)
        {
            ModelState.AddModelError(nameof(Sure), "Please confirm that you want to delete the account.");
            return Page();
        }

        if (await accounts.DeleteAsync(Me, Current, HttpContext.ClientIp(), HttpContext.RequestAborted) is { } problem)
        {
            ModelState.AddModelError(nameof(Current), problem);
            return Page();
        }

        await HttpContext.SignOutAsync(PortalAuth.Scheme);
        return Redirect("/?deleted=1");
    }

    private async Task<bool> LoadAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return false;
        }

        Sessions = await accounts.SessionsAsync(Me.Id, HttpContext.RequestAborted);
        AddressCount = (await addresses.ListAsync(Me.Id, HttpContext.RequestAborted)).Count;
        Limit = addresses.LimitOf(Me);
        return true;
    }
}
