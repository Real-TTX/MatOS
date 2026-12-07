using MatOS.Core.Apps;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Updates;

/// <summary>
/// The automatic updates (docs/ARCHITECTURE.md "How MatOS updates itself"): one job in the nightly window that updates every installed app and engine the way
/// *Update* does (a backup first only when a newer image is there), and with <see cref="UpdateMode.All"/> MatOS itself last.
/// </summary>
public static class AutoUpdate
{
    /// <summary>The log of the night's job (the job's scope names the job).</summary>
    private static ILogger LoggerOf(IServiceProvider services)
        => services.GetService<ILoggerFactory>()?.CreateLogger(typeof(AutoUpdate)) ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance;

    public const string JobTitle = "Automatic updates";

    /// <summary>The line of the night's log that begins the part of this computer (the update screen reads from there on).</summary>
    public const string HostSection = "--- This computer";

    /// <summary>The line of the night's log that begins the part of MatOS itself.</summary>
    public const string SelfSection = "--- MatOS";

    /// <summary>The line of the night's log before the look for updates of the apps.</summary>
    public const string AppsSection = "--- Looking for updates of the apps";

    /// <summary>The start of the line of the night's log (and Update all's) that begins the part of a node (<see cref="NodeSection"/>): it never locks the screen.</summary>
    public const string NodeSectionPrefix = "--- The node ";

    /// <summary>The line that begins the part of the node <paramref name="name"/>: <c>--- The node vm1</c>.</summary>
    public static string NodeSection(string name) => NodeSectionPrefix + name;

    /// <summary>How the summary names this computer among the computers updated.</summary>
    public const string ThisComputer = "this computer";

