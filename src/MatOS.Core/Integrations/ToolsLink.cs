using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Entities;

namespace MatOS.Core.Integrations;

/// <summary>
/// MatOS as the consumer of <c>ai.tools</c> (MatDesign docs/PLATFORM.md "ai.tools", docs/ARCHITECTURE.md "MCP"): when an app that provides it is installed (MatAi), the
/// broker binds MatOS itself, with its own MCP endpoint (<see cref="Path"/> on the shared network). The provider keeps the endpoint as an MCP server for its agents and
/// answers a key; MatOS keeps only its SHA-256 (<see cref="SystemConfig.AiTools"/>) and the MCP endpoint takes the key as a caller with the rights of an administrator
/// (<see cref="AuthenticateAsync"/>). One provider at a time: the first one keeps it while it is installed.
/// </summary>
public sealed class ToolsLink
{
    /// <summary>The id MatOS has as a consumer (the credential is called so at the provider).</summary>
    public const string ConsumerId = "matos";

    /// <summary>The path of MatOS's MCP endpoint (MatOS.Web McpEndpoint.Path).</summary>
    public const string Path = "/mcp";

    /// <summary>The variable of the key in the provider's answer (a key capability: <c>MAT_AI_TOOLS_KEY</c>).</summary>
    public const string KeyVariable = "MAT_AI_TOOLS_KEY";

    private readonly PlatformClient _platform;
    private readonly AppAddresses _addresses;
    private readonly DockerService _docker;
    private readonly SystemConfigService _config;
    private readonly ProxyPublisher _proxy;

    public ToolsLink(PlatformClient platform, AppAddresses addresses, DockerService docker, SystemConfigService config, ProxyPublisher proxy)
    {
        _platform = platform;
        _addresses = addresses;
        _docker = docker;
        _config = config;
        _proxy = proxy;
    }

    /// <summary>True when the definition of an app offers <c>ai.tools</c> in a version MatOS speaks.</summary>
    public static bool Offers(PlatformDefinition? definition)
        => definition?.Provides?.Any(p => p.Capability == Capabilities.AiTools && p.Version >= 1) == true;

    /// <summary>
    /// After an app was installed or updated (its definition known): binds MatOS to it when it provides <c>ai.tools</c> and MatOS has no other provider, keeps the
    /// binding up to date, and drops it when the app no longer provides it.
    /// </summary>
    public async Task SyncAsync(InstalledApp provider, PlatformDefinition definition, IReadOnlyCollection<long> installed, Action<string> log, CancellationToken ct)
    {
        var stored = (await _config.GetAsync(ct)).AiTools;
        if (!Offers(definition))
        {
            if (stored?.ProviderAppId == provider.Id)
            {
                await _platform.UnbindAsync(provider, Capabilities.AiTools, ConsumerId, ct);
                await StoreAsync(null, ct);
                log($"{provider.Name} no longer offers ai.tools: MatOS's tools are no longer connected to it.");
            }

            return;
        }

        if (stored is not null && stored.ProviderAppId != provider.Id && installed.Contains(stored.ProviderAppId))
        {
            return;
        }

        var body = await BodyAsync(provider, renew: stored?.ProviderAppId != provider.Id, ct);
        if (body is null)
        {
            log($"Warning: {provider.Name} cannot reach MatOS's MCP endpoint from where it runs: MatOS's tools are not connected to it.");
            return;
        }

        var answer = await _platform.BindAsync(provider, Capabilities.AiTools, ConsumerId, body, ct);
        var key = answer.Ok ? KeyOf(answer.Variables) : null;
        if (answer.Ok && key is null && (stored is null || stored.ProviderAppId != provider.Id || stored.KeyHash.Length == 0))
        {
            // The provider keeps a key MatOS does not know (any more): a new one.
            answer = await _platform.BindAsync(provider, Capabilities.AiTools, ConsumerId, (await BodyAsync(provider, renew: true, ct))!, ct);
            key = answer.Ok ? KeyOf(answer.Variables) : null;
        }

        if (!answer.Ok)
        {
            log($"Warning: {provider.Name} did not bind MatOS's tools (ai.tools): {answer.Error}.");
            return;
        }

        if (key is not null)
        {
            await StoreAsync(new ToolsBinding { ProviderAppId = provider.Id, ProviderSlug = provider.Slug, ProviderName = provider.Name, KeyHash = Hash(key), Since = DateTime.UtcNow }, ct);
            log($"MatOS's tools are connected to {provider.Name} (ai.tools): an administrator of {provider.Name} grants them to its agents.");
        }
    }

