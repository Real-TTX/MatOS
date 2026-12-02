using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MatOS.Core.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace MatOS.Core.Integrations;

/// <summary>What the address service said about a name (<c>GET /api/v1/names/{name}</c>).</summary>
public sealed record NameCheck(string Name, bool Available, string? Reason, string? Address);

/// <summary>A new registration (<c>POST /api/v1/instances</c>): the key comes only this once.</summary>
public sealed record HostedRegistration(string Name, string Zone, string Key, string Mode);

/// <summary>The install as the address service sees it (<c>GET /api/v1/instance</c>).</summary>
public sealed record HostedInstance(
    string Name,
    string Zone,
    string Mode,
    string? PublicIp,
    string? PublicIpv4,
    string? PublicIpv6,
    bool TunnelConnected,
    DateTime? LastSeen);

/// <summary>A link that was started (<c>POST /api/v1/link</c>): MatOS keeps the device code; the person enters the user code at the verification address.</summary>
public sealed record CloudLinkStart(string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, int ExpiresIn, int Interval);

/// <summary>The link was approved (<c>POST /api/v1/link/token</c>): the key of this installation comes this once.</summary>
public sealed record CloudLinked(string Key, string Email, long InstallationId, string Label);

/// <summary>An address of the account as this installation sees it; <see cref="Assigned"/> is <c>here</c>, <c>other</c> or <c>none</c>.</summary>
public sealed record CloudAddress(string Name, string Zone, string Address, string Kind, string Mode, string Assigned, bool TunnelConnected, bool Blocked);

/// <summary>This installation in the Mattiverse account (<c>GET /api/v1/installation</c>).</summary>
public sealed record CloudInstallation(long Id, string Label, string Email, int AddressLimit, IReadOnlyList<CloudAddress> Addresses);

/// <summary>
/// The credential for the DNS challenge of the free address (<c>POST /api/v1/instance/acme</c>, docs/SERVICES.md "One certificate for a free address"): it may set
/// only the TXT record <c>_acme-challenge.&lt;name&gt;.&lt;zone&gt;</c>, through the API of acme-dns at <see cref="ServerUrl"/>. The password comes this once.
/// </summary>
public sealed record HostedAcme(string ServerUrl, string Username, string Password, string Subdomain);

/// <summary>What the address service found when it tried to reach the install directly (<c>POST /api/v1/instance/check</c>).</summary>
public sealed record DirectCheck(string? PublicIp, bool Http, bool Https, string? Detail)
{
    /// <summary>Both ports answer from outside: the direct mode can be switched on.</summary>
    public bool Reachable => Http && Https;
}

/// <summary>
/// The answer of the address service: the value, or why there is none. <see cref="Unreachable"/> means the service could not be asked at all (no
/// connection, a timeout, an answer that is not its own), so the caller can offer another way or a retry; <see cref="Error"/> is the code of the service
/// (<c>taken</c>, <c>no-public-ip</c>, ...) and <see cref="Message"/> says it in plain words.
/// </summary>
public sealed record ServicesResult<T>(T? Value, bool Unreachable, string? Error, string? Message, HttpStatusCode? Status = null)
{
    public bool Ok => Value is not null && !Unreachable && Error is null;

    /// <summary>The service does not know the key (any more): the name was given back elsewhere or the service lost it.</summary>
    public bool KeyRefused => Status == HttpStatusCode.Unauthorized;

    public static ServicesResult<T> Of(T value) => new(value, false, null, null);
}

/// <summary>
/// Client of the address service (<c>services.mattiverse.de</c>, docs/SERVICES.md "API v1"), which gives an install without a domain a free address
/// <c>&lt;name&gt;.my.mattiverse.de</c>. Short timeouts: the setup assistant asks while the person types. Nothing throws for a service that is down: every
/// call returns a <see cref="ServicesResult{T}"/> that says so.
/// </summary>
public sealed partial class ServicesClient
{
    public const string HttpClientName = "matos-services";

