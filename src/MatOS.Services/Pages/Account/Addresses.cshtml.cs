using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Tunnel;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>The free addresses of the account: for which MatOS (or a router), the mode, the state; a new one and each one's page.</summary>
public sealed class AddressesModel(CloudAccounts accounts, CloudAddresses addresses, TunnelRegistry registry, ServicesOptions options) : PortalPageModel
{
    public ServicesOptions Options => options;

    public IReadOnlyList<Instance> Names { get; private set; } = [];

    public IReadOnlyList<Installation> Installations { get; private set; } = [];

    public int Limit { get; private set; }

    public bool Connected(string name) => registry.Get(name) is not null;

    public string AssignedTo(Instance instance) => instance.DynDnsOnly ? "A router or a script"
        : Installations.FirstOrDefault(i => i.Id == instance.InstallationId)?.Label ?? "No MatOS";

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        Names = await addresses.ListAsync(Me.Id, HttpContext.RequestAborted);
        Installations = await addresses.InstallationsAsync(Me.Id, HttpContext.RequestAborted);
        Limit = addresses.LimitOf(Me);
        return Page();
    }
}
