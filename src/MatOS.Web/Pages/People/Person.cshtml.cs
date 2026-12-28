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
using UserEntity = MatOS.Core.Entities.User;

namespace MatOS.Web.Pages.People;

/// <summary>
/// One person of MatIdentity (docs/ARCHITECTURE.md "People"): a head with who they are, their state and their groups, the everyday buttons and a menu with the
/// actions on the account; then the tabs Overview (the facts, the groups, the apps), Apps (every app: whether, through what, the role, the rights and quotas) and
/// Groups (join and leave, one PATCH per group). The form of the details is the page Edit.
/// </summary>
public class PersonModel : PageModel
{
    /// <summary>The actions on an account, as MatIdentity names them, with their items in the menu.</summary>
    public static readonly IReadOnlyList<(string Action, string Label, string Icon, string? Confirm)> Actions =
    [
        ("invite", "Send the invitation again", "mail", null),
        ("resetPassword", "Send a link for a new password", "key", null),
        (ConfirmEmail, "Count the e-mail as confirmed", "check-circle", "Count the address as confirmed? Do it only for an address you know is this person's: apps such as Vaultwarden then let them in by it."),
        ("unlock", "Unlock", "lock", null),
        ("resetSecondStep", "Reset the second step", "shield", "Turn off the authenticator app and remove the passkeys of this person?"),
        ("signOut", "Sign out everywhere", "logout", "Sign this person out of MatIdentity and every app?"),
    ];

    /// <summary>The action that counts the address as confirmed: offered only while it is not (<see cref="IdentityPerson.EmailVerified"/> false).</summary>
    public const string ConfirmEmail = "confirmEmail";

    private readonly MatIdentityPeople _people;
    private readonly UserService _users;
    private readonly AppService _apps;
    private readonly CatalogService _catalog;
    private readonly SystemConfigService _config;

    public PersonModel(MatIdentityPeople people, UserService users, AppService apps, CatalogService catalog, SystemConfigService config)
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

    public IdentityPerson Person { get; private set; } = default!;

    /// <summary>Every group of MatIdentity, by name.</summary>
    public IReadOnlyList<IdentityGroup> Groups { get; private set; } = [];

    /// <summary>The groups the person is in, by name (their members and grants as MatIdentity keeps them).</summary>
    public IReadOnlyList<IdentityGroup> MemberOf { get; private set; } = [];

    /// <summary>The groups the person is not in, by name: what the form Add to groups offers.</summary>
    public IReadOnlyList<IdentityGroup> NotIn { get; private set; } = [];

    /// <summary>The apps people sign in to: the ones the person may use first, then the rest, each by name.</summary>
    public IReadOnlyList<IdentityApp> Apps { get; private set; } = [];

    /// <summary>The names of the apps by client id.</summary>
    public IReadOnlyDictionary<string, string> AppNames { get; private set; } = new Dictionary<string, string>();

    /// <summary>The icon of each app by client id (null: its initials).</summary>
    public IReadOnlyDictionary<string, string?> Icons { get; private set; } = new Dictionary<string, string?>();

    /// <summary>The person's account of MatOS (they signed in to MatOS through MatIdentity), or null.</summary>
    public UserEntity? Account { get; private set; }

    /// <summary>What MatIdentity answered when it could not be read.</summary>
    public string? Problem { get; private set; }

    [TempData] public string? StatusMessage { get; set; }
    [TempData] public bool IsError { get; set; }

    public string ActiveTab => Tab is "apps" or "groups" ? Tab : "overview";

    /// <summary>The apps the person may use (what MatIdentity says they end up with), in the order of <see cref="Apps"/>.</summary>
    public IReadOnlyList<(IdentityApp App, IdentityAccess Access)> Using
        => [.. Apps.Select(a => (App: a, Access: Person.Access.FirstOrDefault(x => x.App == a.ClientId))).Where(x => x.Access is not null).Select(x => (x.App, x.Access!))
            .OrderBy(x => PeopleView.IsOwn(x.Item2) ? 0 : 1)];

    /// <summary>
    /// How many apps the person uses because of themselves or a group: the number the list of people shows too (<see cref="PeopleView.IsOwn"/>); an app open to
    /// everyone is counted apart (<see cref="OpenCount"/>).
    /// </summary>
    public int OwnCount => Using.Count(x => PeopleView.IsOwn(x.Access));

    /// <summary>How many apps the person may use only because they are open to everyone.</summary>
    public int OpenCount => Using.Count - OwnCount;

    /// <summary>The actions to show in the menu: <see cref="ConfirmEmail"/> only while MatIdentity says the address is not confirmed.</summary>
    public IEnumerable<(string Action, string Label, string Icon, string? Confirm)> ShownActions
        => Actions.Where(a => a.Action != ConfirmEmail || Person is { EmailVerified: false, Email.Length: > 0 });

    public TabBarModel Tabs
    {
        get
        {
            var href = PeopleView.PersonHref(Id);
            return new TabBarModel
            {
                Tabs =
                [
                    new TabItem { Title = "Overview", Href = href, Icon = "info", Active = ActiveTab == "overview" },
                    new TabItem { Title = "Apps", Href = href + "&tab=apps", Icon = "apps", Active = ActiveTab == "apps", Badge = PeopleView.Badge(OwnCount) },
                    new TabItem { Title = "Groups", Href = href + "&tab=groups", Icon = "layers", Active = ActiveTab == "groups", Badge = PeopleView.Badge(MemberOf.Count) },
                ],
            };
        }
    }

