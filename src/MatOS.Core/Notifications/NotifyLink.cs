using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;

namespace MatOS.Core.Notifications;

/// <summary>
/// MatOS as the provider of <c>notify</c> (MatDesign docs/PLATFORM.md "notify", docs/ARCHITECTURE.md "Notifications"): like <c>shell.embed</c> MatOS gives it
/// itself, no app does. An app that consumes it gets <c>MATOS_NOTIFY_URL</c> (MatOS on the shared network, <c>/api/notify</c>) and <c>MATOS_NOTIFY_TOKEN</c>
/// (<see cref="NotifyTokens"/>). The broker marks the binding on the app (<see cref="InstalledApp.NotifySince"/>) and asks this class for the variables.
/// </summary>
public sealed class NotifyLink
{
    /// <summary>The path an app posts its notifications to.</summary>
    public const string Path = "/api/notify";

    private readonly NotifyTokens _tokens;
    private readonly DockerService _docker;
    private readonly SystemConfigService _config;
    private readonly ProxyPublisher _proxy;

    public NotifyLink(NotifyTokens tokens, DockerService docker, SystemConfigService config, ProxyPublisher proxy)
    {
        _tokens = tokens;
        _docker = docker;
        _config = config;
        _proxy = proxy;
    }

    /// <summary>The variables of an app bound to <c>notify</c>; empty when it is not, or when MatOS cannot be reached from where the app runs.</summary>
    public async Task<Dictionary<string, string>> VariablesAsync(InstalledApp app, CancellationToken ct)
    {
        var variables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (await _tokens.TokenOfAsync(app, ct) is not { } token)
        {
            return variables;
        }

        var url = app.NodeAddress is { Length: > 0 } ? await PublicUrlAsync(ct) : InternalUrl(await _docker.GetSelfContainerNameAsync(ct), ProxyPublisher.SelfPort());
        if (url is null)
        {
            return variables;
        }

        variables[ManagedVariables.NotifyUrl] = url;
        variables[ManagedVariables.NotifyToken] = token;
        return variables;
    }

    /// <summary>MatOS on the shared network: <c>http://&lt;container&gt;:&lt;port&gt;/api/notify</c>; null outside Docker.</summary>
    public static string? InternalUrl(string? selfContainer, int port)
        => string.IsNullOrEmpty(selfContainer) ? null : $"http://{selfContainer}:{port}{Path}";

    /// <summary>An app on another node reaches MatOS only by its public address (behind the proxy); null without one.</summary>
    private async Task<string?> PublicUrlAsync(CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        return !string.IsNullOrWhiteSpace(config.BaseDomain) && await _proxy.IsActiveAsync(ct)
            ? ProxyPublisher.UrlFor(ProxyPublisher.SelfHost(config.BaseDomain)) + Path
            : null;
    }

    /// <summary>
    /// Whether the app has to be marked as bound or no longer bound (<paramref name="wanted"/>: it consumes <c>notify</c>); true when the mark changed, so the
    /// app is deployed again with or without the variables. The time is kept to the second (the token is made from it).
    /// </summary>
    public static bool Mark(InstalledApp app, bool wanted, DateTime now)
    {
        if (wanted == (app.NotifySince is not null))
        {
            return false;
        }

        app.NotifySince = wanted ? new DateTime(now.Ticks - now.Ticks % TimeSpan.TicksPerSecond, DateTimeKind.Utc) : null;
        return true;
    }
}
