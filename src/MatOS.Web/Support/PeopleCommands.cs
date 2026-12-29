using MatOS.Core.Integrations;
using MatOS.Core.Logging;
using MatOS.Core.Setup;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using MatOS.Web.Pages.People;

namespace MatOS.Web.Support;

/// <summary>
/// What the People area changes at MatIdentity (docs/ARCHITECTURE.md "People"), the same for the pages (<c>/People</c>) and the app on a phone
/// (<c>/api/apps/v1/people</c>): who acts is named, the change is in the audit log, MatOS forgets what it kept of the person's access, and a person who may no longer
/// sign in loses the keys of their devices. What MatIdentity refuses comes back as its sentence.
/// </summary>
public sealed class PeopleCommands(MatIdentityPeople people, UserService users, PersonAccess access, DeviceRevocation devices, GettingStartedService started)
{
    /// <summary>What an administrator can do for a person (MatIdentity's actions under <c>/api/v1/people</c>).</summary>
    public async Task<PeopleResult> ActionAsync(HttpContext http, string id, string action)
    {
        if (PersonModel.Actions.All(a => a.Action != action))
        {
            return PeopleResult.Refused("MatOS does not know this.");
        }

        return await TryAsync(async ct =>
        {
            var (ok, message) = await people.RunActionAsync(id, action, await ActorAsync(http), ct);
            http.Audit("person.change", await NameAsync(id, ct), action + ": " + message, ok ? AuditOutcome.Succeeded : AuditOutcome.Failed);
            return new PeopleResult(ok, message, id);
        }, http);
    }

    public Task<PeopleResult> ActiveAsync(HttpContext http, string id, bool active) => TryAsync(async ct =>
    {
        var person = await people.SetActiveAsync(id, active, await ActorAsync(http), ct);
        access.Forget(id);
        if (!active)
        {
            // MatIdentity says it, too, but only once: a notice that is lost would leave the keys of their devices.
            await devices.EndAllAsync(id, CancellationToken.None);
        }

        Record(http, "person.change", person.UserName, active ? "Activated" : "Deactivated");
        return new PeopleResult(true, active ? $"{person.DisplayName} may sign in again." : $"{person.DisplayName} is deactivated and can no longer sign in.", id);
    }, http);

    /// <summary>Puts a person into groups; the ones they are in already are left out.</summary>
    public Task<PeopleResult> JoinAsync(HttpContext http, string id, IEnumerable<string> groups) => TryAsync(async ct =>
    {
        var all = await people.GroupsAsync(ct);
        var chosen = groups.Select(g => all.FirstOrDefault(x => x.Id == g)).OfType<IdentityGroup>().Where(g => !g.Members.Contains(id)).ToList();
        if (chosen.Count == 0)
        {
            return PeopleResult.Refused("Choose the groups to add them to.");
        }

        var actor = await ActorAsync(http);
        foreach (var group in chosen)
        {
            await people.AddMembersAsync(group.Id, [id], actor, ct);
        }

        access.Forget(id);
        Record(http, "person.change", await NameAsync(id, ct), "Added to " + string.Join(", ", chosen.Select(g => g.Name)));
        return new PeopleResult(true, $"Added to {PeopleView.NameList(chosen.Select(g => g.Name))}.", id);
    }, http);

    public Task<PeopleResult> LeaveAsync(HttpContext http, string id, string group) => TryAsync(async ct =>
    {
        var left = await people.RemoveMemberAsync(group, id, await ActorAsync(http), ct);
        access.Forget(id);
        Record(http, "person.change", await NameAsync(id, ct), "Taken out of " + left.Name);
        return new PeopleResult(true, $"Taken out of {left.Name}.", id);
    }, http);

    /// <summary>Puts people into a group; the ones who are in it already are left out.</summary>
    public Task<PeopleResult> AddAsync(HttpContext http, string groupId, IEnumerable<string> subjects) => TryAsync(async ct =>
    {
        if (await people.GroupAsync(groupId, ct) is not { } group)
        {
            return PeopleResult.Refused("This group is not there any more.");
        }

        var everyone = await people.PeopleAsync(ct);
        var chosen = subjects.Select(s => everyone.FirstOrDefault(p => p.Subject == s)).OfType<IdentityPerson>().Where(p => !group.Members.Contains(p.Subject)).ToList();
        if (chosen.Count == 0)
        {
            return PeopleResult.Refused("Choose the people to add.");
        }

        await people.AddMembersAsync(groupId, [.. chosen.Select(p => p.Subject)], await ActorAsync(http), ct);
        PersonAccess.ForgetEveryone();
        Record(http, "group.change", group.Name, "Added " + string.Join(", ", chosen.Select(p => p.UserName)));
        return new PeopleResult(true, $"{PeopleView.NameList(chosen.Select(p => p.DisplayName))} {(chosen.Count == 1 ? "is" : "are")} in {group.Name} now.", groupId);
    }, http);