    /// <summary>What the setup assistant and the settings say when the service cannot be asked.</summary>
    public const string UnreachableMessage = "The address service cannot be reached right now. Choose another way or try again in a moment.";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IHttpClientFactory _http;
    private readonly MatOSOptions _options;
    private readonly ILogger<ServicesClient> _logger;

    public ServicesClient(IHttpClientFactory http, IOptions<MatOSOptions> options, ILogger<ServicesClient>? logger = null)
    {
        _logger = logger ?? NullLogger<ServicesClient>.Instance;
        _http = http;
        _options = options.Value;
    }

    /// <summary>The address of the service without a trailing slash.</summary>
    public string BaseUrl => BaseOf(_options.ServicesUrl);

    public static string BaseOf(string? url) => string.IsNullOrWhiteSpace(url) ? "https://services.mattiverse.de" : url.Trim().TrimEnd('/');

    /// <summary>The DynDNS address Matddns calls in direct mode (the placeholders are Matddns's).</summary>
    public string DynDnsUpdateUrl => $"{BaseUrl}/nic/update?hostname={{hostname}}&myip={{ip}}";

    // ------------------------------------------------------------------ names

    /// <summary>
    /// The rules of the service for a name (3 to 32 of <c>a-z</c>, <c>0-9</c>, <c>-</c>, not at the ends, no <c>--</c> in positions 3 and 4), checked here
    /// first so an invalid name is answered without asking. Returns the lowered name, or null when it breaks a rule.
    /// </summary>
    public static string? Normalize(string? name)
    {
        var lowered = name?.Trim().ToLowerInvariant() ?? string.Empty;
        return NamePattern().IsMatch(lowered) && !(lowered.Length >= 4 && lowered[2] == '-' && lowered[3] == '-') ? lowered : null;
    }

    /// <summary>The names the service keeps for itself (docs/SERVICES.md "Names"); the service decides, this only saves a question.</summary>
    public static readonly IReadOnlySet<string> Reserved = new HashSet<string>(StringComparer.Ordinal)
    {
        "www", "mail", "smtp", "imap", "ns", "ns1", "ns2", "dns", "api", "admin", "root", "services", "service", "matos", "my", "mattiverse", "status",
        "support", "help", "test", "demo", "app", "apps", "login", "auth", "id", "cdn", "static", "assets", "ftp", "vpn", "tunnel", "edge", "relay", "localhost",
    };

    /// <summary>Is the name free? An invalid or reserved name is answered here without asking the service.</summary>
    public async Task<ServicesResult<NameCheck>> CheckNameAsync(string? name, CancellationToken ct = default)
    {
        var normalized = Normalize(name);
        if (normalized is null)
        {
            return ServicesResult<NameCheck>.Of(new NameCheck(name?.Trim().ToLowerInvariant() ?? string.Empty, false, "invalid", null));
        }

        if (Reserved.Contains(normalized))
        {
            return ServicesResult<NameCheck>.Of(new NameCheck(normalized, false, "reserved", $"{normalized}.{HostedAddress.DefaultZone}"));
        }

        var result = await SendAsync(HttpMethod.Get, $"api/v1/names/{Uri.EscapeDataString(normalized)}", null, null, TimeSpan.FromSeconds(5), ct);
        if (result.Value is not JsonObject body)
        {
            return Fail<NameCheck>(result);
        }

        return ServicesResult<NameCheck>.Of(new NameCheck(
            body["name"]?.GetValue<string>() ?? normalized,
            body["available"]?.GetValue<bool>() ?? false,
            body["reason"]?.GetValue<string>(),
            body["address"]?.GetValue<string>()));
    }