    /// <summary>Before an app is removed: when it is MatOS's provider of <c>ai.tools</c>, the binding goes (at the app, while it still answers) and the key with it.</summary>
    public async Task ForgetAsync(InstalledApp provider, Action<string> log, CancellationToken ct)
    {
        if ((await _config.GetAsync(ct)).AiTools?.ProviderAppId != provider.Id)
        {
            return;
        }

        await _platform.UnbindAsync(provider, Capabilities.AiTools, ConsumerId, ct);
        await StoreAsync(null, ct);
        log($"MatOS's tools are no longer connected to {provider.Name}.");
    }

    /// <summary>The binding whose key this is, or null (fixed time against the stored SHA-256).</summary>
    public async Task<ToolsBinding?> AuthenticateAsync(string? secret, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(secret) || (await _config.GetAsync(ct)).AiTools is not { KeyHash.Length: > 0 } binding)
        {
            return null;
        }

        return Matches(binding.KeyHash, secret) ? binding : null;
    }

    /// <summary>Whether <paramref name="secret"/> is the key whose SHA-256 is <paramref name="hash"/> (lowercase hex), in fixed time.</summary>
    public static bool Matches(string hash, string secret)
        => CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(hash), Encoding.ASCII.GetBytes(Hash(secret.Trim())));

    public static string Hash(string secret) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    /// <summary>The key in a provider's answer: a string when it was made now, else null (<c>{"isSet": true}</c>).</summary>
    public static string? KeyOf(IReadOnlyDictionary<string, JsonElement> variables)
        => variables.TryGetValue(KeyVariable, out var key) && key.ValueKind == JsonValueKind.String && key.GetString() is { Length: > 0 } value ? value : null;

    /// <summary>MatOS's endpoint as the provider reaches it: on the shared network, or for a provider on another node through MatOS's public address; null when it cannot.</summary>
    public static string? EndpointBase(string? selfContainer, int port, bool providerOnNode, string? selfPublicUrl)
        => providerOnNode
            ? selfPublicUrl?.TrimEnd('/')
            : string.IsNullOrEmpty(selfContainer) ? null : $"http://{selfContainer}:{port}";

    private async Task<object?> BodyAsync(InstalledApp provider, bool renew, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        var publicUrl = !string.IsNullOrWhiteSpace(config.BaseDomain) && await _proxy.IsActiveAsync(ct) ? ProxyPublisher.UrlFor(ProxyPublisher.SelfHost(config.BaseDomain)) : null;
        var internalUrl = EndpointBase(await _docker.GetSelfContainerNameAsync(ct), ProxyPublisher.SelfPort(), provider.NodeAddress is { Length: > 0 }, publicUrl);
        if (internalUrl is null)
        {
            return null;
        }

        return new
        {
            version = 1,
            managedBy = Owner.Name,
            consumer = new { id = ConsumerId, name = config.InstanceName, url = publicUrl, internalUrl },
            provider = new { id = provider.Slug, name = provider.Name, url = await _addresses.PublicUrlAsync(provider, ct), internalUrl = _addresses.InternalUrl(provider) },
            @params = new Dictionary<string, string> { ["path"] = Path },
            renew,
        };
    }

    private Task StoreAsync(ToolsBinding? binding, CancellationToken ct) => _config.UpdateAsync(c => c.AiTools = binding, ct);
}

/// <summary>MatOS's binding of <c>ai.tools</c> (<see cref="ToolsLink"/>): the provider and the SHA-256 of the key it made; never the key.</summary>
public sealed class ToolsBinding
{
    public long ProviderAppId { get; set; }

    public string ProviderSlug { get; set; } = string.Empty;

    public string ProviderName { get; set; } = string.Empty;

    /// <summary>The SHA-256 of the key, lowercase hex.</summary>
    public string KeyHash { get; set; } = string.Empty;

    public DateTime Since { get; set; }
}
