using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Integrations;

/// <summary>
/// Gives apps a domain: with Matcad and a base domain every app gets <c>&lt;slug&gt;.&lt;base domain&gt;</c> and so does MatOS itself. With a
/// DNS account, Matcad also gets it as a DNS provider, so the certificates are issued through the DNS challenge (no open port 80 needed).
/// Without Matcad or a base domain nothing happens and the apps stay reachable on their host port.
/// </summary>
public sealed class ProxyPublisher
{
    public const string ProviderName = "MatOS DNS";

    private readonly MatOSDbContext _db;
    private readonly SystemConfigService _config;
    private readonly MatcadClient _matcad;
    private readonly DockerService _docker;
    private readonly ComposeFiles _files;
    private readonly AppManifests _manifests;
    private readonly HostedCertificates _certificates;
    private readonly ILogger<ProxyPublisher> _logger;

    public ProxyPublisher(
        MatOSDbContext db,
        SystemConfigService config,
        MatcadClient matcad,
        DockerService docker,
        ComposeFiles files,
        AppManifests manifests,
        HostedCertificates certificates,
        ILogger<ProxyPublisher> logger)
    {
        _manifests = manifests;
        _certificates = certificates;
        _db = db;
        _config = config;
        _matcad = matcad;
        _docker = docker;
        _files = files;
        _logger = logger;
    }

    /// <summary>The first label of MatOS's own host below the base domain (<c>matos.&lt;domain&gt;</c>).</summary>
    public const string SelfSlug = "matos";

    /// <summary>The host name of an app below the base domain.</summary>
    public static string HostFor(string slug, string baseDomain) => $"{slug}.{baseDomain.Trim().Trim('.')}";

    /// <summary>
    /// True for Matcad itself: its own UI gets a route <c>matcad.&lt;domain&gt;</c> from its own Caddy (<see cref="PublishAllAsync"/>), beside its port. Another proxy of
    /// the store (role proxy too) gets none: MatOS does not route through it.
    /// </summary>
    public static bool HasOwnRoute(InstalledApp app) => app.Role == AppRoles.Proxy && app.CatalogId == EngineIds.Matcad && app.UiService is not null && app.UiPort is not null;

    /// <summary>
    /// MatOS's own host below the base domain. Mattiverse was <c>mattiverse.&lt;domain&gt;</c> (<see cref="FormerSelfHost"/>): that route carries the
    /// mark of Mattiverse, which is MatOS's own (<see cref="Owner"/>), so the next publication removes it like any route MatOS does not want any more.
    /// </summary>
    public static string SelfHost(string baseDomain) => HostFor(SelfSlug, baseDomain);

    /// <summary>
    /// The wildcard route (one certificate for <c>*.domain</c> through the DNS challenge) is wanted: there is a DNS provider in Matcad
    /// (<paramref name="providerId"/>) and the person did not choose a certificate for each app (<see cref="SystemConfig.Certificates"/>).
    /// </summary>
    public static bool WantsWildcard(SystemConfig config, long? providerId)
        => providerId is not null && config.Certificates != Setup.CertificateMode.PerApp;

    /// <summary>The host of Mattiverse below the base domain (the name before 2026-11).</summary>
    public static string FormerSelfHost(string baseDomain) => HostFor(Mattiverse.Name, baseDomain);

    /// <summary>The public URL of a host; plain http for development domains (<c>*.localhost</c>) that cannot get a certificate.</summary>
    public static string UrlFor(string host)
        => host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ? $"http://{host}" : $"https://{host}";

    /// <summary>Is there a proxy MatOS can create routes on, and a base domain to use?</summary>
    public async Task<bool> IsActiveAsync(CancellationToken ct = default)
    {
        var config = await _config.GetAsync(ct);
        return !string.IsNullOrWhiteSpace(config.BaseDomain) && await _matcad.IsAvailableAsync(ct);
    }