    public async Task<IActionResult> OnGetAsync()
    {
        var ct = HttpContext.RequestAborted;
        if (string.IsNullOrEmpty(Id) || !await _people.IsAvailableAsync(ct))
        {
            return RedirectToPage("/People/Index");
        }

        try
        {
            if (await _people.PersonAsync(Id, ct) is not { } person)
            {
                return NotFound();
            }

            Person = person;
            Groups = [.. (await _people.GroupsAsync(ct)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)];
            var apps = await _people.AppsAsync(ct);
            AppNames = apps.ToDictionary(a => a.ClientId, a => a.Name, StringComparer.Ordinal);
            Apps = [.. apps.Where(a => a.AllowSignIn).OrderBy(a => Person.Access.Any(x => x.App == a.ClientId) ? 0 : 1).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            Problem = ex.Message;
            return Page();
        }

        var ids = Person.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
        MemberOf = [.. Groups.Where(g => ids.Contains(g.Id) || g.Members.Contains(Person.Subject))];
        NotIn = [.. Groups.Where(g => !MemberOf.Contains(g))];
        Icons = await PeopleView.AppIconsAsync(_apps, _catalog, _config, ct);
        Account = await _users.GetByExternalSubjectAsync(Person.Subject, ct);
        return Page();
    }

    public async Task<IActionResult> OnPostActionAsync(string action)
    {
        if (string.IsNullOrEmpty(Id) || Actions.All(a => a.Action != action))
        {
            return NotFound();
        }

        try
        {
            var (ok, message) = await _people.RunActionAsync(Id, action, await PeopleView.ActorAsync(this, _users), HttpContext.RequestAborted);
            HttpContext.Audit("person.change", await NameAsync(), action + ": " + message, ok ? AuditOutcome.Succeeded : AuditOutcome.Failed);
            StatusMessage = message;
            IsError = !ok;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
        }

        return Redirect(PeopleView.PersonHref(Id));
    }

    public async Task<IActionResult> OnPostActiveAsync(bool active)
    {
        if (string.IsNullOrEmpty(Id))
        {
            return NotFound();
        }

        try
        {
            var person = await _people.SetActiveAsync(Id, active, await PeopleView.ActorAsync(this, _users), HttpContext.RequestAborted);
            HttpContext.RequestServices.GetRequiredService<PersonAccess>().Forget(Id);
            if (!active)
            {
                // MatIdentity says it, too, but only once: a notice that is lost would leave the keys of their devices.
                await HttpContext.RequestServices.GetRequiredService<DeviceRevocation>().EndAllAsync(Id, CancellationToken.None);
            }

            this.Audit("person.change", person.UserName, active ? "Activated" : "Deactivated");
            StatusMessage = active ? $"{person.DisplayName} may sign in again." : $"{person.DisplayName} is deactivated and can no longer sign in.";
            IsError = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
        }

        return Redirect(PeopleView.PersonHref(Id));
    }

    public async Task<IActionResult> OnPostJoinAsync(string? groups)
    {
        if (string.IsNullOrEmpty(Id))
        {
            return NotFound();
        }

        var ct = HttpContext.RequestAborted;
        try
        {
            var all = await _people.GroupsAsync(ct);
            var chosen = PeopleView.SplitIds(groups).Select(id => all.FirstOrDefault(g => g.Id == id)).OfType<IdentityGroup>()
                .Where(g => !g.Members.Contains(Id)).ToList();
            if (chosen.Count == 0)
            {
                StatusMessage = "Choose the groups to add them to.";
                IsError = true;
                return Redirect(PeopleView.PersonHref(Id, "groups"));
            }

            var actor = await PeopleView.ActorAsync(this, _users);
            foreach (var group in chosen)
            {
                await _people.AddMembersAsync(group.Id, [Id], actor, ct);
            }

            HttpContext.RequestServices.GetRequiredService<PersonAccess>().Forget(Id);
            var names = PeopleView.NameList(chosen.Select(g => g.Name));
            this.Audit("person.change", await NameAsync(), "Added to " + string.Join(", ", chosen.Select(g => g.Name)));
            StatusMessage = $"Added to {names}.";
            IsError = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
        }

        return Redirect(PeopleView.PersonHref(Id, "groups"));
    }

    public async Task<IActionResult> OnPostLeaveAsync(string? group)
    {
        if (string.IsNullOrEmpty(Id) || string.IsNullOrEmpty(group))
        {
            return NotFound();
        }

        try
        {
            var left = await _people.RemoveMemberAsync(group, Id, await PeopleView.ActorAsync(this, _users), HttpContext.RequestAborted);
            HttpContext.RequestServices.GetRequiredService<PersonAccess>().Forget(Id);
            this.Audit("person.change", await NameAsync(), "Taken out of " + left.Name);
            StatusMessage = $"Taken out of {left.Name}.";
            IsError = false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            StatusMessage = ex.Message;
            IsError = true;
        }

        return Redirect(PeopleView.PersonHref(Id, "groups"));
    }

    /// <summary>The user name of the person for the audit log (the subject when MatIdentity does not answer).</summary>
    private async Task<string> NameAsync()
    {
        try
        {
            return (await _people.PersonAsync(Id, HttpContext.RequestAborted))?.UserName ?? Id;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException)
        {
            return Id;
        }
    }
}
