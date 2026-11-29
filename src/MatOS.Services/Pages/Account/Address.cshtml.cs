using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Instances;
using MatOS.Services.Pages.DynDns;
using MatOS.Services.Tunnel;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Services.Pages.Account;

/// <summary>
/// One address of the account (<c>?name=</c>), or a new one: for a MatOS (assigned to one of the account's installations, or to none) or for a router
/// (its key shown once, with the settings of the DynDNS page). Assigning, a new key, giving it back.
/// </summary>
public sealed class AddressModel(CloudAccounts accounts, CloudAddresses addresses, TunnelRegistry registry, ServicesOptions options) : PortalPageModel
{
    public ServicesOptions Options => options;

    [BindProperty(SupportsGet = true, Name = "name")]
    public string? Name { get; set; }

    [BindProperty]
    public string Kind { get; set; } = "matos";

    [BindProperty]
    public long? InstallationId { get; set; }

    public Instance? Existing { get; private set; }

    public IReadOnlyList<Installation> Installations { get; private set; } = [];

    /// <summary>The settings of a name of a router with its key: shown once, after it was made or got a new key.</summary>
    public DynDnsSettings? NewKey { get; private set; }

    public string? KeyText { get; private set; }

    public bool Connected => Existing is not null && registry.Get(Existing.Name) is not null;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        return await LoadAsync() || string.IsNullOrEmpty(Name) ? Page() : NotFound();
    }

    /// <summary>A new address.</summary>
    public async Task<IActionResult> OnPostAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        Installations = await addresses.InstallationsAsync(Me.Id, HttpContext.RequestAborted);
        var dynDns = Kind == "dyndns";
        var result = await addresses.CreateAsync(Me, Name, dynDns, dynDns ? null : InstallationId, HttpContext.ClientIp(), HttpContext.RequestAborted);
        if (!result.Ok)
        {
            ModelState.AddModelError("Name", PortalViews.Words(result.Error));
            return Page();
        }

        var made = result.Value!;
        if (dynDns)
        {
            NewKey = new DynDnsSettings(options, made.Name, made.Key);
            KeyText = made.Key;
            return Page();
        }

        Flash($"{made.Name}.{options.Zone} is yours." + (InstallationId is null ? " Assign it to a MatOS, or use it there in Settings, Address." : " Use it in that MatOS: Settings, Address."));
        return RedirectToPage("/Account/Addresses");
    }

    public async Task<IActionResult> OnPostAssignAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        var result = await addresses.AssignAsync(Me, Name ?? "", InstallationId, HttpContext.RequestAborted);
        if (!result.Ok)
        {
            await LoadAsync();
            ModelState.AddModelError(string.Empty, PortalViews.Words(result.Error));
            return Existing is null ? NotFound() : Page();
        }

        Flash("Saved.");
        return RedirectToPage(new { name = result.Value!.Name });
    }

    public async Task<IActionResult> OnPostKeyAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        var result = await addresses.NewKeyAsync(Me, Name ?? "", HttpContext.RequestAborted);
        if (!result.Ok)
        {
            await LoadAsync();
            ModelState.AddModelError(string.Empty, PortalViews.Words(result.Error));
            return Existing is null ? NotFound() : Page();
        }

        await LoadAsync();
        NewKey = new DynDnsSettings(options, result.Value!.Name, result.Value.Key);
        KeyText = result.Value.Key;
        return Page();
    }

    public async Task<IActionResult> OnPostReleaseAsync()
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        var result = await addresses.ReleaseAsync(Me, Name ?? "", HttpContext.RequestAborted);
        if (!result.Ok)
        {
            await LoadAsync();
            ModelState.AddModelError(string.Empty, PortalViews.Words(result.Error));
            return Existing is null ? NotFound() : Page();
        }

        Flash($"{NameRules.Normalize(Name)}.{options.Zone} was given back.");
        return RedirectToPage("/Account/Addresses");
    }

    private async Task<bool> LoadAsync()
    {
        Installations = await addresses.InstallationsAsync(Me.Id, HttpContext.RequestAborted);
        if (string.IsNullOrEmpty(Name))
        {
            return false;
        }

        var normalized = NameRules.Normalize(Name);
        Existing = (await addresses.ListAsync(Me.Id, HttpContext.RequestAborted)).FirstOrDefault(i => i.Name == normalized);
        return Existing is not null;
    }
}
