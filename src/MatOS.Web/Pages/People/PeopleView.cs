using System.Globalization;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Integrations;
using MatOS.Core.Users;
using MatOS.Web.Controls;
using MatOS.Web.Infrastructure;
using MatOS.Web.Support;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Web.Pages.People;

/// <summary>One reason why a person may use an app, as the pages show it: a group links to its page, the others are plain words.</summary>
public sealed record ViaPart(string Label, string? Href);

/// <summary>A state as a pill: its words and its classes.</summary>
public sealed record StatePill(string Label, string Css);

/// <summary>
/// What the pages of the People area share (docs/ARCHITECTURE.md "People"): the state of a person as a pill, their avatar, why they may use an app (with links to the
/// groups), what a grant gives in a few words, the line of a group, the icons of the apps, and the person who acts. Nothing here knows an app.
/// </summary>
public static class PeopleView
{
    /// <summary>The pill of an administrator of MatIdentity (a role, beside the state).</summary>
    public static readonly StatePill Administrator = new("Administrator", "mat-pill mat-pill--info");

    /// <summary>Whether the person may sign in: Active or Disabled.</summary>
    public static StatePill StateOf(IdentityPerson person) => person.Active ? new("Active", "mat-pill mat-pill--ok") : new("Disabled", "mat-pill");

    /// <summary>The address of a person's page (a tab of it with <paramref name="tab"/>).</summary>
    public static string PersonHref(string subject, string? tab = null) => "/People/Person?id=" + Uri.EscapeDataString(subject) + (tab is null ? string.Empty : "&tab=" + tab);

    /// <summary>The address of a group's page (a tab of it with <paramref name="tab"/>).</summary>
    public static string GroupHref(string id, string? tab = null) => "/People/Group?id=" + Uri.EscapeDataString(id) + (tab is null ? string.Empty : "&tab=" + tab);

    /// <summary>The classes of the avatar of a name: the toolkit's round avatar in one of the twelve hues of the app icons, the same name always the same colour.</summary>
    public static string AvatarClass(string name, string? size = null)
        => "mat-avatar" + (size is null ? string.Empty : " mat-avatar--" + size) + " mv-hue-" + AppIconTagHelper.Hue(name);

    /// <summary>The letters in an avatar.</summary>
    public static string Initials(string name) => Ui.Initials(name) is { Length: > 0 } letters ? letters : "?";

    /// <summary>A day as the pages show it (local time, no hour).</summary>
    public static string Day(DateTime utc) => utc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>"1 member", "3 members".</summary>
    public static string Count(int count, string noun) => count.ToString(CultureInfo.InvariantCulture) + " " + noun + (count == 1 ? string.Empty : "s");

    /// <summary>The count on a tab: none for nothing.</summary>
    public static string? Badge(int count) => count > 0 ? count.ToString(CultureInfo.InvariantCulture) : null;

    /// <summary>Names in a sentence: "A", "A and B", "A, B and C".</summary>
    public static string NameList(IEnumerable<string> names)
    {
        var list = names.ToList();
        return list.Count switch
        {
            0 => string.Empty,
            1 => list[0],
            _ => string.Join(", ", list.Take(list.Count - 1)) + " and " + list[^1],
        };
    }

    /// <summary>The keys a picker posts (joined by a comma and a space), each once.</summary>
    public static IReadOnlyList<string> SplitIds(string? value)
        => [.. (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.Ordinal)];

    /// <summary>
    /// The apps a person may use because of themselves or a group (an app open to everyone is everybody's and says nothing about the person), of the apps people
    /// sign in to (<paramref name="signIn"/>, their client ids; null: every app). The list of people and the person's page count by this one rule.
    /// </summary>
    public static IReadOnlyList<IdentityAccess> OwnApps(IdentityPerson person, IReadOnlySet<string>? signIn = null)
        => [.. person.Access.Where(a => IsOwn(a) && (signIn is null || signIn.Contains(a.App)))];

    /// <summary>Whether the person has the app because of themselves, a group or as an administrator, not only because it is open to everyone.</summary>
    public static bool IsOwn(IdentityAccess access) => access.Via.Count == 0 || access.Via.Any(v => v != "everyone");

    /// <summary>How the person comes into an app: directly, through a group, everyone, as an administrator; null when they do not.</summary>
    public static string? HowIn(IdentityAccess? access) => access is null ? null : Via(access.Via);

    /// <summary>The reasons of <see cref="IdentityAccess.Via"/> in words.</summary>
    public static string Via(IEnumerable<string> via)
        => string.Join(", ", via.Select(v => v switch
        {
            "person" => "Given",
            "everyone" => "Open to everyone",
            "administrator" => "Administrator",
            _ when v.StartsWith("group:", StringComparison.Ordinal) => "Group " + v[6..],
            _ => v,
        }));

