using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Integrations;

/// <summary>What a grant gives in one app: the role (null: the default), permissions on top of it, and quotas (null = no limit).</summary>
public sealed record IdentityGrant(string App, string? Role, IReadOnlyList<string> Permissions, IReadOnlyDictionary<string, long?> Quotas);

/// <summary>What a person ends up with in one app, and why (<c>person</c>, <c>group:&lt;name&gt;</c>, <c>everyone</c>, <c>administrator</c>).</summary>
public sealed record IdentityAccess(string App, string? Role, IReadOnlyList<string> Permissions, IReadOnlyDictionary<string, long?> Quotas, IReadOnlyList<string> Via);

/// <summary>A person of MatIdentity as its SCIM endpoint answers them.</summary>
public sealed record IdentityPerson(string Subject, string UserName, string DisplayName, string? Email, bool Active, bool Administrator)
{
    /// <summary>The ids and names of the person's groups.</summary>
    public IReadOnlyList<(string Id, string Name)> Groups { get; init; } = [];

    /// <summary>
    /// Whether the person proved the address (the claim <c>email_verified</c>; SCIM <c>emails[].verified</c>); null when MatIdentity does not say (an older one). A strict app
    /// (Vaultwarden) lets in only a confirmed address: the invitation's link confirms it, else an administrator does (the action <c>confirmEmail</c>).
    /// </summary>
    public bool? EmailVerified { get; init; }

    /// <summary>What is given to the person directly.</summary>
    public IReadOnlyList<IdentityGrant> Grants { get; init; } = [];

    /// <summary>What the person ends up with in each app they may use.</summary>
    public IReadOnlyList<IdentityAccess> Access { get; init; } = [];

    /// <summary>When the person was added (SCIM <c>meta.created</c>, UTC); null when MatIdentity does not say.</summary>
    public DateTime? Created { get; init; }

    /// <summary>When the person was last changed (SCIM <c>meta.lastModified</c>, UTC); null when MatIdentity does not say.</summary>
    public DateTime? Changed { get; init; }
}

/// <summary>A group of MatIdentity: its members (subjects) and what it is given.</summary>
public sealed record IdentityGroup(string Id, string Name, IReadOnlyList<string> Members, IReadOnlyList<IdentityGrant> Grants)
{
    /// <summary>The names of the members by subject (SCIM <c>members[].display</c>; the subject when MatIdentity sends no name).</summary>
    public IReadOnlyDictionary<string, string> MemberNames { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>When the group was added (SCIM <c>meta.created</c>, UTC); null when MatIdentity does not say.</summary>
    public DateTime? Created { get; init; }

    /// <summary>The name of a member: what MatIdentity sent, else the subject.</summary>
    public string NameOf(string subject) => MemberNames.GetValueOrDefault(subject) ?? subject;
}

/// <summary>A role, permission or quota of an app as MatIdentity keeps it (what the forms are drawn from).</summary>
public sealed record IdentityRole(string Key, string Label);

public sealed record IdentityPermission(string Key, string Label, string? Hint, IReadOnlyList<string> Roles);

public sealed record IdentityQuota(string Key, string Label, string Unit, string? Period, long? Min, long? Max, string? Hint);

/// <summary>An app (client) of MatIdentity with what decides who may use it.</summary>
public sealed record IdentityApp(string ClientId, string Name, bool AllowSignIn, string RoleMode, bool OpenToEveryone,
    IReadOnlyList<IdentityRole> Roles, IReadOnlyList<IdentityPermission> Permissions, IReadOnlyList<IdentityQuota> Quotas)
{
    /// <summary>MatIdentity gives the roles (and so the permissions and quotas); else the app does.</summary>
    public bool RolesByIdentity => RoleMode != "app";
}

/// <summary>What a person or group is to be (the form of the People area).</summary>
public sealed record IdentityPersonInput(string UserName, string DisplayName, string? Email, bool Active, bool Administrator, string? Password);

/// <summary>
/// The people of MatIdentity for the People area (MatDesign docs/PLATFORM.md "SCIM at MatIdentity"): SCIM 2.0 at <c>/scim/v2</c> and the actions under
/// <c>/api/v1/people</c>, with MatIdentity's key (MatOS holds it as the broker). Every write names the person who acted (<c>X-Mat-Actor</c>). Nothing here knows
/// an app: the forms come from <see cref="AppsAsync"/>, what MatIdentity keeps of each app's roles, permissions and quotas.
/// </summary>
public sealed class MatIdentityPeople
{
    public const string UserSchema = "urn:ietf:params:scim:schemas:core:2.0:User";
    public const string GroupSchema = "urn:ietf:params:scim:schemas:core:2.0:Group";
    public const string PatchSchema = "urn:ietf:params:scim:api:messages:2.0:PatchOp";
    public const string UserAccess = "urn:mat:scim:schemas:extension:access:1.0:User";
    public const string GroupAccess = "urn:mat:scim:schemas:extension:access:1.0:Group";
    public const string ActorHeader = "X-Mat-Actor";

