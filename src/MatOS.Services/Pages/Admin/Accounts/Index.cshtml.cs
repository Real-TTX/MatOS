using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Web.Controls;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Pages.Admin.Accounts;

/// <summary>An account as the list shows it: the row and what it holds.</summary>
public sealed record AccountRow(Data.Account Account, int Installations, int Addresses, int Limit);

/// <summary>The Mattiverse accounts (docs/SERVICES.md "The admin area"): the list with search, filters, sort and pages.</summary>
public sealed class IndexModel(ServicesDbContext db, ServicesOptions options) : PageModel
{
    private const int PageSize = 25;
    private static readonly StringComparison Ic = StringComparison.OrdinalIgnoreCase;
    private static readonly string[] SortKeys = ["email", "created", "signin"];

    public ListView<AccountRow> List { get; private set; } = default!;

    public async Task OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        var installations = await db.Installations.AsNoTracking().GroupBy(i => i.AccountId).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var addresses = await db.Instances.AsNoTracking().Where(i => i.AccountId != null).GroupBy(i => i.AccountId!.Value)
            .Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var all = (await db.Accounts.AsNoTracking().ToListAsync(ct))
            .Select(a => new AccountRow(a, installations.GetValueOrDefault(a.Id), addresses.GetValueOrDefault(a.Id), a.AddressLimit ?? options.Accounts.AddressesPerAccount))
            .ToList();

        var q = ListQuery.Text(Request, "q");
        var state = ListQuery.Text(Request, "state") is "confirmed" or "unconfirmed" or "blocked" ? ListQuery.Text(Request, "state") : null;
        var sort = ListQuery.Text(Request, "sort") is { } s && SortKeys.Contains(s) ? s : "created";
        var descending = ListQuery.Descending(Request, defaultDescending: sort != "email");

        IEnumerable<AccountRow> query = all;
        if (q is not null)
        {
            query = query.Where(r => r.Account.Email.Contains(q, Ic));
        }

        query = state switch
        {
            "confirmed" => query.Where(r => r.Account.ConfirmedAt is not null && !r.Account.Blocked),
            "unconfirmed" => query.Where(r => r.Account.ConfirmedAt is null),
            "blocked" => query.Where(r => r.Account.Blocked),
            _ => query,
        };

        query = sort switch
        {
            "email" => descending ? query.OrderByDescending(r => r.Account.Email, StringComparer.Ordinal) : query.OrderBy(r => r.Account.Email, StringComparer.Ordinal),
            "signin" => descending ? query.OrderByDescending(r => r.Account.LastSignIn ?? DateTime.MinValue) : query.OrderBy(r => r.Account.LastSignIn ?? DateTime.MinValue),
            _ => descending ? query.OrderByDescending(r => r.Account.CreateDate) : query.OrderBy(r => r.Account.CreateDate),
        };

        var list = query.ToList();
        var toolbar = new ToolbarModel
        {
            Id = "accounts",
            Action = "/admin/Accounts",
            Label = "Accounts",
            Search = q,
            SearchPlaceholder = "E-mail address",
            SearchField = true,
            Filters =
            [
                new FilterField("state", "State", [new("confirmed", "Confirmed"), new("unconfirmed", "Not confirmed yet"), new("blocked", "Blocked")], state),
            ],
            SortOptions = [new("created", "Created"), new("email", "E-mail"), new("signin", "Last sign-in")],
            Sort = sort,
            Descending = descending,
            DefaultSort = "created",
            Total = all.Count,
            Matching = list.Count,
            Noun = all.Count == 1 ? "account" : "accounts",
        };

        var (items, pager) = ListQuery.Slice(list, Request, PageSize, toolbar.UrlWithPage);
        List = new ListView<AccountRow> { Items = items, Toolbar = toolbar, Pager = pager };
    }
}
