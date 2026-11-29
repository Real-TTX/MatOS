using MatOS.Services.Cloud;
using MatOS.Services.Data;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>
/// Where a person approves the link of a MatOS (docs/SERVICES.md "Linking a MatOS"): <c>/link?code=...</c> leads here (after the sign-in, or the sign-up
/// and the sign-in). It shows the code, the network and the version of the MatOS that asks, and links it or refuses it.
/// </summary>
public sealed class LinkModel(CloudAccounts accounts, DeviceLinks links) : PortalPageModel
{
    [BindProperty(SupportsGet = true)]
    public string? Code { get; set; }

    [BindProperty]
    public string Label { get; set; } = "";

    public DeviceLink? Pending { get; private set; }

    public bool Unknown { get; private set; }

    public bool Linked { get; private set; }

    public bool Denied { get; private set; }

    public string LinkedLabel { get; private set; } = "";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        await FindAsync();
        Label = Pending?.Label ?? "";
        return Page();
    }

    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (!await FindAsync())
        {
            return Page();
        }

        if (await links.ApproveAsync(Pending!, Me, Label, HttpContext.RequestAborted) is { } error)
        {
            ModelState.AddModelError(string.Empty, PortalViews.Words(error));
            return Page();
        }

        Linked = true;
        LinkedLabel = Pending!.Label;
        return Page();
    }

    public async Task<IActionResult> OnPostDenyAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (await FindAsync())
        {
            await links.DenyAsync(Pending!, HttpContext.RequestAborted);
            Denied = true;
        }

        return Page();
    }

    private async Task<bool> FindAsync()
    {
        var normalized = CloudKeys.NormalizeUserCode(Code);
        Code = normalized is null ? Code?.Trim() : CloudKeys.FormatUserCode(normalized);
        if (string.IsNullOrEmpty(Code))
        {
            return false;
        }

        Pending = await links.PendingAsync(Code, HttpContext.RequestAborted);
        Unknown = Pending is null;
        return Pending is not null;
    }
}
