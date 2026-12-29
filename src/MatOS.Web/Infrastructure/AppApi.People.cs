using MatOS.Core.Apps;
using MatOS.Core.Integrations;
using MatOS.Core.Users;
using MatOS.Web.Pages.People;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// The people of MatIdentity for the app on a phone (docs/ARCHITECTURE.md "People"): persons and groups, what each is given in the apps, inviting, letting in and out.
/// A password is never typed here: MatIdentity sends a link.
/// </summary>
public static partial class AppApi
{
    public sealed record PersonBody(string? Name, string? Username, string? Email, bool? Administrator, List<string>? Groups);

    public sealed record GroupBody(string? Name, List<string>? Members);

    /// <param name="Value">The value in the unit of the quota (bytes for a size); none and not <paramref name="Unlimited"/>: the app's own setting.</param>
    public sealed record QuotaBody(string Key, long? Value, bool? Unlimited);

    public sealed record AccessBody(bool Given, string? Role, List<string>? Permissions, List<QuotaBody>? Quotas);

    private static void MapPeople(RouteGroupBuilder admin)
    {
        var people = admin.MapGroup("/people").AddEndpointFilter(async (context, next) =>
        {
            // MatIdentity keeps the people: what it says when it refuses or is silent is the answer.
            try
            {
                return await next(context);
            }
            catch (Exception ex) when (PeopleCommands.IsSilent(ex) && !context.HttpContext.RequestAborted.IsCancellationRequested)
            {
                return Problem(StatusCodes.Status502BadGateway, ex is TaskCanceledException ? "MatIdentity does not answer right now." : ex.Message);
            }
        });

        people.MapGet("", async (MatIdentityPeople identity, CancellationToken ct) =>
        {
            if (!await identity.IsAvailableAsync(ct))
            {
                return Answer(new { available = false, people = Array.Empty<object>(), groups = Array.Empty<object>() });
            }

            var all = await identity.PeopleAsync(ct);
            var groups = await identity.GroupsAsync(ct);
            var apps = await identity.AppsAsync(ct);
            var signIn = apps.Where(a => a.AllowSignIn).Select(a => a.ClientId).ToHashSet(StringComparer.Ordinal);
            var names = apps.ToDictionary(a => a.ClientId, a => a.Name, StringComparer.Ordinal);
            return Answer(new
            {
                available = true,
                people = all.OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).Select(p => PersonOf(p, signIn)),
                groups = groups.OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).Select(g => new { id = g.Id, name = g.Name, members = g.Members.Count, apps = PeopleView.AppsOf(g, names) }),
            });
        });

        people.MapGet("/person", async (string? id, MatIdentityPeople identity, AppService installed, AppIcons icons, CancellationToken ct) =>
        {
            if (await identity.PersonAsync(id ?? string.Empty, ct) is not { } person)
            {
                return NoPerson();
            }

            var groups = (await identity.GroupsAsync(ct)).OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var apps = (await identity.AppsAsync(ct)).Where(a => a.AllowSignIn).ToList();
            var pictures = await ClientIconsAsync(installed, icons, ct);
            var ids = person.Groups.Select(g => g.Id).ToHashSet(StringComparer.Ordinal);
            bool In(IdentityGroup group) => ids.Contains(group.Id) || group.Members.Contains(person.Subject);
            return Answer(new
            {
                person = PersonOf(person, apps.Select(a => a.ClientId).ToHashSet(StringComparer.Ordinal)),
                addedAt = Utc(person.Created),
                groups = groups.Where(In).Select(g => new { id = g.Id, name = g.Name, members = g.Members.Count }),
                others = groups.Where(g => !In(g)).Select(g => new { id = g.Id, name = g.Name, members = g.Members.Count }),
                apps = apps.Select(a => (App: a, Access: person.Access.FirstOrDefault(x => x.App == a.ClientId)))
                    .OrderBy(x => x.Access is null ? 2 : PeopleView.IsOwn(x.Access) ? 0 : 1).ThenBy(x => x.App.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new
                    {
                        id = x.App.ClientId,
                        name = x.App.Name,
                        icon = pictures.GetValueOrDefault(x.App.ClientId),
                        may = x.Access is not null,
                        role = x.Access is null ? null : PeopleView.RoleOf(x.App, x.Access),
                        through = PeopleView.HowIn(x.Access),
                    }),
                actions = PersonModel.Actions.Where(a => a.Action != PersonModel.ConfirmEmail || person is { EmailVerified: false, Email.Length: > 0 })
                    .Select(a => new { id = a.Action, name = a.Label, question = a.Confirm }),
            });
        });

        people.MapPost("/person", async (string? id, PersonBody? body, HttpContext http, MatIdentityPeople identity, PeopleCommands commands, CancellationToken ct) =>
        {
            var current = string.IsNullOrEmpty(id) ? null : await identity.PersonAsync(id, ct);
            if (!string.IsNullOrEmpty(id) && current is null)
            {
                return NoPerson();
            }

            var input = new IdentityPersonInput((body?.Username ?? current?.UserName ?? string.Empty).Trim(), (body?.Name ?? current?.DisplayName ?? string.Empty).Trim(),
                (body?.Email ?? current?.Email)?.Trim(), current?.Active ?? true, body?.Administrator ?? current?.Administrator ?? false, null);
            return PersonProblem(input, isNew: current is null) is { } problem
                ? Problem(StatusCodes.Status409Conflict, problem)
                : Came(await commands.SavePersonAsync(http, current?.Subject, input, body?.Groups ?? []));
        });

        people.MapDelete("/person", async (string? id, HttpContext http, PeopleCommands commands) => string.IsNullOrEmpty(id) ? NoPerson() : Came(await commands.DeletePersonAsync(http, id)));

        people.MapPost("/person/{verb:regex(^(activate|deactivate)$)}", async (string verb, string? id, HttpContext http, PeopleCommands commands) =>
            string.IsNullOrEmpty(id) ? NoPerson() : Came(await commands.ActiveAsync(http, id, verb == "activate")));

        people.MapPost("/person/action", async (string? id, string? action, HttpContext http, PeopleCommands commands) =>
            string.IsNullOrEmpty(id) ? NoPerson() : Came(await commands.ActionAsync(http, id, action ?? string.Empty)));

        people.MapPost("/person/join", async (string? id, string? group, HttpContext http, PeopleCommands commands) =>
            string.IsNullOrEmpty(id) ? NoPerson() : Came(await commands.JoinAsync(http, id, [group ?? string.Empty])));

        people.MapPost("/person/leave", async (string? id, string? group, HttpContext http, PeopleCommands commands) =>
            string.IsNullOrEmpty(id) || string.IsNullOrEmpty(group) ? NoPerson() : Came(await commands.LeaveAsync(http, id, group)));

        people.MapGet("/group", async (string? id, MatIdentityPeople identity, AppService installed, AppIcons icons, CancellationToken ct) =>
        {
            if (await identity.GroupAsync(id ?? string.Empty, ct) is not { } group)
            {
                return NoGroup();
            }

            var all = (await identity.PeopleAsync(ct)).OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();
            var apps = (await identity.AppsAsync(ct)).Where(a => a.AllowSignIn).ToList();
            var signIn = apps.Select(a => a.ClientId).ToHashSet(StringComparer.Ordinal);
            var pictures = await ClientIconsAsync(installed, icons, ct);
            return Answer(new
            {
                id = group.Id,
                name = group.Name,
                members = all.Where(p => group.Members.Contains(p.Subject)).Select(p => PersonOf(p, signIn)),
                others = all.Where(p => !group.Members.Contains(p.Subject)).Select(p => PersonOf(p, signIn)),
                apps = apps.Select(a => (App: a, Grant: group.Grants.FirstOrDefault(g => g.App == a.ClientId)))
                    .OrderBy(x => x.Grant is null).ThenBy(x => x.App.Name, StringComparer.OrdinalIgnoreCase)
                    .Select(x => new
                    {
                        id = x.App.ClientId,
                        name = x.App.Name,
                        icon = pictures.GetValueOrDefault(x.App.ClientId),
                        may = x.Grant is not null,
                        role = x.Grant is null ? null : PeopleView.Summary(x.App, x.Grant),
                    }),
            });
        });

        people.MapPost("/group", async (string? id, GroupBody? body, HttpContext http, PeopleCommands commands) =>
            body?.Name?.Trim() is not { Length: > 0 and <= 100 } name
                ? Problem(StatusCodes.Status409Conflict, "Please enter a name.")
                : Came(await commands.SaveGroupAsync(http, string.IsNullOrEmpty(id) ? null : id, name, body.Members ?? [])));

        people.MapDelete("/group", async (string? id, HttpContext http, PeopleCommands commands) => string.IsNullOrEmpty(id) ? NoGroup() : Came(await commands.DeleteGroupAsync(http, id)));

        people.MapPost("/group/add", async (string? id, GroupBody? body, HttpContext http, PeopleCommands commands) =>
            string.IsNullOrEmpty(id) ? NoGroup() : Came(await commands.AddAsync(http, id, body?.Members ?? [])));

        people.MapPost("/group/remove", async (string? id, string? person, HttpContext http, PeopleCommands commands) =>
            string.IsNullOrEmpty(id) || string.IsNullOrEmpty(person) ? NoGroup() : Came(await commands.RemoveAsync(http, id, person)));

        // [FromServices]: PlatformClient has a method BindAsync, which a minimal API would take for its own way to read a parameter
        people.MapGet("/access", async (string? person, string? group, string? app, MatIdentityPeople identity, AppService installed, AppIcons icons, [FromServices] PlatformClient platform, CancellationToken ct) =>
        {
            if ((await identity.AppsAsync(ct)).FirstOrDefault(a => a.ClientId == app) is not { } of)
            {
                return NoAccess();
            }

            var who = string.IsNullOrEmpty(person) ? null : await identity.PersonAsync(person, ct);
            var many = string.IsNullOrEmpty(group) || who is not null ? null : await identity.GroupAsync(group, ct);
            if (who is null && many is null)
            {
                return NoAccess();
            }

            var grant = (who?.Grants ?? many!.Grants).FirstOrDefault(g => g.App == of.ClientId);
            var access = who?.Access.FirstOrDefault(a => a.App == of.ClientId);
            var here = await installed.GetBySlugAsync(of.ClientId, ct);
            var usage = who is not null && of.Quotas.Count > 0 && here is not null ? await platform.GetQuotasAsync(here, who.Subject, ct) : null;
            return Answer(new
            {
                name = who?.DisplayName ?? many!.Name,
                app = of.Name,
                icon = here is null ? null : icons.UrlOf(here),
                given = grant is not null,
                role = grant?.Role,
                // false: the app gives its roles itself, MatIdentity only lets people in
                decides = of.RolesByIdentity,
                roles = of.Roles.Select(r => new { key = r.Key, name = r.Label }),
                permissions = of.Permissions.Select(p => new { key = p.Key, name = p.Label, hint = p.Hint, roles = p.Roles, given = grant?.Permissions.Contains(p.Key) == true }),
                quotas = of.Quotas.Select(q => new
                {
                    key = q.Key,
                    name = q.Label,
                    unit = q.Unit,
                    unitName = MatIdentityPeople.UnitOf(q),
                    hint = q.Hint,
                    value = grant?.Quotas.GetValueOrDefault(q.Key),
                    unlimited = grant?.Quotas.TryGetValue(q.Key, out var value) == true && value is null,
                    used = PeopleView.UsageText(q, usage?.GetValueOrDefault(q.Key)),
                }),
                result = who is null ? null : new { may = access is not null, through = PeopleView.HowIn(access), role = access is null ? null : PeopleView.RoleOf(of, access) },
            });
        });

        people.MapPost("/access", async (string? person, string? group, string? app, AccessBody? body, HttpContext http, MatIdentityPeople identity, PeopleCommands commands, CancellationToken ct) =>
        {
            if (body is null || string.IsNullOrEmpty(person) == string.IsNullOrEmpty(group) || (await identity.AppsAsync(ct)).FirstOrDefault(a => a.ClientId == app) is not { } of)
            {
                return NoAccess();
            }

            if (body.Quotas?.FirstOrDefault(q => q.Value < 0) is not null)
            {
                return Problem(StatusCodes.Status409Conflict, "A quota is a number from 0.");
            }

            var quotas = (body.Quotas ?? []).Where(q => q.Unlimited == true || q.Value is not null).GroupBy(q => q.Key)
                .ToDictionary(g => g.Key, g => g.Last().Unlimited == true ? null : g.Last().Value, StringComparer.Ordinal);
            return Came(await commands.GrantAsync(http, string.IsNullOrEmpty(person) ? null : person, string.IsNullOrEmpty(group) ? null : group, of,
                body.Given ? PeopleCommands.GrantOf(of, body.Role, body.Permissions ?? [], quotas) : null));
        });
    }

    /// <summary>What is missing in the form of a person, or null; pure. A new person without an address cannot be invited (a starting password is given in the browser).</summary>
    public static string? PersonProblem(IdentityPersonInput input, bool isNew)
        => input.DisplayName.Length is 0 or > 256 ? "Please enter a name."
            : input.UserName.Length is 0 or > 128 ? "Please enter a user name."
            : string.IsNullOrEmpty(input.Email) ? isNew ? "Give an e-mail address for the invitation." : null
            : input.Email.Length > 256 || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(input.Email) ? "This is not an e-mail address."
            : null;

    private static IResult NoPerson() => Problem(StatusCodes.Status404NotFound, "This person is not there any more.");

    private static IResult NoGroup() => Problem(StatusCodes.Status404NotFound, "This group is not there any more.");

    private static IResult NoAccess() => Problem(StatusCodes.Status404NotFound, "This is not there any more.");

    private static IResult Came(PeopleResult result) => result.Ok ? Answer(new { message = result.Message, id = result.Id }) : Problem(StatusCodes.Status409Conflict, result.Message);

    private static object PersonOf(IdentityPerson person, IReadOnlySet<string> signIn) => new
    {
        id = person.Subject,
        name = person.DisplayName,
        username = person.UserName,
        email = person.Email,
        confirmed = person.EmailVerified,
        active = person.Active,
        administrator = person.Administrator,
        groups = person.Groups.Select(g => g.Name),
        apps = PeopleView.OwnApps(person, signIn).Count,
    };

    /// <summary>The icons of the apps by their client id at MatIdentity; an app that is not installed here has none.</summary>
    private static async Task<Dictionary<string, string?>> ClientIconsAsync(AppService apps, AppIcons icons, CancellationToken ct)
        => (await apps.ListAsync(ct)).GroupBy(PersonApps.ClientIdOf, StringComparer.Ordinal).ToDictionary(g => g.Key, g => icons.UrlOf(g.First()), StringComparer.Ordinal);
}