    /// <summary>Registers the name for this install. The key in the answer is the only copy: store it at once.</summary>
    public async Task<ServicesResult<HostedRegistration>> RegisterAsync(string name, string? version, CancellationToken ct = default)
    {
        var body = new JsonObject { ["name"] = name };
        if (!string.IsNullOrEmpty(version))
        {
            body["version"] = version;
        }

        var result = await SendAsync(HttpMethod.Post, "api/v1/instances", body, null, TimeSpan.FromSeconds(15), ct);
        if (result.Value is not JsonObject answer || answer["key"]?.GetValue<string>() is not { Length: > 0 } key)
        {
            return Fail<HostedRegistration>(result);
        }

        return ServicesResult<HostedRegistration>.Of(new HostedRegistration(
            answer["name"]?.GetValue<string>() ?? name,
            answer["zone"]?.GetValue<string>() ?? HostedAddress.DefaultZone,
            key,
            answer["mode"]?.GetValue<string>() ?? HostedAddress.Tunnel));
    }

    // ------------------------------------------------------------------ the Mattiverse account

    /// <summary>Starts the link to a Mattiverse account (the device flow, docs/SERVICES.md "Linking a MatOS"): MatOS shows the user code, the person approves it.</summary>
    public async Task<ServicesResult<CloudLinkStart>> StartLinkAsync(string? label, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Post, "api/v1/link", new JsonObject { ["label"] = label, ["version"] = AppVersion.Current }, null, TimeSpan.FromSeconds(10), ct);
        if (result.Value is not JsonObject body || Text(body["deviceCode"]) is not { } device || Text(body["userCode"]) is not { } user)
        {
            return Fail<CloudLinkStart>(result);
        }

