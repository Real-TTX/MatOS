using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using MatOS.Services.Tunnel;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>The start of the portal: the linked MatOS installations, online or not, their route and their addresses (docs/SERVICES.md "The portal").</summary>
public sealed class IndexModel(CloudAccounts accounts, CloudAddresses addresses, TunnelRegistry registry, ServicesOptions options, TimeProvider time) : PortalPageModel
{
    public ServicesOptions Options => options;

    public IReadOnlyList<InstallationRowView> Rows { get; private set; } = [];

    /// <summary>Names of the account for a MatOS that are assigned to none.</summary>
    public int SpareCount { get; private set; }

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        var names = await addresses.ListAsync(Me.Id, HttpContext.RequestAborted);
        var now = time.GetUtcNow().UtcDateTime;
        Rows = (await addresses.InstallationsAsync(Me.Id, HttpContext.RequestAborted)).Select(i => PortalViews.Row(i, names, registry, now)).ToList();
        SpareCount = names.Count(n => n.InstallationId is null && !n.DynDnsOnly);
        return Page();
    }
}
