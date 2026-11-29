using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Tunnel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Pages.Account;

/// <summary>One linked MatOS: its state, its addresses, its last port check; renaming and unlinking it.</summary>
public sealed class InstanceModel(
    CloudAccounts accounts, CloudAddresses addresses, ServicesDbContext db, TunnelRegistry registry, ServicesOptions options, TimeProvider time) : PortalPageModel
{
    public ServicesOptions Options => options;

    public InstallationRowView Row { get; private set; } = default!;

    [BindProperty]
    public string Label { get; set; } = "";

    public bool Connected(string name) => registry.Get(name) is not null;

    public async Task<IActionResult> OnGetAsync(long id)
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        if (!await LoadAsync(id))
        {
            return NotFound();
        }

        Label = Row.Installation.Label;
        return Page();
    }

    public async Task<IActionResult> OnPostRenameAsync(long id)
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        var installation = await db.Installations.FirstOrDefaultAsync(i => i.Id == id && i.AccountId == Me.Id, HttpContext.RequestAborted);
        if (installation is null)
        {
            return NotFound();
        }

        if (DeviceLinks.CleanLabel(Label) is not { } label)
        {
            ModelState.AddModelError(nameof(Label), "Please give it a name.");
            await LoadAsync(id);
            return Page();
        }

        installation.Label = label;
        await db.SaveChangesAsync(HttpContext.RequestAborted);
        Flash("Saved.");
        return RedirectToPage(new { id });
    }

    /// <summary>Unlinks it: the installation goes, its key stops; its names stay with the account, assigned to none, with new keys.</summary>
    public async Task<IActionResult> OnPostUnlinkAsync(long id)
    {
        if (!await LoadAccountAsync(accounts))
        {
            return Challenge(PortalAuth.Scheme);
        }

        var installation = await db.Installations.FirstOrDefaultAsync(i => i.Id == id && i.AccountId == Me.Id, HttpContext.RequestAborted);
        if (installation is null)
        {
            return NotFound();
        }

        await addresses.DetachAsync(installation, HttpContext.RequestAborted);
        db.Installations.Remove(installation);
        await db.SaveChangesAsync(HttpContext.RequestAborted);
        Flash($"{installation.Label} is unlinked.");
        return RedirectToPage("/Account/Index");
    }

    private async Task<bool> LoadAsync(long id)
    {
        var installation = (await addresses.InstallationsAsync(Me.Id, HttpContext.RequestAborted)).FirstOrDefault(i => i.Id == id);
        if (installation is null)
        {
            return false;
        }

        var names = await addresses.ListAsync(Me.Id, HttpContext.RequestAborted);
        Row = PortalViews.Row(installation, names, registry, time.GetUtcNow().UtcDateTime);
        return true;
    }
}
