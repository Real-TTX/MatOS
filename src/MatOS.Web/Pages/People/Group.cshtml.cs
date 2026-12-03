using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Integrations;
using MatOS.Core.Logging;
using MatOS.Core.Users;
using MatOS.Web.Controls;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.People;

/// <summary>
/// One group of MatIdentity (docs/ARCHITECTURE.md "People"): a head with its name, its members and the apps it gives; the tabs Members (each member as a person,
/// take one out, add people with a picker: one PATCH each) and Apps (what it gives in each app, changed on the page Access). The form of its name is GroupEdit.
/// </summary>
public class GroupModel : PageModel
{
    /// <summary>From this many members on, the list has a search field.</summary>
    public const int SearchFrom = 10;

    private readonly MatIdentityPeople _people;
    private readonly UserService _users;
    private readonly AppService _apps;
    private readonly CatalogService _catalog;
    private readonly SystemConfigService _config;

    public GroupModel(MatIdentityPeople people, UserService users, AppService apps, CatalogService catalog, SystemConfigService config)
    {
        _people = people;
        _users = users;
        _apps = apps;
        _catalog = catalog;
        _config = config;
    }

    [BindProperty(SupportsGet = true, Name = "id")]
    public string Id { get; set; } = string.Empty;

    [BindProperty(SupportsGet = true, Name = "tab")]
    public string? Tab { get; set; }

    public IdentityGroup Group { get; private set; } = default!;

    /// <summary>The members as people of MatIdentity, by name (a member MatIdentity does not list any more is left out).</summary>
    public IReadOnlyList<IdentityPerson> Members { get; private set; } = [];

    /// <summary>The members the search finds.</summary>
    public IReadOnlyList<IdentityPerson> Shown { get; private set; } = [];

    /// <summary>The people who are not in the group, by name: what Add people offers.</summary>
    public IReadOnlyList<IdentityPerson> Others { get; private set; } = [];

    /// <summary>The apps people sign in to: the ones the group gives first, then the rest, each by name.</summary>
    public IReadOnlyList<IdentityApp> Apps { get; private set; } = [];

    /// <summary>The names of the apps by client id.</summary>
    public IReadOnlyDictionary<string, string> AppNames { get; private set; } = new Dictionary<string, string>();

    /// <summary>The icon of each app by client id (null: its initials).</summary>
    public IReadOnlyDictionary<string, string?> Icons { get; private set; } = new Dictionary<string, string?>();

    /// <summary>The search field of a long list of members (from <see cref="SearchFrom"/> on), else null.</summary>
    public ToolbarModel? Toolbar { get; private set; }

    /// <summary>What MatIdentity answered when it could not be read.</summary>
    public string? Problem { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public string ActiveTab => Tab == "apps" ? "apps" : "members";

    public TabBarModel Tabs
    {
        get
        {
            var href = PeopleView.GroupHref(Id);
            return new TabBarModel
            {
                Tabs =
                [
                    new TabItem { Title = "Members", Href = href, Icon = "users", Active = ActiveTab == "members", Badge = PeopleView.Badge(Group.Members.Count) },
                    new TabItem { Title = "Apps", Href = href + "&tab=apps", Icon = "apps", Active = ActiveTab == "apps", Badge = PeopleView.Badge(Group.Grants.Count) },
                ],
            };
        }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (string.IsNullOrEmpty(Id) || !await _people.IsAvailableAsync(ct))
        {
            return RedirectToPage("/People/Groups");
        }

        IReadOnlyList<IdentityPerson> people;
        try
        {
            if (await _people.GroupAsync(Id, ct) is not { } group)
            {
                return NotFound();
            }

            Group = group;
            people = await _people.PeopleAsync(ct);
            var apps = await _people.AppsAsync(ct);
            AppNames = apps.ToDictionary(a => a.ClientId, a => a.Name, StringComparer.Ordinal);
            Apps = [.. apps.Where(a => a.AllowSignIn).OrderBy(a => Group.Grants.Any(g => g.App == a.ClientId) ? 0 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            Problem = ex.Message;
            return Page();
        }

        var members = Group.Members.ToHashSet(StringComparer.Ordinal);
        Members = [.. people.Where(p => members.Contains(p.Subject)).OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)];
        Others = [.. people.Where(p => !members.Contains(p.Subject)).OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)];
        Icons = await PeopleView.AppIconsAsync(_apps, _catalog, _config, ct);

        var q = ListQuery.Text(Request, "q");
        Shown = q is null ? Members : [.. Members.Where(p => p.DisplayName.Contains(q, StringComparison.OrdinalIgnoreCase) || p.UserName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || (p.Email?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false))];
        if (Members.Count > SearchFrom || q is not null)
        {
            Toolbar = new ToolbarModel
            {
                Id = "members",
                Action = "/People/Group",
                Label = "Members",
                Search = q,
                SearchPlaceholder = "Search members",
                SearchField = true,
                Keep = new Dictionary<string, string?> { ["id"] = Id },
                Total = Members.Count,
                Matching = Shown.Count,
                Noun = Members.Count == 1 ? "member" : "members",
            };
        }

        return Page();
    }

    public async Task<IActionResult> OnPostAddAsync(string? people)
    {
        if (string.IsNullOrEmpty(Id))
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        try
        {
            var group = await _people.GroupAsync(Id, ct);
            if (group is null)
            {
                return NotFound();
            }

            var everyone = await _people.PeopleAsync(ct);
            var chosen = PeopleView.SplitIds(people).Select(s => everyone.FirstOrDefault(p => p.Subject == s)).OfType<IdentityPerson>()
                .Where(p => !group.Members.Contains(p.Subject)).ToList();
            if (chosen.Count == 0)
            {
                StatusMessage = "Choose the people to add.";
                IsError = true;
                return Redirect(PeopleView.GroupHref(Id) + "#group-add");
            }

            await _people.AddMembersAsync(Id, [.. chosen.Select(p => p.Subject)], await PeopleView.ActorAsync(this, _users), ct);
            PersonAccess.ForgetEveryone();
            this.Audit("group.change", group.Name, "Added " + string.Join(", ", chosen.Select(p => p.UserName)));
            StatusMessage = $"{PeopleView.NameList(chosen.Select(p => p.DisplayName))} {(chosen.Count == 1 ? "is" : "are")} in {group.Name} now.";
            IsError = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
        }

        return Redirect(PeopleView.GroupHref(Id));
    }

    public async Task<IActionResult> OnPostRemoveAsync(string? person)
    {
        if (string.IsNullOrEmpty(Id) || string.IsNullOrEmpty(person))
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        try
        {
            var who = await _people.PersonAsync(person, ct);
            var group = await _people.RemoveMemberAsync(Id, person, await PeopleView.ActorAsync(this, _users), ct);
            HttpContext.RequestServices.GetRequiredService<PersonAccess>().Forget(person);
            this.Audit("group.change", group.Name, "Took out " + (who?.UserName ?? person));
            StatusMessage = $"{who?.DisplayName ?? "The person"} is taken out of {group.Name}.";
            IsError = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
        }

        return Redirect(PeopleView.GroupHref(Id));
    }
}
