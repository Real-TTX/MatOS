using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;

namespace MatOS.Core.Apps;

/// <summary>
/// The addresses of an installed app: where a browser opens it (the route of the reverse proxy when there is one, else this host and the app's port) and where
/// the other apps reach it on the shared Docker network (its container and port). Used by the bindings and the sign-in.
/// </summary>
public sealed class AppAddresses
{
    private readonly SystemConfigService _config;
    private readonly ProxyPublisher _proxy;
    private readonly ComposeFiles _files;

    public AppAddresses(SystemConfigService config, ProxyPublisher proxy, ComposeFiles files)
    {
        _config = config;
        _proxy = proxy;
        _files = files;
    }

    /// <summary>The address the browser opens: the route of the reverse proxy when there is one, else this host and the app's port.</summary>
    public async Task<string?> PublicUrlAsync(InstalledApp app, CancellationToken ct)
        => (await AddressesAsync(app, ct)).FirstOrDefault();

    /// <summary>
    /// Every address the browser may use for the app: the route under the domain (when a proxy and a domain are set up), else this host with the app's port,
    /// which the proxy serves when there is one (a port route) and the app itself when there is none.
    /// </summary>
    public async Task<IReadOnlyList<string>> AddressesAsync(InstalledApp app, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        return For(app, config.BaseDomain, await _proxy.IsActiveAsync(ct), string.IsNullOrWhiteSpace(config.PublicHost) ? config.LocalName : config.PublicHost);
    }

    /// <summary>
    /// The addresses of <see cref="AddressesAsync"/> from the settings: under a domain (<paramref name="proxyActive"/>: a base domain and a Matcad that answers) the
    /// route <c>slug.domain</c>, and the app publishes no port of its own. Matcad itself has its route there too (<see cref="ProxyPublisher.HasOwnRoute"/>: its own
    /// Caddy serves it, so it opens where MatOS is reached only by the domain, as through the tunnel of a free address) and keeps its port beside it, the way in
    /// when its routes are broken. Without a domain: this host (the address of the settings, else the name of this machine
    /// for itself, <see cref="SystemConfig.LocalName"/>) and the app's port.
    /// </summary>
    public static IReadOnlyList<string> For(InstalledApp app, string? baseDomain, bool proxyActive, string? publicHost)
    {
        var result = new List<string>();
        var domain = proxyActive && !string.IsNullOrWhiteSpace(baseDomain);
        var routed = domain && (app.Role != AppRoles.Proxy || ProxyPublisher.HasOwnRoute(app));
        if (routed)
        {
            result.Add(ProxyPublisher.UrlFor(ProxyPublisher.HostFor(app.Slug, baseDomain!)));
        }

        if (app.HostPort is { } port && (!routed || app.Role == AppRoles.Proxy))
        {
            // An app on another node is served on this machine by the proxy's port route when there is a proxy, else only at the node itself.
            var host = app.NodeAddress is { Length: > 0 } node && (app.Role == AppRoles.Proxy || !proxyActive)
                ? node
                : string.IsNullOrWhiteSpace(publicHost) ? SystemConfig.Localhost : publicHost.Trim();
            result.Add(HttpUrl(host, port));
        }

        return result;
    }

    /// <summary>
    /// The app works only over HTTPS (<see cref="CatalogUi.Https"/>) and MatOS would serve it over plain HTTP: no domain behind the reverse proxy (an app is then reached at
    /// this machine and its port), or a development domain <c>*.localhost</c> (<see cref="ProxyPublisher.UrlFor"/>).
    /// </summary>
    public static bool HttpsMissing(CatalogApp? catalog, string? baseDomain, bool proxyActive)
        => catalog?.Ui?.Https == true
            && !(proxyActive && !string.IsNullOrWhiteSpace(baseDomain) && ProxyPublisher.UrlFor(ProxyPublisher.HostFor(catalog.Id, baseDomain)).StartsWith("https://", StringComparison.Ordinal));

    /// <summary><see cref="HttpsMissing(CatalogApp?, string?, bool)"/> from the settings now.</summary>
    public async Task<bool> HttpsMissingAsync(CatalogApp? catalog, CancellationToken ct)
        => catalog?.Ui?.Https == true && HttpsMissing(catalog, (await _config.GetAsync(ct)).BaseDomain, await _proxy.IsActiveAsync(ct));

    /// <summary>
    /// The host a browser opens an app at when it has no route: the address of the settings, else the name the browser opened MatOS at
    /// (<paramref name="requestHost"/>). An app with the one sign-in (<paramref name="signIn"/>: the address of MatIdentity) goes to the name of this machine the
    /// sign-in has when the browser came by another one that only this machine knows: MatIdentity knows the app at that name alone, and the browser takes
    /// <c>localhost</c> and <c>127.0.0.1</c> for two sites.
    /// </summary>
    public static string OpenHost(string? publicHost, string requestHost, string? signIn)
        => !string.IsNullOrWhiteSpace(publicHost) ? publicHost.Trim()
            : Uri.TryCreate(signIn, UriKind.Absolute, out var there) && IsThisMachine(there.Host) && IsThisMachine(requestHost) ? there.Host
            : requestHost;

    /// <summary>A name of this machine that only this machine knows (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>).</summary>
    public static bool IsThisMachine(string? host)
        => host is not null && (host.Equals(SystemConfig.Localhost, StringComparison.OrdinalIgnoreCase) || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || host.StartsWith("127.", StringComparison.Ordinal) || host.Trim('[', ']') is "::1");

    private static string HttpUrl(string host, int port) => $"http://{(host.Contains(':') && !host.StartsWith('[') ? $"[{host}]" : host)}:{port}";

    /// <summary>
    /// The public address only when it is a real one: a route under the domain, or this host by the address the settings name. Without either the
    /// address would be <c>localhost</c> or <c>127.0.0.1</c>, which is wrong for every other device, so an app is not told it (it keeps its own setting).
    /// </summary>
    public async Task<string?> KnownPublicUrlAsync(InstalledApp app, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        var hasRoute = !string.IsNullOrWhiteSpace(config.BaseDomain) && await _proxy.IsActiveAsync(ct);
        return hasRoute || !string.IsNullOrWhiteSpace(config.PublicHost) || app.NodeAddress is { Length: > 0 } ? await PublicUrlAsync(app, ct) : null;
    }

    /// <summary>
    /// Where the other apps reach the app: on the shared network <c>http://&lt;container&gt;:&lt;port&gt;</c>; an app on another node at that node's address and
    /// its published port (docs/ARCHITECTURE.md "Nodes"); null without a web service.
    /// </summary>
    public string? InternalUrl(InstalledApp app) => InternalUrlOf(app, _files.UiHost(app));

    /// <summary>The common start of the names of the app's containers (<c>matos-matsmtp-</c>): a value that names one is an address on the shared network.</summary>
    public string ContainerPrefix(InstalledApp app) => _files.ContainerName(app.Slug, string.Empty);

    /// <summary><see cref="InternalUrl"/> with the container name of the app's web service given.</summary>
    public static string? InternalUrlOf(InstalledApp app, string uiHost)
        => app.UiService is null || app.UiPort is null
            ? null
            : app.NodeAddress is { Length: > 0 } node
                ? app.HostPort is { } port ? HttpUrl(node, port) : null
                : $"http://{uiHost}:{app.UiPort}";
}
