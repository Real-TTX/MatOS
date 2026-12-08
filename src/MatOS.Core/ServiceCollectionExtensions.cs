using MatOS.Core.Apps;
using MatOS.Core.Auth;
using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Integrations;
using MatOS.Core.Jobs;
using MatOS.Core.Security;
using MatOS.Core.Users;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace MatOS.Core;

/// <summary>
/// Registers the MatOS domain/services. The hosting layer is still responsible for the
/// infrastructure that needs configuration: the <c>MatOSDbContext</c> (connection string),
/// Data Protection, options binding, <c>AppPaths</c> and <c>ICurrentUserAccessor</c>.
/// </summary>
public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMatOSCore(this IServiceCollection services)
    {
        // Stateless helpers and singletons.
        services.AddSingleton<IPasswordHasher, Pbkdf2PasswordHasher>();
        services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        services.AddSingleton<JsonConfigStore>();
        services.AddSingleton<SystemConfigService>();
        services.AddSingleton<Sources.CatalogSourceList>();
        services.AddSingleton<CatalogService>();
        services.AddSingleton<DockerCli>();
        services.AddSingleton<DockerService>();
        services.AddSingleton<JobQueue>();
        services.AddSingleton<JobLogStore>();
        services.AddHttpClient();
        // The log (docs/ARCHITECTURE.md "Logging"): the lines on their way (LogSink), the levels of the settings, the file in /data/logs, the audit log;
        // every client of the HTTP client factory writes a line per call (OutboundLogHandler).
        services.AddSingleton<Logging.LogSink>();
        services.AddSingleton<Logging.LogLevels>();
        services.AddSingleton<Logging.LogStore>();
        services.AddSingleton<Logging.FailedSignInThrottle>();
        services.AddScoped<Logging.AuditLog>();
        services.TryAddScoped<Logging.IAuditContext, Logging.SystemAuditContext>();
        services.ConfigureAll<HttpClientFactoryOptions>(options => options.HttpMessageHandlerBuilderActions.Add(builder =>
            builder.AdditionalHandlers.Insert(0, new Logging.OutboundLogHandler(builder.Services.GetRequiredService<ILoggerFactory>().CreateLogger(Logging.LogAreas.HttpCategory)))));

        // Per-request services (depend on the scoped DbContext).
        services.AddScoped<AuthService>();
        services.AddScoped<SessionService>();
        services.AddScoped<AccessTokenService>();
        services.AddScoped<UserService>();

        // Apps and the engines that run them.
        services.AddScoped<ComposeRenderer>();
        services.AddScoped<ComposeFiles>();
        services.AddScoped<ComposeRunner>();
        services.AddScoped<ImagePreflight>();
        services.AddScoped<PortPlanner>();
        services.AddScoped<EngineLocator>();
        services.AddScoped<MatDockClient>();
        services.AddScoped<MatOS.Core.Nodes.NodeService>();
        services.AddScoped<RuntimeReader>();
        services.AddSingleton<MatOS.Core.Tasks.TaskMonitors>();
        services.AddScoped<MatOS.Core.Tasks.TaskManagerService>();
        services.AddScoped<LocalComposeEngine>();
        services.AddScoped<MatDockEngine>();
        services.AddScoped<StackEngines>();
        services.AddScoped<AppService>();
        services.AddScoped<AppReconciler>();

        // Backups: MatDock keeps those of its stacks, MatOS's own runner those of the rest.
        services.AddScoped<BackupService>();
        services.AddScoped<IBackupProvider, LocalBackupProvider>();
        services.AddScoped<IBackupProvider, MatDockBackupProvider>();
        services.AddScoped<BackupHub>();
        services.AddScoped<BackupTargetService>();
        services.AddScoped<Volumes.VolumeService>();
        services.AddScoped<Networks.NetworkService>();
        services.AddScoped<Volumes.FileManagerService>();

        services.AddScoped<JobService>();

        // Updates: whether a newer image is there (the registry), MatOS's own update.
        services.AddScoped<Updates.RegistryClient>();
        services.AddScoped<Updates.SelfUpdateService>();
        services.AddScoped<Updates.HostUpdateService>();
        services.AddScoped<Updates.HostRestartService>();
        services.AddSingleton<Updates.HostRestartSimulation>();
        services.AddScoped<Updates.AppUpdateService>();

        // The update screen: what locks every screen while MatOS or this computer updates (docs/ARCHITECTURE.md "The update screen").
        services.AddSingleton<Updates.UpdateScreenCache>();
        services.AddSingleton<Updates.UpdateBatches>();
        services.AddScoped<Updates.UpdateScreenService>();

        // Matcad (routes, certificates) and Matddns (DNS records).
        services.AddScoped<MatcadClient>();
        services.AddScoped<MatddnsClient>();
        services.AddScoped<ProxyPublisher>();
        services.AddScoped<HostedCertificates>();
        services.AddScoped<DnsPublisher>();
        services.AddScoped<DnsAccountCheck>();
        services.AddScoped<IAppProvisioner, MatDockProvisioner>();
        services.AddScoped<IAppProvisioner, MatcadProvisioner>();
        services.AddScoped<IAppProvisioner, MatddnsProvisioner>();

        // MatIdentity, the single sign-on: the apps are registered there by MatOS.
        services.AddScoped<MatIdentityClient>();
        services.AddScoped<IdentityLink>();
        services.AddScoped<PlatformClient>();
        // The People area: the people, groups and grants of MatIdentity (SCIM) and the apps' roles, permissions and quotas.
        services.AddHttpClient(MatIdentityPeople.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<MatIdentityPeople>();
        // What each person may use, for the home screen (kept a minute per person).
        services.AddScoped<PersonAccess>();
        services.AddScoped<IAppProvisioner, MatIdentityProvisioner>();

        // MatSMTP, the mail relay: every app that sends mail gets a relay user there from MatOS.
        services.AddScoped<MatSmtpClient>();
        services.AddScoped<MailLink>();
        services.AddScoped<FrameLink>();
        // Every app in the window: the frame headers on Matcad's route of an app that does not take MAT_FRAME_ANCESTORS. Its client follows no redirect by
        // itself (one to the public address of an app cannot be reached from inside Docker).
        services.AddHttpClient(RouteFrameHeaders.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<RouteFrameHeaders>();

        // The bindings (MatDesign docs/PLATFORM.md "Bindings"): one broker for every capability, no code per app.
        services.AddScoped<AppAddresses>();
        services.AddScoped<AppManifests>();
        services.AddScoped<BindingBroker>();
        services.AddSingleton<ManifestCache>();
        services.AddScoped<IAppProvisioner, MatSmtpProvisioner>();

        // The free address of the address service (docs/SERVICES.md): its client, the switch of its mode and the target of the tunnel.
        services.AddHttpClient(ServicesClient.HttpClientName);
        services.AddScoped<ServicesClient>();
        services.AddScoped<HostedAddressService>();
        services.AddSingleton<CloudLinkState>();
        services.AddScoped<CloudLinkService>();
        services.AddHostedService<CloudHeartbeat>();
        // Reached from anywhere: the check of the web ports and the route (direct or through the tunnel), the same addresses either way.
        services.AddScoped<RouteService>();
        services.AddScoped<MatOS.Core.Integrations.OwnerHandover>();
        services.AddScoped<MatOS.Core.Setup.SetupService>();
        // The screen "Notifications / mail": MatSMTP's state and the check of its account.
        services.AddScoped<MatOS.Core.Setup.MailSetup>();
        // The list "Getting started" after the first start (/Start, the widget Setup): what is done, a minute kept for the engines.
        services.AddScoped<MatOS.Core.Setup.GettingStartedService>();
        // The test of the first start: whether an own domain exists and where its hosts point (three seconds per question).
        services.AddSingleton<DnsCheck>();
        // The self check of the first start: MatOS answers where the person opens it (certificates checked as a browser would).
        services.AddHttpClient(AppJobs.SelfCheckClient, c => c.Timeout = TimeSpan.FromSeconds(20));
        services.AddScoped<TunnelTarget>();
        services.AddSingleton<TunnelClient>();

        // The notifications (docs/ARCHITECTURE.md "Notifications"): the hub, notify for the apps, MatOS's own mail through MatSMTP, Web Push, the look at MatOS's own signals.
        services.AddScoped<Notifications.NotificationHub>();
        services.AddSingleton<Notifications.NotificationQueue>();
        services.AddSingleton<Notifications.NotifyRateLimit>();
        services.AddScoped<Notifications.NotifyTokens>();
        services.AddScoped<Notifications.NotifyLink>();
        services.AddScoped<Integrations.ToolsLink>();
        services.AddScoped<Notifications.MatOSMail>();
        services.AddHttpClient(Notifications.WebPushSender.HttpClientName).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<Notifications.WebPushSender>();
        services.AddSingleton<Notifications.SignalMemory>();
        services.AddScoped<Notifications.SystemSignals>();

        // The App Builder (docs/ARCHITECTURE.md "The App Builder"): its AI through MatAi (no timeout of the client: a streamed answer ends by its own limits), the
        // apps it wrote. Its toolkit (MatUi's files) is registered by the web project, which has them.
        services.AddHttpClient(Builder.BuilderAi.HttpClientName, c => c.Timeout = Timeout.InfiniteTimeSpan);
        // The app sources (docs/ARCHITECTURE.md "App sources"): their fetch as a job, the archive of a host within two minutes.
        services.AddHttpClient(Sources.SourceFetcher.HttpClientName, c => c.Timeout = TimeSpan.FromMinutes(2));
        services.AddSingleton<Sources.SourceFetcher>();
        services.AddScoped<Sources.AppSourceService>();
        services.AddScoped<Builder.BuilderAi>();
        services.AddHttpClient(Builder.BuilderSmoke.HttpClientName, c => c.Timeout = TimeSpan.FromSeconds(10)).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
        services.AddScoped<Builder.BuilderSmoke>();
        services.AddSingleton<Builder.BuilderLive>();
        services.AddScoped<Builder.BuilderService>();

        return services;
    }

    /// <summary>The background workers: the job runner, the backup scheduler and the tunnel of the free address.</summary>
    public static IServiceCollection AddMatOSWorkers(this IServiceCollection services)
    {
        // First: the settings of the log apply before the others start, and its lines are written from then on.
        services.AddHostedService<Logging.LogWriter>();
        services.AddHostedService<JobRunnerService>();
        services.AddHostedService<BackupSchedulerService>();
        // The tunnel of the free address: up while it is used in tunnel mode.
        services.AddHostedService(sp => sp.GetRequiredService<TunnelClient>());
        // The check of the reachability every day (and an hour after one that could not be made).
        services.AddHostedService<ReachWatcher>();
        // The daily fetch of the app sources (docs/ARCHITECTURE.md "App sources").
        services.AddHostedService<Sources.SourceWatcher>();
        // The automatic updates in their window, the look for a newer MatOS, the report of a self-update after the restart.
        services.AddHostedService<Updates.AutoUpdateService>();
        // The notifications: mail and push out of the request, and the look at MatOS's own signals every five minutes.
        services.AddHostedService<Notifications.NotificationDelivery>();
        services.AddHostedService<Notifications.NotificationWatcher>();
        return services;
    }
}