    /// <summary>
    /// The brand of the mails a write triggers (the invitation, a new password): MatOS's own client at MatIdentity, so a person invited from MatOS gets a mail of MatOS
    /// whose link opens the page in MatOS's look (docs/ENGINES.md "MatIdentity"). An older MatIdentity ignores it.
    /// </summary>
    public const string BrandHeader = "X-Mat-Brand";

    /// <summary>
    /// The HTTP client of these calls: it follows no redirect (an older MatIdentity without SCIM answers <c>/scim/v2</c> with its sign-in page, which must not be taken
    /// for an answer).
    /// </summary>
    public const string HttpClientName = "matidentity-people";

    /// <summary>What a person reads when MatIdentity answers, but not as SCIM (an image from before SCIM).</summary>
    public const string NoScim = "MatIdentity does not speak SCIM yet (an older version): update MatIdentity.";

    private readonly EngineLocator _locator;
    private readonly IHttpClientFactory _http;
    private readonly SystemConfigService? _config;
    private readonly ILogger<MatIdentityPeople> _logger;

    public MatIdentityPeople(EngineLocator locator, IHttpClientFactory http, SystemConfigService? config = null, ILogger<MatIdentityPeople>? logger = null)
    {
        _logger = logger ?? NullLogger<MatIdentityPeople>.Instance;
        _locator = locator;
        _http = http;
        _config = config;
    }

    /// <summary>MatIdentity is installed and MatOS has its key.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default) => await EndpointAsync(ct) is not null;

    // ---- people ----------------------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<IdentityPerson>> PeopleAsync(CancellationToken ct = default)
        => [.. (await ListAsync("Users", ct)).Select(Person).OfType<IdentityPerson>()];

    public async Task<IdentityPerson?> PersonAsync(string subject, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Get, "/scim/v2/Users/" + Uri.EscapeDataString(subject), null, null, ct, notFoundIsNull: true) is JsonObject user ? Person(user) : null;

    /// <summary>Creates a person; without a password and with an e-mail MatIdentity sends an invitation.</summary>
    public async Task<IdentityPerson> CreatePersonAsync(IdentityPersonInput input, string? actor, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(UserSchema, UserAccess),
            ["userName"] = input.UserName,
            ["displayName"] = input.DisplayName,
            ["active"] = input.Active,
            [UserAccess] = new JsonObject { ["administrator"] = input.Administrator },
        };
        if (!string.IsNullOrWhiteSpace(input.Email))
        {
            body["emails"] = new JsonArray(new JsonObject { ["value"] = input.Email.Trim(), ["primary"] = true });
        }

        if (!string.IsNullOrEmpty(input.Password))
        {
            body["password"] = input.Password;
        }

        var answer = await SendAsync(HttpMethod.Post, "/scim/v2/Users", body, actor, ct);
        var person = Person((JsonObject)answer!) ?? throw new InvalidOperationException("MatIdentity answered no person.");
        _logger.LogInformation("Added the person {UserName} ({Subject}) to MatIdentity (administrator: {Administrator}, invited: {Invited})", person.UserName, person.Subject,
            input.Administrator, string.IsNullOrEmpty(input.Password) && !string.IsNullOrWhiteSpace(input.Email));
        return person;
    }