    public Task<PeopleResult> RemoveAsync(HttpContext http, string groupId, string person) => TryAsync(async ct =>
    {
        var who = await people.PersonAsync(person, ct);
        var group = await people.RemoveMemberAsync(groupId, person, await ActorAsync(http), ct);
        access.Forget(person);
        Record(http, "group.change", group.Name, "Took out " + (who?.UserName ?? person));
        return new PeopleResult(true, $"{who?.DisplayName ?? "The person"} is taken out of {group.Name}.", groupId);
    }, http);

    /// <summary>
    /// A new person (<paramref name="id"/> null: an invitation by mail, or a starting password in <paramref name="input"/>; into <paramref name="groups"/>), or the
    /// changes to one who is there.
    /// </summary>
    public async Task<PeopleResult> SavePersonAsync(HttpContext http, string? id, IdentityPersonInput input, IReadOnlyCollection<string> groups)
    {
        var action = id is null ? "person.create" : "person.change";
        var result = await TryAsync(async ct =>
        {
            var before = id is null ? null : await people.PersonAsync(id, ct);
            if (id is not null && before is null)
            {
                return PeopleResult.Refused("This person is not there any more.");
            }

            var actor = await ActorAsync(http);
            var saved = id is null ? await people.CreatePersonAsync(input, actor, ct) : await people.UpdatePersonAsync(id, input, actor, ct);
            var joined = new List<string>();
            if (id is null)
            {
                if (groups.Count > 0)
                {
                    var all = await people.GroupsAsync(ct);
                    foreach (var group in groups.Select(g => all.FirstOrDefault(x => x.Id == g)).OfType<IdentityGroup>())
                    {
                        await people.AddMembersAsync(group.Id, [saved.Subject], actor, ct);
                        joined.Add(group.Name);
                    }
                }

                // The row "Invite a person" of the list "Getting started" ticks off on its next look.
                started.Forget();
            }

            access.Forget(saved.Subject);
            if (before is not null && (!input.Active || input.Password is not null || (before.Administrator && !input.Administrator)))
            {
                // MatIdentity says it, too, but only once: a notice that is lost would leave the keys of their devices.
                await devices.EndAllAsync(saved.Subject, CancellationToken.None);
            }

            Record(http, action, saved.UserName, id is not null
                ? (input.Administrator ? "Administrator" : "Person") + (input.Active ? string.Empty : ", deactivated") + (input.Password is null ? string.Empty : ", a new password")
                : (input.Password is null ? "Invited by mail" : "With a starting password") + (joined.Count == 0 ? string.Empty : ", in " + string.Join(", ", joined)));
            return new PeopleResult(true, id is not null ? "Saved."
                : (input.Password is null ? $"{saved.DisplayName} is created; MatIdentity sends the invitation to {saved.Email}." : $"{saved.DisplayName} is created.") + " Now give them their apps.",
                saved.Subject);
        }, http);
        if (!result.Ok)
        {
            http.Audit(action, input.UserName, result.Message, AuditOutcome.Failed);
        }

        return result;
    }

    public Task<PeopleResult> DeletePersonAsync(HttpContext http, string id) => TryAsync(async ct =>
    {
        var name = (await people.PersonAsync(id, ct))?.UserName ?? id;
        await people.DeletePersonAsync(id, await ActorAsync(http), ct);
        access.Forget(id);
        await devices.EndAllAsync(id, CancellationToken.None);
        Record(http, "person.delete", name, null);
        return new PeopleResult(true, "The person is deleted, and signed out of every app.", id);
    }, http);

    /// <summary>A new group with its first members, or another name for one.</summary>
    public Task<PeopleResult> SaveGroupAsync(HttpContext http, string? id, string name, IReadOnlyCollection<string> members) => TryAsync(async ct =>
    {
        var actor = await ActorAsync(http);
        if (id is not null)
        {
            var before = (await people.GroupAsync(id, ct))?.Name;
            var renamed = await people.RenameGroupAsync(id, name, actor, ct);
            Record(http, "group.change", renamed.Name, before == renamed.Name ? "Saved" : "Renamed from " + before);
            return new PeopleResult(true, "Saved.", renamed.Id);
        }

        var known = members.Count == 0 ? [] : (await people.PeopleAsync(ct)).Select(p => p.Subject).ToHashSet(StringComparer.Ordinal);
        var first = members.Where(known.Contains).ToList();
        var saved = await people.SaveGroupAsync(null, name, first, actor, ct);
        Record(http, "group.create", saved.Name, PeopleView.Count(first.Count, "member"));
        PersonAccess.ForgetEveryone();
        return new PeopleResult(true, $"The group {saved.Name} is created. Now give it its apps.", saved.Id);
    }, http);

