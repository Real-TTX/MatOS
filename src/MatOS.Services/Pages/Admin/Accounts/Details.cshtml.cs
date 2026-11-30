using MatOS.Services.Admin;
using MatOS.Services.Cloud;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Tunnel;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Pages.Admin.Accounts;

/// <summary>
/// One Mattiverse account: its facts, its linked MatOS, its addresses, what administrators did to it, and the actions: the limit of addresses, a
/// confirmation by hand, block and unblock (with its names), delete.
/// </summary>
public sealed class DetailsModel(
    ServicesDbContext db, AccountAdmin admin, CloudAddresses addresses, TunnelRegistry registry, ServicesOptions options, TimeProvider time) : PageModel
{
    [BindProperty(SupportsGet = true)]
    public long Id { get; set; }

    [BindProperty]
    public string? Reason { get; set; }

    [BindProperty]
    public int? Limit { get; set; }

    public Data.Account Account { get; private set; } = default!;

    public IReadOnlyList<InstallationRowView> Installations { get; private set; } = [];

    public IReadOnlyList<Instance> Names { get; private set; } = [];

    public IReadOnlyList<AdminAction> History { get; private set; } = [];

    public int Sessions { get; private set; }

    public string Zone => options.Zone;

    public int DefaultLimit => options.Accounts.AddressesPerAccount;

    public async Task<IActionResult> OnGetAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        Limit = Account.AddressLimit;
        return Page();
    }

    public async Task<IActionResult> OnPostLimitAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (Limit is < 0 or > 1000)
        {
            ModelState.AddModelError(nameof(Limit), "Use a number from 0 to 1000, or leave it empty for the default.");
            return Page();
        }

        await admin.SetLimitAsync(Account, Limit, User.Email(), HttpContext.RequestAborted);
        return Done(Limit is null ? $"The account has the default limit again ({DefaultLimit})." : $"The account may hold {Limit} addresses.");
    }

    public async Task<IActionResult> OnPostConfirmAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        await admin.ConfirmAsync(Account, User.Email(), HttpContext.RequestAborted);
        return Done("The address is confirmed: the account can sign in.");
    }

    public async Task<IActionResult> OnPostBlockAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        if (string.IsNullOrWhiteSpace(Reason))
        {
            ModelState.AddModelError(nameof(Reason), "Please say why (it is shown here only).");
            return Page();
        }

        await admin.BlockAsync(Account, Reason, User.Email(), HttpContext.RequestAborted);
        return Done("The account is blocked, and every name it holds with it.");
    }

    public async Task<IActionResult> OnPostUnblockAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        await admin.UnblockAsync(Account, User.Email(), HttpContext.RequestAborted);
        return Done("The account is unblocked, and the names its block had blocked.");
    }

    public async Task<IActionResult> OnPostDeleteAsync()
    {
        if (!await LoadAsync())
        {
            return NotFound();
        }

        await admin.DeleteAsync(Account, User.Email(), HttpContext.RequestAborted);
        TempData["StatusMessage"] = "The account and its data were deleted; its names were given back (a blocked one stays blocked).";
        return RedirectToPage("/Admin/Accounts/Index");
    }

    private IActionResult Done(string message)
    {
        TempData["StatusMessage"] = message;
        return RedirectToPage(new { id = Id });
    }

    private async Task<bool> LoadAsync()
    {
        var ct = HttpContext.RequestAborted;
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == Id, ct);
        if (account is null)
        {
            return false;
        }

        Account = account;
        Names = await addresses.ListAsync(account.Id, ct);
        var now = time.GetUtcNow().UtcDateTime;
        Installations = (await addresses.InstallationsAsync(account.Id, ct)).Select(i => PortalViews.Row(i, Names, registry, now)).ToList();
        History = await admin.HistoryAsync(account.Id, ct);
        Sessions = await db.AccountSessions.CountAsync(s => s.AccountId == account.Id && s.ExpiresAt > now, ct);
        return true;
    }
}