    /// <summary>Changes the details of a person (name, e-mail, active, administrator, and a new password when one is given).</summary>
    public async Task<IdentityPerson> UpdatePersonAsync(string subject, IdentityPersonInput input, string? actor, CancellationToken ct = default)
    {
        var operations = new JsonArray(
            Op("replace", "userName", input.UserName),
            Op("replace", "displayName", input.DisplayName),
            Op("replace", "active", input.Active),
            Op("replace", UserAccess + ":administrator", input.Administrator),
            string.IsNullOrWhiteSpace(input.Email) ? Op("remove", "emails", null) : Op("replace", "emails", new JsonArray(new JsonObject { ["value"] = input.Email.Trim(), ["primary"] = true })));
        if (!string.IsNullOrEmpty(input.Password))
        {
            operations.Add(Op("replace", "password", input.Password));
        }

        var person = await PatchPersonAsync(subject, operations, actor, ct);
        _logger.LogInformation("Changed the person {UserName} ({Subject}) in MatIdentity (active: {Active}, administrator: {Administrator}, the password changed: {NewPassword})",
            input.UserName, subject, input.Active, input.Administrator, !string.IsNullOrEmpty(input.Password));
        return person;
    }

    /// <summary>Lets the person sign in again, or stops them (one PATCH of <c>active</c>, nothing else of the person changes).</summary>
    public async Task<IdentityPerson> SetActiveAsync(string subject, bool active, string? actor, CancellationToken ct = default)
    {
        var person = await PatchPersonAsync(subject, new JsonArray(Op("replace", "active", active)), actor, ct);
        _logger.LogInformation("{Change} the person {UserName} ({Subject}) in MatIdentity", active ? "Activated" : "Deactivated", person.UserName, subject);
        return person;
    }

    /// <summary>Sets what is given to the person directly, in every app (the whole list).</summary>
    public async Task<IdentityPerson> SetPersonGrantsAsync(string subject, IReadOnlyList<IdentityGrant> grants, string? actor, CancellationToken ct = default)
    {
        var person = await PatchPersonAsync(subject, new JsonArray(Op("replace", UserAccess + ":grants", Grants(grants))), actor, ct);
        _logger.LogInformation("Set {Count} grant(s) of the person {UserName} ({Subject}) in MatIdentity", grants.Count, person.UserName, subject);
        return person;
    }

    public async Task DeletePersonAsync(string subject, string? actor, CancellationToken ct = default)
    {
        await SendAsync(HttpMethod.Delete, "/scim/v2/Users/" + Uri.EscapeDataString(subject), null, actor, ct);
        _logger.LogInformation("Removed the person {Subject} from MatIdentity", subject);
    }