    /// <summary>
    /// The computers whose operating system was updated, in one sentence for the summary (<c>This computer was updated.</c>, <c>vm1 and this computer were
    /// updated.</c>), or null when none was.
    /// </summary>
    public static string? ComputersUpdated(IReadOnlyList<string> names)
    {
        if (names.Count == 0)
        {
            return null;
        }

        var list = names.Count == 1 ? names[0] : string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1];
        // A node keeps its name as written; only "this computer" starts the sentence with a capital.
        var sentence = names[0] == ThisComputer ? char.ToUpperInvariant(list[0]) + list[1..] : list;
        return sentence + (names.Count == 1 ? " was updated." : " were updated.");
    }

    /// <summary>The order of the night: the engines first, in the order they are installed (MatDock first), then the apps.</summary>
    public static List<InstalledApp> Order(IEnumerable<InstalledApp> apps)
        => apps.Where(a => a.Lifecycle == AppLifecycle.Installed)
            .OrderBy(a => EngineIds.IsEngine(a.CatalogId) ? EngineIds.All.ToList().IndexOf(a.CatalogId) : EngineIds.All.Count)
            .ThenBy(a => a.SortOrder)
            .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// The job: every app, one after the other (one that fails does not stop the others); with <paramref name="hostUpdates"/> the updates of every node that is
    /// online (one that fails does not stop the others; with <paramref name="hostRestart"/> a node restarts right after its updates when they need it: MatOS
    /// stays) and of this computer (they may restart Docker, and with it MatOS: what follows is then left for the next night); then MatOS itself when the mode
    /// says so; last, with <paramref name="hostRestart"/>, a restart of this computer when an update needs it, but not in a night in which MatOS restarts on a
    /// new version.
    /// </summary>
    public static Func<JobContext, Task> Run(string mode, bool backupFirst, bool hostUpdates = false, bool hostRestart = false)
        => async ctx =>
        {
            var services = ctx.Services;
            var self = services.GetRequiredService<SelfUpdateService>();
            var config = services.GetRequiredService<SystemConfigService>();
            var ct = ctx.Cancellation;

            // The apps and engines: one look at the registries for all of them (MatDock's check), then those set to install by themselves that have something new,
            // or whose look was unsure (a registry that did not answer). The others are told (the mark, a notification).
            var failed = new List<string>();
            var updates = services.GetRequiredService<AppUpdateService>();
            ctx.Log(AppsSection);
            var found = await updates.CheckAsync(null, ctx.Log, ct);
            var settings = (await config.GetAsync(ct)).Updates;
            var installed = (await updates.InstalledAsync(ct)).Where(a => a.Lifecycle == AppLifecycle.Installed).Select(a => a.Id).ToList();
            var night = AppUpdateRules.NightApps(installed, found, settings);
            // The nodes of the night: every one MatDock lists (an offline one is said and left out).
            var nodes = hostUpdates && services.GetService<Nodes.NodeService>() is { } nodeService
                ? (await nodeService.ListAsync(ct, fresh: true)).Where(n => !n.IsLocal && n.Enabled).ToList()
                : [];
            services.GetService<UpdateBatches>()?.Set(ctx.JobId, new UpdateBatch(night, hostUpdates, mode == UpdateMode.All, nodes.Select(n => n.Id).ToList()));
            var run = await updates.UpdateManyAsync(night, backupFirst, ctx.Log, ct, found);
            failed.AddRange(run.Failed);
            var updated = run.Updated;
            var waiting = AppUpdateRules.Told(installed, found, settings);

            var computers = new List<string>();
            foreach (var node in nodes)
            {
                ctx.Log(NodeSection(node.Name));
                if (!node.IsOnline)
                {
                    ctx.Log($"{node.Name} is offline: left out until the next night.");
                    continue;
                }

                var outcome = await UpdateAll.UpdateNodeAsync(services, ctx.Log, node.Id, node.Name, hostRestart, ct);
                if (outcome.Updated)
                {
                    computers.Add(node.Name);
                }

                if (outcome.Failed is { } what)
                {
                    failed.Add(what);
                }
            }

            var restartComputer = false;
            if (hostUpdates)
            {
                ctx.Log(HostSection);
                var host = services.GetRequiredService<HostUpdateService>();
                try
                {
                    var state = await host.CheckAsync(ctx.Log, ct);
                    if (state.Manageable && state.Pending > 0)
                    {
                        state = await host.InstallAsync(ctx.Log, ct);
                        computers.Add(ThisComputer);
                    }

                    restartComputer = hostRestart && state.Manageable && state.RebootRequired;
                    if (state.RebootRequired && !hostRestart)
                    {
                        ctx.Log("This computer needs a restart: Settings, Updates restarts it.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoggerOf(services).LogWarning(ex, "This computer could not be updated by the automatic updates");
                    ctx.Log($"This computer could not be updated: {ex.Message}");
                    failed.Add("this computer");
                }
            }

            var restarting = false;
            if (mode == UpdateMode.All)
            {
                ctx.Log(SelfSection);
                try
                {
                    restarting = await self.RunAsync(ctx.Log, unattended: true, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoggerOf(services).LogWarning(ex, "MatOS could not be updated by the automatic updates");
                    ctx.Log($"MatOS could not be updated: {ex.Message}");
                    failed.Add("MatOS");
                }
            }
            else
            {
                var check = await self.CheckAsync(ct);
                if (check.Available)
                {
                    ctx.Log("A newer MatOS is there: Settings, Updates installs it.");
                }
            }

            restartComputer = RestartsComputer(restartComputer, restarting);
            if (restarting && hostRestart && !restartComputer)
            {
                ctx.Log("This computer waits for a restart; it restarts in the next window, not while MatOS updates itself.");
            }

            var computer = ComputersUpdated(computers);
            var status = Summary(updated, failed, restarting, computer, restartComputer, waiting);
            ctx.Log(status);
            await config.UpdateAsync(c => c.Updates.LastStatus = status, CancellationToken.None);
            if (updated > 0 || failed.Count > 0 || computer is not null)
            {
                // The night's report as a notification (docs/ARCHITECTURE.md "Notifications"): one per night, the administrators' rules choose the channels.
                await services.GetRequiredService<Notifications.NotificationHub>().RaiseAsync(new Notifications.NotificationInput(
                    Notifications.NotificationKinds.UpdateInstalled,
                    failed.Count > 0 ? NotificationSeverity.Error : NotificationSeverity.Success,
                    failed.Count > 0 ? "The automatic updates did not do everything" : "The automatic updates are done",
                    status, "/Jobs", $"update.night:{DateTime.UtcNow:yyyy-MM-dd}"), CancellationToken.None);
            }

            if (restartComputer)
            {
                ctx.Log("--- Restarting this computer");
                try
                {
                    await services.GetRequiredService<HostUpdateService>().RestartAsync(ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    LoggerOf(services).LogWarning(ex, "This computer could not be restarted by the automatic updates");
                    ctx.Log($"This computer could not be restarted: {ex.Message}");
                    failed.Add("the restart of this computer");
                }
            }

            if (failed.Count > 0)
            {
                throw new InvalidOperationException(status);
            }
        };

    /// <summary>The computer restarts at the end of the night when it needs it and it is allowed, but never while MatOS restarts on a new version (the helper would be cut off).</summary>
    public static bool RestartsComputer(bool needed, bool matosRestarting) => needed && !matosRestarting;

    public const string SelfJobTitle = "Update MatOS";

    /// <summary>The job of *Update MatOS* (Settings, Updates).</summary>
    public static Func<JobContext, Task> Self()
        => ctx => ctx.Services.GetRequiredService<SelfUpdateService>().RunAsync(ctx.Log, unattended: false, ctx.Cancellation);

    public static string Summary(int updated, IReadOnlyCollection<string> failed, bool restarting, string? computer = null, bool restartingComputer = false, int waiting = 0)
    {
        var text = updated switch
        {
            0 when computer is null => "Everything was up to date.",
            0 => "The apps were up to date.",
            1 => "1 app was updated.",
            _ => $"{updated} apps were updated.",
        };
        if (computer is not null)
        {
            text += " " + computer;
        }

        if (waiting > 0)
        {
            text += waiting == 1 ? " 1 app has an update that waits for a click." : $" {waiting} apps have updates that wait for a click.";
        }

        if (restartingComputer)
        {
            text += " The computer restarts to finish its update.";
        }

        if (failed.Count > 0)
        {
            text += $" Not updated: {string.Join(", ", failed)}.";
        }

        if (restarting)
        {
            text += " MatOS restarts on its new version.";
        }

        return text;
    }
}

/// <summary>
/// Looks every minute whether the window of the automatic updates is open and they have not run in it, and queues their job; looks for a newer MatOS every
/// six hours (the badge of the home screen); and takes over the report of a self-update after a restart.
/// </summary>
public sealed class AutoUpdateService : BackgroundService
{
    public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    /// <summary>How often MatOS reads what MatDock last found on this computer.</summary>
    public static readonly TimeSpan HostReadEvery = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<AutoUpdateService> _logger;

    public AutoUpdateService(IServiceScopeFactory scopes, ILogger<AutoUpdateService> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Looking for updates failed.");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var self = scope.ServiceProvider.GetRequiredService<SelfUpdateService>();
        var configs = scope.ServiceProvider.GetRequiredService<SystemConfigService>();

        await self.TakeOverResultAsync(ct);
        var config = await configs.GetAsync(ct);
        if (!config.WizardCompleted)
        {
            return;
        }

        var updates = config.Updates;
        if (updates.Pending is null && (updates.Check is null || DateTime.UtcNow - updates.Check.CheckedAt > CheckEvery))
        {
            await self.CheckAsync(ct);
        }

        // The updates of this computer for the mark of the home screen: MatDock looks every six hours, MatOS reads its answer every hour (no request to the host).
        if (updates.Host.ReadAt is not { } read || DateTime.UtcNow - read > HostReadEvery)
        {
            await scope.ServiceProvider.GetRequiredService<HostUpdateService>().ReadAsync(ct);
        }

        // And of every node, as often, one after the other; a node that is offline is not asked (it says so).
        if (updates.NodesReadAt is not { } nodesRead || DateTime.UtcNow - nodesRead > HostReadEvery)
        {
            var nodes = await scope.ServiceProvider.GetRequiredService<Nodes.NodeService>().ListAsync(ct, fresh: true);
            await scope.ServiceProvider.GetRequiredService<HostUpdateService>().ReadNodesAsync(nodes, ct);
        }

        // The apps and engines, for the marks and the notification: MatDock looks at the registries every six hours (the night looks itself before it installs).
        if (updates.AppsCheckedAt is not { } apps || DateTime.UtcNow - apps > CheckEvery)
        {
            await scope.ServiceProvider.GetRequiredService<AppUpdateService>().CheckAsync(null, line => _logger.LogDebug("{Line}", line), ct);
        }

        if (updates.Pending is null && UpdateWindow.IsDue(updates, DateTime.Now))
        {
            // Marked first, so a restart in the middle (MatOS updating itself) does not run the night twice.
            await configs.UpdateAsync(c => c.Updates.LastRunAt = DateTime.UtcNow, ct);
            var jobs = scope.ServiceProvider.GetRequiredService<JobService>();
            await jobs.EnqueueAsync(JobKind.Update, AutoUpdate.JobTitle, null,
                AutoUpdate.Run(updates.EffectiveMode, updates.BackupFirst, updates.HostUpdates, updates.HostUpdates && updates.HostRestart), ct);
        }
    }
}