        return ServicesResult<CloudLinkStart>.Of(new CloudLinkStart(device, user, Text(body["verificationUri"]) ?? $"{BaseUrl}/link",
            Text(body["verificationUriComplete"]) ?? $"{BaseUrl}/link?code={Uri.EscapeDataString(user)}",
            body["expiresIn"]?.GetValue<int>() ?? 900, body["interval"]?.GetValue<int>() ?? 5));
    }

    /// <summary>
    /// Asks once whether the person approved: the key, or the error <c>authorization-pending</c>, <c>slow-down</c>, <c>denied</c>, <c>expired</c> or
    /// <c>invalid</c>.
    /// </summary>
    public async Task<ServicesResult<CloudLinked>> PollLinkAsync(string deviceCode, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Post, "api/v1/link/token", new JsonObject { ["deviceCode"] = deviceCode }, null, TimeSpan.FromSeconds(10), ct);
        if (result.Value is not JsonObject body || Text(body["key"]) is not { } key || body["installation"] is not JsonObject installation)
        {
            return Fail<CloudLinked>(result);
        }

        return ServicesResult<CloudLinked>.Of(new CloudLinked(key, Text(body["email"]) ?? string.Empty,
            installation["id"]?.GetValue<long>() ?? 0, Text(installation["label"]) ?? string.Empty));
    }

    /// <summary>This installation in its account, with the account's addresses (also how the cloud learns that it is online, and its version).</summary>
    public async Task<ServicesResult<CloudInstallation>> GetInstallationAsync(string key, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Get, "api/v1/installation", null, key, TimeSpan.FromSeconds(10), ct);
        if (result.Value is not JsonObject body)
        {
            return Fail<CloudInstallation>(result);
        }

        var addresses = (body["addresses"] as JsonArray)?.OfType<JsonObject>().Select(a => new CloudAddress(
            Text(a["name"]) ?? string.Empty, Text(a["zone"]) ?? HostedAddress.DefaultZone, Text(a["address"]) ?? string.Empty, Text(a["kind"]) ?? "matos",
            Text(a["mode"]) ?? HostedAddress.Tunnel, Text(a["assigned"]) ?? "none", a["tunnelConnected"]?.GetValue<bool>() ?? false,
            a["blocked"]?.GetValue<bool>() ?? false)).ToList() ?? [];
        return ServicesResult<CloudInstallation>.Of(new CloudInstallation(body["id"]?.GetValue<long>() ?? 0, Text(body["label"]) ?? string.Empty,
            Text(body["email"]) ?? string.Empty, body["addressLimit"]?.GetValue<int>() ?? 0, addresses));
    }

    /// <summary>A new free address of the account, assigned to this installation; its key comes this once.</summary>
    public async Task<ServicesResult<HostedRegistration>> CreateAddressAsync(string cloudKey, string name, CancellationToken ct = default)
        => RegistrationOf(await SendAsync(HttpMethod.Post, "api/v1/installation/addresses", new JsonObject { ["name"] = name }, cloudKey, TimeSpan.FromSeconds(15), ct), name);

    /// <summary>Uses an address of the account here (one assigned to this installation, or to none): a new key for it.</summary>
    public async Task<ServicesResult<HostedRegistration>> UseAddressAsync(string cloudKey, string name, CancellationToken ct = default)
        => RegistrationOf(await SendAsync(HttpMethod.Post, $"api/v1/installation/addresses/{Uri.EscapeDataString(name)}/use", new JsonObject(), cloudKey, TimeSpan.FromSeconds(15), ct), name);

    /// <summary>Hands a name registered before the accounts to the account (its key proves it; the key stays the same).</summary>
    public async Task<ServicesResult<bool>> ClaimAsync(string cloudKey, string addressKey, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Post, "api/v1/installation/claim", new JsonObject { ["key"] = addressKey }, cloudKey, TimeSpan.FromSeconds(10), ct);
        return result.Unreachable || result.Error is not null ? Fail<bool>(result) : ServicesResult<bool>.Of(true);
    }

    /// <summary>Ends the link: the key of the installation stops; the addresses stay with the account.</summary>
    public async Task<ServicesResult<bool>> UnlinkAsync(string cloudKey, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Delete, "api/v1/installation", null, cloudKey, TimeSpan.FromSeconds(10), ct);
        return result.Unreachable || result.Error is not null ? Fail<bool>(result) : ServicesResult<bool>.Of(true);
    }

    private static ServicesResult<HostedRegistration> RegistrationOf(ServicesResult<JsonNode> result, string name)
    {
        if (result.Value is not JsonObject answer || Text(answer["key"]) is not { } key)
        {
            return Fail<HostedRegistration>(result);
        }

        return ServicesResult<HostedRegistration>.Of(new HostedRegistration(Text(answer["name"]) ?? name, Text(answer["zone"]) ?? HostedAddress.DefaultZone, key,
            Text(answer["mode"]) ?? HostedAddress.Tunnel));
    }

    // ------------------------------------------------------------------ the install

    public async Task<ServicesResult<HostedInstance>> GetAsync(string key, CancellationToken ct = default)
        => InstanceOf(await SendAsync(HttpMethod.Get, "api/v1/instance", null, key, TimeSpan.FromSeconds(5), ct));

    /// <summary>Tells the service the mode (<c>tunnel</c> or <c>direct</c>); direct is refused (<c>no-public-ip</c>) while it knows no public IP.</summary>
    public async Task<ServicesResult<HostedInstance>> SetModeAsync(string key, string mode, CancellationToken ct = default)
        => InstanceOf(await SendAsync(HttpMethod.Put, "api/v1/instance", new JsonObject { ["mode"] = mode }, key, TimeSpan.FromSeconds(10), ct));

    /// <summary>Lets the service try to reach this install directly on 80 and 443 (it takes a few seconds: two connections from outside).</summary>
    public async Task<ServicesResult<DirectCheck>> CheckDirectAsync(string key, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Post, "api/v1/instance/check", new JsonObject(), key, TimeSpan.FromSeconds(30), ct);
        if (result.Value is not JsonObject body)
        {
            return Fail<DirectCheck>(result);
        }

        return ServicesResult<DirectCheck>.Of(new DirectCheck(
            body["publicIp"]?.GetValue<string>(),
            body["http"]?.GetValue<bool>() ?? false,
            body["https"]?.GetValue<bool>() ?? false,
            body["detail"]?.GetValue<string>()));
    }

    /// <summary>
    /// A new credential for the DNS challenge of the free address (an earlier one ends). A service from before it answers 404: <see cref="ServicesResult{T}.Unreachable"/>,
    /// and the certificates stay one per address.
    /// </summary>
    public async Task<ServicesResult<HostedAcme>> IssueAcmeAsync(string key, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Post, "api/v1/instance/acme", new JsonObject(), key, TimeSpan.FromSeconds(10), ct);
        if (result.Value is not JsonObject body)
        {
            return Fail<HostedAcme>(result);
        }

        return Text(body["serverUrl"]) is { } url && Text(body["username"]) is { } user && Text(body["password"]) is { } password
            && Text(body["subdomain"]) is { } subdomain
            ? ServicesResult<HostedAcme>.Of(new HostedAcme(url, user, password, subdomain))
            : new ServicesResult<HostedAcme>(null, true, null, UnreachableMessage, result.Status);
    }

    /// <summary>Gives the name back: the tunnel is closed and the records disappear at the service.</summary>
    public async Task<ServicesResult<bool>> ReleaseAsync(string key, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Delete, "api/v1/instance", null, key, TimeSpan.FromSeconds(10), ct);
        return result.Unreachable || result.Error is not null ? Fail<bool>(result) : ServicesResult<bool>.Of(true);
    }

    // ------------------------------------------------------------------ reachability and own domains

    /// <summary>
    /// Lets the service try the web ports of this connection from outside (<c>POST /api/v1/ports/check</c>, anonymous; with the key when there is one):
    /// which of 80 and 443 answer on IPv4 and IPv6, and whether Caddy answers. <c>429</c> is <c>too-many-checks</c>.
    /// </summary>
    public async Task<ServicesResult<PortCheck>> CheckPortsAsync(string? key, int? port = null, CancellationToken ct = default)
    {
        var body = new JsonObject();
        if (port is { } p)
        {
            body["port"] = p;
        }

        var result = await SendAsync(HttpMethod.Post, "api/v1/ports/check", body, key, TimeSpan.FromSeconds(30), ct);
        if (result.Value is not JsonObject answer)
        {
            return Fail<PortCheck>(result);
        }

        var ports = (answer["ports"] as JsonArray)?.OfType<JsonObject>()
            .Where(o => o["port"] is JsonValue)
            .Select(o => new PortState(o["port"]!.GetValue<int>(), Text(o["ipv4"]), Text(o["ipv6"]), Text(o["web"])))
            .ToList() ?? [];
        return ServicesResult<PortCheck>.Of(new PortCheck(Text(answer["ipv4"]), Text(answer["ipv6"]),
            answer["checkedAt"] is JsonValue at && at.TryGetValue<DateTime>(out var checkedAt) ? checkedAt : null, ports));
    }

    /// <summary>
    /// Registers an own domain for the tunnel of this install (<c>POST /api/v1/instance/domains</c>): the service carries it once <c>*.domain</c> is a CNAME to
    /// the tunnel name. Returns the status (<c>pending</c>, <c>verified</c>, <c>failed</c>).
    /// </summary>
    public async Task<ServicesResult<string>> AddDomainAsync(string key, string domain, CancellationToken ct = default)
        => StatusOf(await SendAsync(HttpMethod.Post, "api/v1/instance/domains", new JsonObject { ["domain"] = domain }, key, TimeSpan.FromSeconds(10), ct), domain);

    /// <summary>The status of an own domain at the service (<c>GET /api/v1/instance/domains/{domain}</c>).</summary>
    public async Task<ServicesResult<string>> DomainStatusAsync(string key, string domain, CancellationToken ct = default)
        => StatusOf(await SendAsync(HttpMethod.Get, $"api/v1/instance/domains/{Uri.EscapeDataString(domain)}", null, key, TimeSpan.FromSeconds(10), ct), domain);

    /// <summary>Takes an own domain off the tunnel (<c>DELETE /api/v1/instance/domains/{domain}</c>); a domain the service does not know counts as removed.</summary>
    public async Task<ServicesResult<bool>> RemoveDomainAsync(string key, string domain, CancellationToken ct = default)
    {
        var result = await SendAsync(HttpMethod.Delete, $"api/v1/instance/domains/{Uri.EscapeDataString(domain)}", null, key, TimeSpan.FromSeconds(10), ct);
        return result.Status == HttpStatusCode.NotFound || (!result.Unreachable && result.Error is null) ? ServicesResult<bool>.Of(true) : Fail<bool>(result);
    }

    /// <summary>The status of a domain in an answer: <c>{status}</c>, <c>{domain, status}</c> or a list of them.</summary>
    private static ServicesResult<string> StatusOf(ServicesResult<JsonNode> result, string domain)
    {
        var item = result.Value switch
        {
            JsonArray list => list.OfType<JsonObject>().FirstOrDefault(o => string.Equals(Text(o["domain"]), domain, StringComparison.OrdinalIgnoreCase)),
            JsonObject { } o when o["domains"] is JsonArray list => list.OfType<JsonObject>().FirstOrDefault(d => string.Equals(Text(d["domain"]), domain, StringComparison.OrdinalIgnoreCase)),
            JsonObject o => o,
            _ => null,
        };
        return item is not null && Text(item["status"]) is { } status ? ServicesResult<string>.Of(status) : Fail<string>(result);
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length > 0 ? text : null;

    // ------------------------------------------------------------------ plumbing

    private static ServicesResult<HostedInstance> InstanceOf(ServicesResult<JsonNode> result)
    {
        if (result.Value is not JsonObject body)
        {
            return Fail<HostedInstance>(result);
        }

        return ServicesResult<HostedInstance>.Of(new HostedInstance(
            body["name"]?.GetValue<string>() ?? string.Empty,
            body["zone"]?.GetValue<string>() ?? HostedAddress.DefaultZone,
            body["mode"]?.GetValue<string>() ?? HostedAddress.Tunnel,
            body["publicIp"]?.GetValue<string>(),
            body["publicIpv4"]?.GetValue<string>(),
            body["publicIpv6"]?.GetValue<string>(),
            body["tunnelConnected"]?.GetValue<bool>() ?? false,
            body["lastSeen"] is JsonValue seen && seen.TryGetValue<DateTime>(out var at) ? at : null));
    }

    private static ServicesResult<T> Fail<T>(ServicesResult<JsonNode> result)
        => result.Unreachable || result.Error is not null
            ? new ServicesResult<T>(default, result.Unreachable, result.Error, result.Message, result.Status)
            : new ServicesResult<T>(default, true, null, UnreachableMessage, result.Status);

    /// <summary>
    /// Sends a request and reads the JSON answer. A connection that fails, a timeout and an answer that is not JSON of the service (a proxy's error page) are
    /// <see cref="ServicesResult{T}.Unreachable"/>; an error of the service carries its code. An empty success is an empty object.
    /// </summary>
    private async Task<ServicesResult<JsonNode>> SendAsync(HttpMethod method, string path, JsonNode? body, string? key, TimeSpan timeout, CancellationToken ct)
    {
        var client = _http.CreateClient(HttpClientName);
        client.Timeout = timeout;
        using var request = new HttpRequestMessage(method, $"{BaseUrl}/{path}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.UserAgent.ParseAdd($"MatOS/{AppVersion.Current}");
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: Json);
        }

        HttpResponseMessage response;
        try
        {
            response = await client.SendAsync(request, ct);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogDebug(ex, "MatOS Services could not be reached for {Path}", path);
            return new ServicesResult<JsonNode>(null, true, null, UnreachableMessage);
        }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "MatOS Services did not answer {Path} in time", path);
            return new ServicesResult<JsonNode>(null, true, null, UnreachableMessage);
        }

        using var _ = response;
        string text;
        try
        {
            text = await response.Content.ReadAsStringAsync(ct);
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException) && !ct.IsCancellationRequested)
        {
            _logger.LogDebug(ex, "The answer of MatOS Services to {Path} broke off", path);
            return new ServicesResult<JsonNode>(null, true, null, UnreachableMessage, response.StatusCode);
        }

        JsonNode? node = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try
            {
                node = JsonNode.Parse(text);
            }
            catch (JsonException ex)
            {
                // A page of a proxy in front of the service (a 502 while it restarts): the service itself did not answer.
                _logger.LogDebug(ex, "MatOS Services answered {Path} with HTTP {Status} and no JSON", path, (int)response.StatusCode);
                return new ServicesResult<JsonNode>(null, true, null, UnreachableMessage, response.StatusCode);
            }
        }

        if (response.IsSuccessStatusCode)
        {
            return new ServicesResult<JsonNode>(node ?? new JsonObject(), false, null, null, response.StatusCode);
        }

        var error = (node as JsonObject)?["error"]?.GetValue<string>();
        if (error is null && response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.TooManyRequests))
        {
            return new ServicesResult<JsonNode>(null, true, null, UnreachableMessage, response.StatusCode);
        }

        error ??= response.StatusCode == HttpStatusCode.Unauthorized ? "unauthorized" : "too-many-requests";
        return new ServicesResult<JsonNode>(null, false, error, MessageFor(error), response.StatusCode);
    }

    /// <summary>The plain words for a code of the service (or of the name check here).</summary>
    public static string MessageFor(string? code) => code switch
    {
        "invalid" => "Use 3 to 32 letters, digits and dashes; no dash at the start or the end.",
        "reserved" => "This name is reserved. Please choose another one.",
        "taken" => "This name is taken. Please choose another one.",
        // A name an administrator blocked: for the person it is simply not to be had.
        "blocked" => "This name is not available. Please choose another one.",
        "too-many-registrations" => "Too many addresses were registered from your internet connection today. Please try again tomorrow.",
        "too-many-requests" => "The address service is busy with requests from your connection. Please wait a minute and try again.",
        "no-public-ip" => "The address service does not know the public IP of this machine yet. Keep the tunnel for a few minutes and try again.",
        "invalid-mode" => "The address service does not know this mode.",
        "too-many-checks" => "The address service checked this connection a moment ago. Please wait a minute and check again.",
        "unauthorized" => "The address service does not know this installation any more: its key was refused.",
        "account-required" => "The Mattiverse Cloud needs your Mattiverse account for this. Sign in with it in Settings, Address.",
        "account" => "Sign in with your Mattiverse account first: it holds your free addresses.",
        "address-limit" => "Your Mattiverse account holds as many addresses as it may. Give one back in the account first.",
        "claimed" => "This address belongs to another Mattiverse account.",
        "assigned-elsewhere" => "This address is used by another MatOS of your account. Move it in your account first.",
        "unknown-address" => "Your Mattiverse account has no such address.",
        "dyndns-only" => "This address is for a router or a script; a MatOS cannot use it.",
        "too-many-links" => "Too many sign-ins wait from your connection. Wait a few minutes and try again.",
        "denied" => "The sign-in was refused in the Mattiverse Cloud.",
        "expired" => "The code ran out. Start the sign-in again.",
        null => UnreachableMessage,
        _ => $"The address service refused it ({code}).",
    };

    [GeneratedRegex("^[a-z0-9]([a-z0-9-]{1,30})[a-z0-9]$")]
    private static partial Regex NamePattern();
}