    /// <summary>
    /// True when the installed Matcad provides `web.route` (contract 2): the routes of the apps are then bindings the broker makes (`BindingBroker`), and this class
    /// only sets Matcad up (the base domain, the DNS account, the wildcard route, MatOS's own route). An older Matcad gets the routes the old way.
    /// </summary>
    public async Task<bool> RoutesAreBindingsAsync(CancellationToken ct = default)
    {
        // Matcad by its catalog id, not by the role: another proxy of the store (Nginx Proxy Manager, role proxy too) is no provider of web.route.
        var matcad = await _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.CatalogId == EngineIds.Matcad && a.Lifecycle == AppLifecycle.Installed, ct);
        return matcad is not null && (await _manifests.GetAsync(matcad, ct: ct))?.Provides?.Any(c => c.Capability == Capabilities.WebRoute) == true;
    }

    /// <summary>Creates (or updates) the route of one app the old way (an older Matcad) and stores its public URL. Returns the URL, or <c>null</c> when nothing was published.</summary>
    public async Task<string?> PublishAsync(InstalledApp app, Action<string> log, CancellationToken ct = default)
    {
        if (app.UiService is null || app.UiPort is null || !await IsActiveAsync(ct))
        {
            return null;
        }

        var config = await _config.GetAsync(ct);
        var host = HostFor(app.Slug, config.BaseDomain!);
        var upstream = AppAddresses.InternalUrlOf(app, _files.UiHost(app)) ?? $"http://{_files.UiHost(app)}:{app.UiPort}";
        try
        {
            LogApplyError(await _matcad.UpsertRouteAsync(host, upstream, app.Name, ct), host, log);
        }
        catch (InvalidOperationException ex)
        {
            log($"Could not publish {app.Name} on {host}: {ex.Message}");
            _logger.LogWarning(ex, "Publishing {Slug} failed.", app.Slug);
            return null;
        }

        var url = UrlFor(host);
        log($"Published {app.Name} at {url}");
        _logger.LogInformation("Wrote the route {Host} of {App} to Matcad", host, app.Slug);
        var tracked = await _db.InstalledApps.FirstOrDefaultAsync(a => a.Id == app.Id, ct);
        if (tracked is not null)
        {
            tracked.PublicUrl = url;
            await _db.SaveChangesAsync(ct);
        }

        app.PublicUrl = url;
        return url;
    }

    public async Task UnpublishAsync(InstalledApp app, Action<string> log, CancellationToken ct = default)
    {
        var config = await _config.GetAsync(ct);
        if (string.IsNullOrWhiteSpace(config.BaseDomain) || string.IsNullOrEmpty(app.PublicUrl) || !await _matcad.IsAvailableAsync(ct))
        {
            return;
        }

        try
        {
            await _matcad.DeleteRouteAsync(HostFor(app.Slug, config.BaseDomain), ct);
            log($"Removed the route of {app.Name}.");
            _logger.LogInformation("Removed the route of {App} from Matcad", app.Slug);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The route of {App} could not be removed from Matcad", app.Slug);
            log($"Could not remove the route of {app.Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// Brings Matcad in line with the settings: base domain, the DNS account for the certificates (with the wildcard route that uses it), and a
    /// route for MatOS and every installed app. Routes that MatOS made earlier and no longer wants (an old domain, a removed DNS
    /// account) are removed. Used after the proxy was installed or the domain or the DNS account changed.
    /// </summary>
    public async Task PublishAllAsync(Action<string> log, CancellationToken ct = default)
    {
        if (!await IsActiveAsync(ct))
        {
            // No domain (any more) but a Matcad: the routes MatOS made for a domain go (its own; the routes of the apps are bindings, the broker removes them too).
            if (await _matcad.IsAvailableAsync(ct))
            {
                try
                {
                    foreach (var host in await _matcad.RemoveManagedExceptAsync(new HashSet<string>(), ct))
                    {
                        log($"Removed the route {host}: there is no domain any more.");
                        _logger.LogInformation("Removed the route {Host} from Matcad: there is no domain any more", host);
                    }
                }
                catch (InvalidOperationException ex)
                {
                    _logger.LogWarning(ex, "The routes of MatOS could not be cleaned up in Matcad");
                    log($"Could not clean up in Matcad: {ex.Message}");
                }
            }

            await SetOwnUrlAsync(null, ct);
            log("No reverse proxy with a base domain: nothing to publish.");
            return;
        }

        var config = await _config.GetAsync(ct);
        var baseDomain = config.BaseDomain!.Trim().Trim('.').ToLowerInvariant();
        await ConfigureAsync(config, baseDomain, log, ct);
        var providerId = await EnsureProviderAsync(config, log, ct);

        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // One certificate for all apps unless the person chose one each (the first start, SystemConfig.Certificates): then an earlier wildcard route is not
        // wanted any more, and the cleanup below removes it.
        if (WantsWildcard(config, providerId) && await PublishWildcardAsync(baseDomain, providerId!.Value, log, ct))
        {
            wanted.Add("*." + baseDomain);
        }

        if (await PublishSelfAsync(baseDomain, log, ct))
        {
            wanted.Add(SelfHost(baseDomain));
        }

        if (await PublishMatcadAsync(baseDomain, log, ct) is { } matcadHost)
        {
            wanted.Add(matcadHost);
        }

        var apps = await _db.InstalledApps.AsNoTracking()
            .Where(a => a.Lifecycle == AppLifecycle.Installed && a.UiService != null && a.Role != AppRoles.Proxy)
            .ToListAsync(ct);
        // The routes of the apps: bindings of web.route (the broker makes them after this, in the same job); the old way only for an older Matcad.
        var asBindings = await RoutesAreBindingsAsync(ct);
        foreach (var app in apps)
        {
            wanted.Add(HostFor(app.Slug, baseDomain));
            if (!asBindings)
            {
                await PublishAsync(app, log, ct);
            }
        }

        // The routes Mattiverse made the old way carry its mark, and Matcad turns a route into a binding only for the same mark: they get MatOS's first.
        if (asBindings)
        {
            try
            {
                var hosts = apps.Select(a => HostFor(a.Slug, baseDomain)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var host in await _matcad.RemarkLegacyRoutesAsync(hosts, ct))
                {
                    log($"The route {host} that Mattiverse made is MatOS's now.");
                    _logger.LogInformation("Took over the route {Host} that Mattiverse made", host);
                }
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogWarning(ex, "The routes of Mattiverse in Matcad could not be taken over");
                log($"Warning: the routes of Mattiverse in Matcad could not be taken over: {ex.Message}");
            }
        }

        try
        {
            foreach (var host in await _matcad.RemoveManagedExceptAsync(wanted, ct))
            {
                log($"Removed the route {host}, which MatOS does not need any more.");
                _logger.LogInformation("Removed the route {Host} from Matcad: MatOS does not need it any more", host);
            }

            // Matcad refuses to drop a provider that a route still uses: the wildcard route went first.
            if (providerId is null && await _matcad.DeleteProviderAsync(ProviderName, Mattiverse.ProviderName, ct))
            {
                log("Removed the DNS account from Matcad.");
                _logger.LogInformation("Removed the DNS account from Matcad");
            }
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The routes of MatOS could not be cleaned up in Matcad");
            log($"Could not clean up in Matcad: {ex.Message}");
        }
    }

    /// <summary>
    /// Matcad's settings: the base domain, its own setup wizard marked done, and the waits of the DNS challenge the provider of the account needs (Netcup publishes
    /// a record only after 10 to 20 minutes; Caddy checks for two by default, <see cref="DnsProviders.PropagationChange"/>). The free address uses the DNS challenge
    /// of MatOS Services, which answers at once. Caddy refusing the settings is a warning: Matcad stored them, and the routes below say more.
    /// </summary>
    private async Task ConfigureAsync(SystemConfig config, string baseDomain, Action<string> log, CancellationToken ct)
    {
        var dnsProvider = config.UsesHostedAddress ? null : DnsProviders.Find(config.Dns.Provider);
        var change = await _matcad.ConfigureAsync(baseDomain, dnsProvider, ct);
        if (change.Propagation is { } propagation)
        {
            log(propagation.IsDefault
                ? "Matcad checks the DNS challenge of the certificates at once again (Caddy's default)."
                : $"Matcad waits {propagation.DelaySeconds / 60} minutes before it checks the DNS challenge of a certificate and then checks for up to {propagation.TimeoutSeconds / 60} minutes: {dnsProvider!.Name} publishes a record only after a while.");
            _logger.LogInformation("Set Matcad's waits of the DNS challenge to {Delay} s and {Timeout} s", propagation.DelaySeconds, propagation.TimeoutSeconds);
        }

        if (change.ApplyError is { } error)
        {
            log($"Warning: Matcad stored its settings, but its Caddy did not take them: {error}");
        }
    }

    /// <summary>A route Matcad stored but its Caddy refused (<see cref="MatcadClient.ApplyErrorOf"/>): said in the log of the job.</summary>
    private static void LogApplyError(string? error, string host, Action<string> log)
    {
        if (error is not null)
        {
            log($"Warning: Matcad stored the route {host}, but its Caddy did not take the configuration: {error}");
        }
    }

    /// <summary>
    /// Gives Matcad the DNS account (for certificates through the DNS challenge). Returns the id of the provider, or <c>null</c> when there is
    /// no (complete) DNS account. The free address of the address service has the DNS challenge of MatOS Services (<see cref="EnsureHostedProviderAsync"/>).
    /// </summary>
    private async Task<long?> EnsureProviderAsync(SystemConfig config, Action<string> log, CancellationToken ct)
    {
        if (config.UsesHostedAddress)
        {
            return await EnsureHostedProviderAsync(config, log, ct);
        }

        try
        {
            if (DnsProviders.Find(config.Dns.Provider) is not { } provider)
            {
                return null;
            }

            var credentials = await _config.GetDnsCredentialsAsync(ct);
            if (provider.Fields.Any(f => string.IsNullOrEmpty(credentials.GetValueOrDefault(f.Key))))
            {
                log("The DNS account is incomplete: Matcad uses the HTTP challenge for the certificates.");
                return null;
            }

            var id = await _matcad.UpsertProviderAsync(ProviderName, provider.MatcadType, DnsProviders.ToMatcad(provider, credentials), Mattiverse.ProviderName, ct);
            log($"Matcad uses your {provider.Name} account for the certificates.");
            _logger.LogInformation("Gave Matcad the DNS account ({Provider}) for the certificates", provider.Name);
            return id;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Matcad did not take the DNS account");
            log($"Could not give Matcad the DNS account: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// The free address: one certificate for <c>*.&lt;name&gt;.my.mattiverse.de</c> through the DNS challenge of MatOS Services (docs/ARCHITECTURE.md "The free
    /// address"; Matcad's type <see cref="HostedCertificates.MatcadType"/> with a credential that may set only that name's challenge). When Matcad's Caddy has no
    /// such module yet, or the service gives no credential (an older service, not reachable), <c>null</c>: Caddy gets a certificate for every address itself
    /// through the HTTP or TLS challenge (in tunnel mode through the tunnel), as before.
    /// </summary>
    private async Task<long?> EnsureHostedProviderAsync(SystemConfig config, Action<string> log, CancellationToken ct)
    {
        try
        {
            if (!await _matcad.HasProviderTypeAsync(HostedCertificates.MatcadType, ct))
            {
                log($"Matcad cannot take the DNS challenge of MatOS Services yet (an update of Matcad brings it): Caddy gets a certificate for every address of {config.BaseDomain}.");
                return null;
            }

            if (await _certificates.CredentialsAsync(log, ct) is not { } credentials)
            {
                log($"Caddy gets a certificate for every address of {config.BaseDomain} for now.");
                return null;
            }

            var id = await _matcad.UpsertProviderAsync(ProviderName, HostedCertificates.MatcadType, credentials, Mattiverse.ProviderName, ct);
            log($"The certificate of {config.BaseDomain} comes through the DNS challenge of MatOS Services.");
            _logger.LogInformation("Gave Matcad the DNS challenge of MatOS Services for {Domain}", config.BaseDomain);
            return id;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "Matcad did not take the DNS challenge of MatOS Services");
            log($"Could not give Matcad the DNS challenge of MatOS Services: {ex.Message}");
            return null;
        }
    }

    /// <summary>The wildcard route that makes Matcad issue one certificate for <c>*.&lt;domain&gt;</c> through the DNS challenge.</summary>
    private async Task<bool> PublishWildcardAsync(string baseDomain, long providerId, Action<string> log, CancellationToken ct)
    {
        try
        {
            var target = UrlFor(SelfHost(baseDomain));
            LogApplyError(await _matcad.UpsertWildcardRouteAsync(baseDomain, providerId, target, "MatOS wildcard", ct), "*." + baseDomain, log);
            log($"One wildcard certificate for *.{baseDomain} (DNS challenge); other names on it lead to {target}.");
            _logger.LogInformation("Wrote the wildcard route *.{Domain} to Matcad", baseDomain);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The wildcard route *.{Domain} could not be written to Matcad", baseDomain);
            log($"Could not create the wildcard route: {ex.Message}");
            return false;
        }
    }

    private async Task<bool> PublishSelfAsync(string baseDomain, Action<string> log, CancellationToken ct)
    {
        var self = await _docker.GetSelfContainerNameAsync(ct);
        if (self is null)
        {
            return false;
        }

        var host = SelfHost(baseDomain);
        try
        {
            LogApplyError(await _matcad.UpsertRouteAsync(host, $"http://{self}:{SelfPort()}", "MatOS", ct), host, log);
            log($"Published MatOS at {UrlFor(host)}");
            _logger.LogInformation("Wrote the route {Host} of MatOS to Matcad", host);
            return true;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The route {Host} of MatOS could not be written to Matcad", host);
            log($"Could not publish MatOS: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Matcad's own UI under the domain (<c>matcad.&lt;domain&gt;</c>, its own Caddy to its container), so it opens wherever MatOS is reached by the domain: through
    /// the tunnel of a free address its port is not reachable at all. Its port stays (<see cref="AppAddresses.For"/>). Returns the host, or <c>null</c> when
    /// there is no Matcad of the catalog or Matcad refused the route; the address of the app follows (<see cref="InstalledApp.PublicUrl"/>).
    /// </summary>
    private async Task<string?> PublishMatcadAsync(string baseDomain, Action<string> log, CancellationToken ct)
    {
        var app = await _db.InstalledApps.FirstOrDefaultAsync(a => a.CatalogId == EngineIds.Matcad && a.Lifecycle == AppLifecycle.Installed, ct);
        if (app is null || !HasOwnRoute(app))
        {
            return null;
        }

        var host = HostFor(app.Slug, baseDomain);
        var upstream = AppAddresses.InternalUrlOf(app, _files.UiHost(app)) ?? $"http://{_files.UiHost(app)}:{app.UiPort}";
        try
        {
            LogApplyError(await _matcad.UpsertRouteAsync(host, upstream, app.Name, ct), host, log);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The route {Host} of Matcad's own page could not be written", host);
            log($"Could not publish {app.Name} on {host}: {ex.Message}");
            await SetOwnUrlAsync(null, ct);
            return null;
        }

        await SetOwnUrlAsync(UrlFor(host), ct);
        log($"Published {app.Name} at {UrlFor(host)}");
        _logger.LogInformation("Wrote the route {Host} of Matcad's own page", host);
        return host;
    }

    /// <summary>The address Matcad opens at (<see cref="InstalledApp.PublicUrl"/>): its own route, or none (then its port).</summary>
    private async Task SetOwnUrlAsync(string? url, CancellationToken ct)
    {
        var app = await _db.InstalledApps.FirstOrDefaultAsync(a => a.CatalogId == EngineIds.Matcad && a.Lifecycle == AppLifecycle.Installed, ct);
        if (app is not null && app.PublicUrl != url)
        {
            app.PublicUrl = url;
            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The port MatOS listens on inside its container (from <c>ASPNETCORE_URLS</c>, default 8030).</summary>
    public static int SelfPort()
    {
        var urls = Environment.GetEnvironmentVariable("ASPNETCORE_URLS");
        var match = System.Text.RegularExpressions.Regex.Match(urls ?? string.Empty, @":(\d+)");
        return match.Success ? int.Parse(match.Groups[1].Value) : 8030;
    }
}