    /// <summary>The reasons of <see cref="IdentityAccess.Via"/>, a group with a link to its page.</summary>
    public static IReadOnlyList<ViaPart> ViaParts(IdentityAccess? access, IReadOnlyList<IdentityGroup> groups)
        => access is null ? [] : [.. access.Via.Select(v => Part(v, groups))];

    private static ViaPart Part(string via, IReadOnlyList<IdentityGroup> groups) => via switch
    {
        "person" => new ViaPart("Given", null),
        "everyone" => new ViaPart("Everyone", null),
        "administrator" => new ViaPart("Administrator", null),
        _ when via.StartsWith("group:", StringComparison.Ordinal) => new ViaPart(via[6..],
            groups.FirstOrDefault(g => g.Name == via[6..]) is { } group ? GroupHref(group.Id) : null),
        _ => new ViaPart(via, null),
    };

    /// <summary>The role a person has in an app, in words: its label, "–" without one, or "The app decides" when the app gives the roles itself.</summary>
    public static string RoleOf(IdentityApp app, IdentityAccess? access)
        => access?.Role is { } role ? app.Roles.FirstOrDefault(r => r.Key == role)?.Label ?? role : app.RolesByIdentity ? "–" : "The app decides";

    /// <summary>What the person has in an app on top of the role, in a few words.</summary>
    public static string Summary(IdentityApp app, IdentityAccess access)
    {
        var parts = app.Permissions.Where(p => access.Permissions.Contains(p.Key)).Select(p => p.Label)
            .Concat(app.Quotas.Where(q => access.Quotas.ContainsKey(q.Key)).Select(q => Quota(q, access.Quotas[q.Key])))
            .ToList();
        return parts.Count == 0 ? "–" : string.Join(" · ", parts);
    }

    /// <summary>What a group (or a person directly) is given in an app, in a few words: the role, the rights, the quotas.</summary>
    public static string Summary(IdentityApp app, IdentityGrant grant)
    {
        var role = grant.Role is { } key ? app.Roles.FirstOrDefault(r => r.Key == key)?.Label ?? key : app.RolesByIdentity ? "the default role" : null;
        var parts = new List<string>();
        if (role is not null)
        {
            parts.Add(role);
        }

        parts.AddRange(app.Permissions.Where(p => grant.Permissions.Contains(p.Key)).Select(p => p.Label));
        parts.AddRange(app.Quotas.Where(q => grant.Quotas.ContainsKey(q.Key)).Select(q => Quota(q, grant.Quotas[q.Key])));
        return parts.Count == 0 ? "Given" : string.Join(" · ", parts);
    }

    /// <summary>"3.2 GB of 50 GB used", or "120,400 tokens used" without a limit; null when the app does not report it.</summary>
    public static string? UsageText(IdentityQuota quota, PlatformQuotaUsage? usage)
    {
        if (usage is null)
        {
            return null;
        }

        var unit = MatIdentityPeople.UnitOf(quota);
        var used = MatIdentityPeople.Show(quota, usage.Used);
        return usage.Limit is { } limit
            ? $"{used} of {MatIdentityPeople.Show(quota, limit)} {unit} used" + (usage.Fixed ? string.Empty : " (the app's own setting)")
            : $"{used} {unit} used, no limit";
    }

    /// <summary>"Storage 50 GB", or "Storage without limit".</summary>
    public static string Quota(IdentityQuota quota, long? value)
        => value is { } number ? $"{quota.Label} {MatIdentityPeople.Show(quota, number)} {MatIdentityPeople.UnitOf(quota)}" : $"{quota.Label} without limit";

    /// <summary>The names of the apps a group gives, by name.</summary>
    public static IReadOnlyList<string> AppsOf(IdentityGroup group, IReadOnlyDictionary<string, string> appNames)
        => [.. group.Grants.Select(g => appNames.GetValueOrDefault(g.App, g.App)).Order(StringComparer.OrdinalIgnoreCase)];

    /// <summary>"5 members · gives Nextcloud, MatDrive" (no apps: "gives no app yet").</summary>
    public static string GroupLine(IdentityGroup group, IReadOnlyDictionary<string, string> appNames)
    {
        var apps = AppsOf(group, appNames);
        return (group.Members.Count == 0 ? "No members" : Count(group.Members.Count, "member")) + " · " + (apps.Count == 0 ? "gives no app yet" : "gives " + string.Join(", ", apps));
    }

    /// <summary>
    /// The icon of each app by its client id at MatIdentity: the catalog's icon of the installed app, MatOS's own logo for MatOS's client. An app that is not
    /// installed here has none (its tile shows its initials).
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string?>> AppIconsAsync(AppService apps, CatalogService catalog, SystemConfigService config, CancellationToken ct)
    {
        var icons = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var app in await apps.ListAsync(ct))
        {
            icons[PersonApps.ClientIdOf(app)] = catalog.IconOf(app.CatalogId);
        }

        icons[(await config.GetAsync(ct)).SelfClientId] = "/img/logo-tile.svg";
        return icons;
    }
}