    /// <summary><c>invite</c>, <c>resetPassword</c>, <c>signOut</c>, <c>unlock</c>, <c>resetSecondStep</c> or <c>confirmEmail</c>: whether it ran, and the message for the person.</summary>
    public async Task<(bool Ok, string Message)> RunActionAsync(string subject, string action, string? actor, CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Post, $"/api/v1/people/{Uri.EscapeDataString(subject)}/actions/{Uri.EscapeDataString(action)}", null, actor, ct, conflictIsAnswer: true);
        var ok = answer?["ok"]?.GetValue<bool>() == true;
        _logger.LogInformation("The action {Action} for the person {Subject} in MatIdentity: done {Ok}", action, subject, ok);
        return (ok, answer?["message"]?.GetValue<string>() ?? string.Empty);
    }

    // ---- groups ----------------------------------------------------------------------------------------------------------------------

    public async Task<IReadOnlyList<IdentityGroup>> GroupsAsync(CancellationToken ct = default)
        => [.. (await ListAsync("Groups", ct)).Select(Group).OfType<IdentityGroup>()];

    public async Task<IdentityGroup?> GroupAsync(string id, CancellationToken ct = default)
        => await SendAsync(HttpMethod.Get, "/scim/v2/Groups/" + Uri.EscapeDataString(id), null, null, ct, notFoundIsNull: true) is JsonObject group ? Group(group) : null;

    public async Task<IdentityGroup> SaveGroupAsync(string? id, string name, IReadOnlyList<string> members, string? actor, CancellationToken ct = default)
    {
        var body = new JsonObject
        {
            ["schemas"] = new JsonArray(GroupSchema),
            ["displayName"] = name,
            ["members"] = new JsonArray([.. members.Select(m => (JsonNode)new JsonObject { ["value"] = m })]),
        };
        var answer = id is null
            ? await SendAsync(HttpMethod.Post, "/scim/v2/Groups", body, actor, ct)
            : await SendAsync(HttpMethod.Patch, "/scim/v2/Groups/" + Uri.EscapeDataString(id),
                new JsonObject { ["schemas"] = new JsonArray(PatchSchema), ["Operations"] = new JsonArray(Op("replace", "displayName", name), Op("replace", "members", body["members"]!.DeepClone())) }, actor, ct);
        var group = Group((JsonObject)answer!) ?? throw new InvalidOperationException("MatIdentity answered no group.");
        _logger.LogInformation("{Change} the group {Group} ({GroupId}) in MatIdentity with {Count} member(s)", id is null ? "Added" : "Changed", name, group.Id, members.Count);
        return group;
    }

    /// <summary>Gives the group a new name (one PATCH of <c>displayName</c>: the members are not sent again).</summary>
    public async Task<IdentityGroup> RenameGroupAsync(string id, string name, string? actor, CancellationToken ct = default)
    {
        var group = await PatchGroupAsync(id, Op("replace", "displayName", name), actor, ct);
        _logger.LogInformation("Renamed the group {GroupId} to {Group} in MatIdentity", id, name);
        return group;
    }

    /// <summary>Adds people to a group (one PATCH <c>add members</c>); the members it has stay.</summary>
    public async Task<IdentityGroup> AddMembersAsync(string groupId, IReadOnlyCollection<string> subjects, string? actor, CancellationToken ct = default)
    {
        var group = await PatchGroupAsync(groupId, Op("add", "members", new JsonArray([.. subjects.Select(s => (JsonNode)new JsonObject { ["value"] = s })])), actor, ct);
        _logger.LogInformation("Added {Count} person(s) to the group {Group} ({GroupId}) in MatIdentity", subjects.Count, group.Name, groupId);
        return group;
    }

    /// <summary>Takes one person out of a group (one PATCH <c>remove members[value eq "subject"]</c>).</summary>
    public async Task<IdentityGroup> RemoveMemberAsync(string groupId, string subject, string? actor, CancellationToken ct = default)
    {
        var group = await PatchGroupAsync(groupId, Op("remove", $"members[value eq \"{subject}\"]", null), actor, ct);
        _logger.LogInformation("Took the person {Subject} out of the group {Group} ({GroupId}) in MatIdentity", subject, group.Name, groupId);
        return group;
    }

    /// <summary>Adds the person to these groups and takes them out of the others (one change per group that changes).</summary>
    public async Task SetGroupsOfAsync(string subject, IReadOnlySet<string> groupIds, string? actor, CancellationToken ct = default)
    {
        foreach (var group in await GroupsAsync(ct))
        {
            var isIn = group.Members.Contains(subject);
            var wanted = groupIds.Contains(group.Id);
            if (isIn == wanted)
            {
                continue;
            }

            if (wanted)
            {
                await AddMembersAsync(group.Id, [subject], actor, ct);
            }
            else
            {
                await RemoveMemberAsync(group.Id, subject, actor, ct);
            }
        }
    }

    public async Task<IdentityGroup> SetGroupGrantsAsync(string id, IReadOnlyList<IdentityGrant> grants, string? actor, CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Patch, "/scim/v2/Groups/" + Uri.EscapeDataString(id),
            new JsonObject { ["schemas"] = new JsonArray(PatchSchema), ["Operations"] = new JsonArray(Op("replace", GroupAccess + ":grants", Grants(grants))) }, actor, ct);
        var group = Group((JsonObject)answer!) ?? throw new InvalidOperationException("MatIdentity answered no group.");
        _logger.LogInformation("Set {Count} grant(s) of the group {Group} ({GroupId}) in MatIdentity", grants.Count, group.Name, id);
        return group;
    }

    public async Task DeleteGroupAsync(string id, string? actor, CancellationToken ct = default)
    {
        await SendAsync(HttpMethod.Delete, "/scim/v2/Groups/" + Uri.EscapeDataString(id), null, actor, ct);
        _logger.LogInformation("Removed the group {GroupId} from MatIdentity", id);
    }

    // ---- apps ------------------------------------------------------------------------------------------------------------------------

    /// <summary>The apps of MatIdentity with their role mode, roles, permissions and quotas.</summary>
    public async Task<IReadOnlyList<IdentityApp>> AppsAsync(CancellationToken ct = default)
    {
        var answer = await SendAsync(HttpMethod.Get, "/api/v1/clients", null, null, ct);
        return answer is JsonArray clients ? [.. clients.OfType<JsonObject>().Select(App).OfType<IdentityApp>()] : [];
    }

    // ---- reading ---------------------------------------------------------------------------------------------------------------------

    private static IdentityPerson? Person(JsonObject user)
    {
        if (Text(user, "id") is not { } id || Text(user, "userName") is not { } userName)
        {
            return null;
        }

        var first = (user["emails"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(e => Text(e, "value") is not null);
        var email = first is null ? null : Text(first, "value");
        var extension = user[UserAccess] as JsonObject;
        return new IdentityPerson(id, userName, Text(user, "displayName") ?? userName, email, user["active"]?.GetValue<bool>() != false, extension?["administrator"]?.GetValue<bool>() == true)
        {
            EmailVerified = first?["verified"] is JsonValue verified && verified.TryGetValue<bool>(out var proved) ? proved : null,
            Groups = [.. ((user["groups"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(g => (Text(g, "value") ?? string.Empty, Text(g, "display") ?? string.Empty))],
            Grants = GrantsOf(extension?["grants"]),
            Access = [.. ((extension?["access"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(a => new IdentityAccess(
                Text(a, "app") ?? string.Empty, Text(a, "role"), Keys(a["permissions"]), QuotasOf(a["quotas"]), Keys(a["via"])))],
            Created = Date(user["meta"] as JsonObject, "created"),
            Changed = Date(user["meta"] as JsonObject, "lastModified"),
        };
    }

    private static IdentityGroup? Group(JsonObject group)
    {
        if (Text(group, "id") is not { } id)
        {
            return null;
        }

        var members = new List<string>();
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var member in (group["members"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            if (Text(member, "value") is { } subject)
            {
                members.Add(subject);
                names[subject] = Text(member, "display") ?? subject;
            }
        }

        return new IdentityGroup(id, Text(group, "displayName") ?? id, members, GrantsOf((group[GroupAccess] as JsonObject)?["grants"]))
        {
            MemberNames = names,
            Created = Date(group["meta"] as JsonObject, "created"),
        };
    }

    /// <summary>A time of SCIM <c>meta</c> (ISO 8601) in UTC; null when it is missing or no time.</summary>
    private static DateTime? Date(JsonObject? meta, string name)
        => Text(meta, name) is { } text && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? time.UtcDateTime : null;

    private static IdentityApp? App(JsonObject client)
        => Text(client, "clientId") is { } id
            ? new IdentityApp(id, Text(client, "displayName") ?? id, client["allowSignIn"]?.GetValue<bool>() != false, Text(client, "roleMode") ?? "matidentity",
                client["openToEveryone"]?.GetValue<bool>() == true,
                [.. ((client["roles"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(r => new IdentityRole(Text(r, "key") ?? string.Empty, Text(r, "label") ?? string.Empty))],
                [.. ((client["permissions"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(p => new IdentityPermission(Text(p, "key") ?? string.Empty, Text(p, "label") ?? string.Empty, Text(p, "hint"), Keys(p["roles"])))],
                [.. ((client["quotas"] as JsonArray)?.OfType<JsonObject>() ?? []).Select(q => new IdentityQuota(Text(q, "key") ?? string.Empty, Text(q, "label") ?? string.Empty,
                    Text(q, "unit") ?? "count", Text(q, "period"), Long(q["min"]), Long(q["max"]), Text(q, "hint")))])
            : null;

    private static IReadOnlyList<IdentityGrant> GrantsOf(JsonNode? node)
        => [.. ((node as JsonArray)?.OfType<JsonObject>() ?? []).Where(g => Text(g, "app") is not null)
            .Select(g => new IdentityGrant(Text(g, "app")!, Text(g, "role"), Keys(g["permissions"]), QuotasOf(g["quotas"])))];

    private static JsonArray Grants(IReadOnlyList<IdentityGrant> grants)
        => new([.. grants.Select(g =>
        {
            var quotas = new JsonObject();
            foreach (var (key, value) in g.Quotas)
            {
                quotas[key] = value is { } number ? JsonValue.Create(number) : null;
            }

            return (JsonNode)new JsonObject
            {
                ["app"] = g.App,
                ["role"] = g.Role,
                ["permissions"] = new JsonArray([.. g.Permissions.Select(p => (JsonNode)p)]),
                ["quotas"] = quotas,
            };
        })]);

    private static IReadOnlyDictionary<string, long?> QuotasOf(JsonNode? node)
    {
        var quotas = new Dictionary<string, long?>(StringComparer.Ordinal);
        foreach (var (key, value) in (node as JsonObject) ?? [])
        {
            quotas[key] = Long(value);
        }

        return quotas;
    }

    private static IReadOnlyList<string> Keys(JsonNode? node)
        => [.. ((node as JsonArray) ?? []).OfType<JsonValue>().Select(v => v.TryGetValue<string>(out var s) ? s : null).OfType<string>()];

    private static long? Long(JsonNode? node) => node is JsonValue value && value.TryGetValue<long>(out var number) ? number : null;

    private static string? Text(JsonObject? node, string name)
        => node?[name] is JsonValue value && value.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    private static JsonObject Op(string op, string path, JsonNode? value)
    {
        var operation = new JsonObject { ["op"] = op, ["path"] = path };
        if (op != "remove")
        {
            operation["value"] = value;
        }

        return operation;
    }

    private static JsonObject Op(string op, string path, string? value) => Op(op, path, value is null ? null : JsonValue.Create(value));

    private static JsonObject Op(string op, string path, bool value) => Op(op, path, JsonValue.Create(value));

    private async Task<IdentityPerson> PatchPersonAsync(string subject, JsonArray operations, string? actor, CancellationToken ct)
    {
        var answer = await SendAsync(HttpMethod.Patch, "/scim/v2/Users/" + Uri.EscapeDataString(subject),
            new JsonObject { ["schemas"] = new JsonArray(PatchSchema), ["Operations"] = operations }, actor, ct);
        return Person((JsonObject)answer!) ?? throw new InvalidOperationException("MatIdentity answered no person.");
    }

    /// <summary>One PATCH of a group; a MatIdentity that answers without the group is asked for it.</summary>
    private async Task<IdentityGroup> PatchGroupAsync(string id, JsonObject operation, string? actor, CancellationToken ct)
    {
        var answer = await SendAsync(HttpMethod.Patch, "/scim/v2/Groups/" + Uri.EscapeDataString(id),
            new JsonObject { ["schemas"] = new JsonArray(PatchSchema), ["Operations"] = new JsonArray(operation) }, actor, ct);
        return (answer is JsonObject group ? Group(group) : null)
            ?? await GroupAsync(id, ct)
            ?? throw new InvalidOperationException("MatIdentity answered no group.");
    }

    /// <summary>Every resource of a SCIM list (all pages).</summary>
    private async Task<IReadOnlyList<JsonObject>> ListAsync(string resource, CancellationToken ct)
    {
        var all = new List<JsonObject>();
        var start = 1;
        while (true)
        {
            var page = await SendAsync(HttpMethod.Get, $"/scim/v2/{resource}?startIndex={start}&count=500", null, null, ct) as JsonObject;
            var items = (page?["Resources"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            all.AddRange(items);
            var total = page?["totalResults"]?.GetValue<int>() ?? all.Count;
            if (items.Count == 0 || all.Count >= total)
            {
                return all;
            }

            start += items.Count;
        }
    }

    private async Task<EngineEndpoint?> EndpointAsync(CancellationToken ct) => await _locator.FindAsync(EngineIds.MatIdentity, ManagedVariables.ApiKey, ct);

    /// <summary>A request to MatIdentity with its key; a refusal becomes an <see cref="InvalidOperationException"/> with MatIdentity's words.</summary>
    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, string? actor, CancellationToken ct, bool notFoundIsNull = false, bool conflictIsAnswer = false)
    {
        var endpoint = await EndpointAsync(ct) ?? throw new InvalidOperationException("MatIdentity is not installed.");
        using var request = new HttpRequestMessage(method, endpoint.BaseUrl + path);
        request.Headers.Add("X-Api-Key", endpoint.ApiKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/scim+json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (!string.IsNullOrEmpty(actor))
        {
            request.Headers.Add(ActorHeader, actor);
        }

        // A write of MatOS signed in through MatIdentity names MatOS's brand: the mails it triggers look like MatOS.
        if (method != HttpMethod.Get && _config is not null && await _config.GetAsync(ct) is { Identity: not null } config)
        {
            request.Headers.Add(BrandHeader, config.SelfClientId);
        }

        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/scim+json");
        }

        var client = _http.CreateClient(HttpClientName);
        client.Timeout = TimeSpan.FromSeconds(30);
        using var response = await client.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        var json = IsJson(response);
        if ((int)response.StatusCode is >= 300 and < 400 || (!json && !string.IsNullOrWhiteSpace(text)))
        {
            // A redirect (to the sign-in page) or a page instead of JSON: this MatIdentity has no SCIM.
            throw new InvalidOperationException(NoScim);
        }

        if (response.StatusCode == HttpStatusCode.NotFound && notFoundIsNull)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode && !(conflictIsAnswer && response.StatusCode == HttpStatusCode.Conflict))
        {
            throw new InvalidOperationException(Message(text) ?? $"MatIdentity answered HTTP {(int)response.StatusCode}.");
        }

        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(NoScim);
        }
    }

    /// <summary>The answer is JSON (<c>application/json</c>, <c>application/scim+json</c>, any <c>+json</c>).</summary>
    private static bool IsJson(HttpResponseMessage response)
        => response.Content.Headers.ContentType?.MediaType is { } type
           && (type.Equals("application/json", StringComparison.OrdinalIgnoreCase) || type.EndsWith("+json", StringComparison.OrdinalIgnoreCase));

    /// <summary>What MatIdentity said: the SCIM <c>detail</c>, the first of <c>errors</c>, or null.</summary>
    private static string? Message(string text)
    {
        try
        {
            var node = JsonNode.Parse(text);
            return node?["detail"]?.GetValue<string>()
                ?? (node?["errors"] as JsonObject)?.Select(e => e.Value?.GetValue<string>()).FirstOrDefault(m => !string.IsNullOrEmpty(m))
                ?? node?["message"]?.GetValue<string>();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A quota for people: GB for bytes, the period after the unit.</summary>
    public static string UnitOf(IdentityQuota quota)
    {
        var unit = quota.Unit switch { "bytes" => "GB", "count" => "items", _ => quota.Unit };
        return quota.Period switch { "day" => unit + " per day", "month" => unit + " per month", _ => unit };
    }

    /// <summary>A value of a quota as a person reads it (GB for bytes).</summary>
    public static string Show(IdentityQuota quota, long value)
        => quota.Unit == "bytes"
            ? (value / (1024d * 1024 * 1024)).ToString("0.###", CultureInfo.InvariantCulture)
            : value.ToString("N0", CultureInfo.InvariantCulture);
}