    public Task<PeopleResult> DeleteGroupAsync(HttpContext http, string id) => TryAsync(async ct =>
    {
        var name = (await people.GroupAsync(id, ct))?.Name ?? id;
        await people.DeleteGroupAsync(id, await ActorAsync(http), ct);
        Record(http, "group.delete", name, null);
        PersonAccess.ForgetEveryone();
        return new PeopleResult(true, "The group is deleted; its members keep what they were given themselves.", id);
    }, http);

    /// <summary>
    /// What a person or a group is given in one app; <paramref name="grant"/> null takes it away. What they are given in the other apps stays as it is now.
    /// </summary>
    public Task<PeopleResult> GrantAsync(HttpContext http, string? personId, string? groupId, IdentityApp app, IdentityGrant? grant) => TryAsync(async ct =>
    {
        var actor = await ActorAsync(http);
        string who;
        string id;
        if (personId is not null)
        {
            if (await people.PersonAsync(personId, ct) is not { } person)
            {
                return PeopleResult.Refused("This person is not there any more.");
            }

            (who, id) = (person.DisplayName, person.Subject);
            await people.SetPersonGrantsAsync(person.Subject, With(person.Grants, app, grant), actor, ct);
            access.Forget(person.Subject);
        }
        else
        {
            if (await people.GroupAsync(groupId ?? string.Empty, ct) is not { } group)
            {
                return PeopleResult.Refused("This group is not there any more.");
            }

            (who, id) = (group.Name, group.Id);
            await people.SetGroupGrantsAsync(group.Id, With(group.Grants, app, grant), actor, ct);
            PersonAccess.ForgetEveryone();
        }

        Record(http, "person.access", who, grant is not null ? $"Given {app.Name}" + (grant.Role is { Length: > 0 } role ? $" as {role}" : string.Empty) : $"{app.Name} no longer given directly");
        return new PeopleResult(true, grant is not null ? $"Saved: {who} in {app.Name}. The app takes it at once." : $"{app.Name} is no longer given to {who} directly.", id);
    }, http);

    /// <summary>
    /// The grant of a form, pure: only what the app has, and without the rights the role brings anyway; of an app that gives roles itself only that the person comes in.
    /// </summary>
    public static IdentityGrant GrantOf(IdentityApp app, string? role, IEnumerable<string> permissions, IReadOnlyDictionary<string, long?> quotas)
    {
        if (!app.RolesByIdentity)
        {
            return new IdentityGrant(app.ClientId, null, [], new Dictionary<string, long?>());
        }

        role = app.Roles.Any(r => r.Key == role) ? role : null;
        var counts = role ?? app.Roles.LastOrDefault()?.Key ?? string.Empty;
        return new IdentityGrant(app.ClientId, role,
            [.. permissions.Distinct(StringComparer.Ordinal).Where(p => app.Permissions.FirstOrDefault(x => x.Key == p) is { } known && !known.Roles.Contains(counts))],
            quotas.Where(q => app.Quotas.Any(x => x.Key == q.Key)).ToDictionary(q => q.Key, q => q.Value, StringComparer.Ordinal));
    }

    /// <summary>The grants with the one of <paramref name="app"/> replaced (or gone).</summary>
    public static IReadOnlyList<IdentityGrant> With(IReadOnlyList<IdentityGrant> grants, IdentityApp app, IdentityGrant? grant)
        => [.. grants.Where(g => g.App != app.ClientId), .. grant is null ? Array.Empty<IdentityGrant>() : [grant]];

    /// <summary>The subject of the person who acts (their account in MatOS signed in through MatIdentity), for MatIdentity's activity list.</summary>
    private async Task<string?> ActorAsync(HttpContext http)
        => http.User.GetUserId() is { } id ? (await users.GetAsync(id, http.RequestAborted))?.ExternalSubject : null;

    /// <summary>The user name of the person for the audit log (the subject when MatIdentity does not answer).</summary>
    private async Task<string> NameAsync(string id, CancellationToken ct)
    {
        try
        {
            return (await people.PersonAsync(id, ct))?.UserName ?? id;
        }
        catch (Exception ex) when (IsSilent(ex))
        {
            return id;
        }
    }

    private static void Record(HttpContext http, string action, string target, string? detail) => http.Audit(action, target, detail, AuditOutcome.Succeeded);

    private static async Task<PeopleResult> TryAsync(Func<CancellationToken, Task<PeopleResult>> change, HttpContext http)
    {
        try
        {
            return await change(http.RequestAborted);
        }
        catch (Exception ex) when (IsSilent(ex))
        {
            return PeopleResult.Refused(ex.Message);
        }
    }

    /// <summary>MatIdentity refused, or did not answer.</summary>
    public static bool IsSilent(Exception ex) => ex is InvalidOperationException or HttpRequestException or TaskCanceledException;
}

/// <summary>What came of a change: the sentence for the person, and the id of who or what was changed.</summary>
public sealed record PeopleResult(bool Ok, string Message, string? Id)
{
    public static PeopleResult Refused(string message) => new(false, message, null);
}
