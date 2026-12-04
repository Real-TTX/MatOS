using MatOS.Core.Catalog;
using MatOS.Core.Entities;
using MatOS.Core.Networks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Apps;

/// <summary>The networks of an app (docs/ARCHITECTURE.md "Networks"): its choice saved, and the job that applies it with the system parts that follow it.</summary>
public sealed partial class AppService
{
    /// <summary>
    /// Saves which networks an app is on. Refused for an engine (it is on All apps and joins the networks of the apps that use it), an app on another node, a choice
    /// without a network or with a group that does not exist, and while MatDock cannot make networks. The app is deployed again by <see cref="RunNetworksAsync"/>.
    /// </summary>
    public async Task<IReadOnlyList<string>> SetNetworksAsync(long appId, NetworkChoice choice, CancellationToken ct = default)
    {
        var app = await RequireAsync(appId, ct);
        var catalog = _catalog.Get(app.CatalogId);
        if (catalog is null)
        {
            return ["The catalog entry of this app no longer exists."];
        }

        if (app.IsCore || catalog.Core)
        {
            return [$"{app.Name} is a part of MatOS: it stays on All apps and joins the networks of the apps that use it by itself."];
        }

        if (app.NodeId is not null)
        {
            return ["The app runs on another node: it keeps the networks of that node (the networks of MatOS are on this machine)."];
        }

        var errors = AppNetworks.Validate(choice, await _networks.GroupsAsync(ct));
        if (errors.Count == 0 && !choice.IsDefault && await _networks.UnavailableAsync(ct) is { } reason)
        {
            errors.Add(reason);
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        var existing = AppVariables.Deserialize(catalog, app.VariablesJson, _protector);
        var variables = AppVariables.Resolve(catalog, new Dictionary<string, string?> { [AppNetworks.Key] = AppNetworks.Format(choice) }, existing, errors);
        if (errors.Count > 0)
        {
            return errors;
        }

        app.VariablesJson = AppVariables.Serialize(catalog, variables, _protector);
        await _db.SaveChangesAsync(ct);
        _logger.LogInformation("{App} chose the networks {Networks}", app.Slug, AppNetworks.Format(choice));
        return [];
    }

    /// <summary>Whether the stack of the app was changed in its engine (in MatDock, by hand) since MatOS deployed it: deploying it again writes over that change.</summary>
    public async Task<bool> StackChangedAsync(InstalledApp app, CancellationToken ct = default)
    {
        try
        {
            return app.ComposeSha is not null && await _engines.For(app).ReadAsync(app, ct) is { } current && ComposeHash.Of(current.Compose) != app.ComposeSha;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "The stack of {App} could not be read", app.Slug);
            return false;
        }
    }

    /// <summary>
    /// The job of a change of networks, in this order: the networks that are missing are made through MatDock and MatOS joins them, the system parts whose networks
    /// change are deployed again (so they are there when the app comes), then the app, and last an own network nothing uses any more is removed.
    /// </summary>
    public async Task RunNetworksAsync(long appId, Action<string> log, CancellationToken ct = default)
    {
        var app = await RequireAsync(appId, ct);
        var groups = await _networks.GroupsAsync(ct);
        var choice = AppNetworks.ChoiceOf(app.VariablesJson);
        log($"{app.Name} is to be on: {AppNetworks.Describe(choice, groups)}.");
        if (await StackChangedAsync(app, ct))
        {
            log($"Warning: the stack of {app.Name} was changed by hand in MatDock. Deploying it again writes MatOS's version over that change.");
        }

        await _docker.EnsureNetworkAsync(ct);
        var plan = await _networks.PlanAsync(ct);
        if (await _networks.CanManageAsync(ct))
        {
            await _networks.EnsureAsync(plan.Networks, log, ct);
        }

        await SyncNetworksAsync(plan, app.Id, log, ct);
        await RunRedeployAsync(app.Id, log, ct);
        await _networks.CleanUpAsync(log, ct);
        log(plan.IsDefault(app.Id)
            ? $"{app.Name} is on All apps."
            : $"{app.Name} is on {string.Join(", ", plan.Of(app.Id))}.");
    }

    /// <summary>After an install: when the app chose networks of its own, the system parts it is bound to join them (a warning when that fails: the app runs).</summary>
    private async Task FollowNetworksAsync(InstalledApp app, Action<string> log, CancellationToken ct)
    {
        if (app.NodeId is not null || AppNetworks.ChoiceOf(app.VariablesJson).IsDefault)
        {
            return;
        }

        await SyncNetworksQuietlyAsync(app.Id, log, ct);
    }

    /// <summary><see cref="SyncNetworksAsync"/> with its failure as a warning, then the own networks nothing uses removed.</summary>
    private async Task SyncNetworksQuietlyAsync(long? except, Action<string> log, CancellationToken ct)
    {
        try
        {
            if (!await _networks.CanManageAsync(ct))
            {
                return;
            }

            var plan = await _networks.PlanAsync(ct);
            await _networks.EnsureAsync(plan.Networks, log, ct);
            await SyncNetworksAsync(plan, except, log, ct);
            await _networks.CleanUpAsync(log, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The networks of the system parts could not follow");
            log($"Warning: the networks could not follow everywhere: {ex.Message} Saving the app's networks again on its tab Network tries once more.");
        }
    }

    /// <summary>
    /// Deploys again every app on this machine (<paramref name="except"/> is deployed by the caller) whose deployed networks are not those of the plan: the providers and
    /// proxies the hub rule moves, and one that was a provider of an app that is gone. Read from its stack in the engine, so nothing is deployed that is right already.
    /// </summary>
    private async Task SyncNetworksAsync(NetworkPlan plan, long? except, Action<string> log, CancellationToken ct)
    {
        var apps = await _db.InstalledApps.AsNoTracking()
            .Where(a => a.Lifecycle == AppLifecycle.Installed && a.NodeId == null && a.Id != except)
            .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
            .ToListAsync(ct);
        var everyone = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
        var groups = await _networks.GroupsAsync(ct);
        foreach (var app in apps)
        {
            StackSpec? stack;
            try
            {
                stack = await ReadStackAsync(app, ct);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "The stack of {App} could not be read for its networks", app.Slug);
                stack = null;
            }

            if (_catalog.Get(app.CatalogId) is not { } catalog || stack is null)
            {
                continue;
            }

            // An external network the entry names itself is its own, not one of the plan.
            var services = catalog.Shared.Prepend(catalog.Ui?.Service).ToList();
            var deployed = AppNetworks.Deployed(stack.Compose, services).Except(AppNetworks.Deployed(catalog.ComposeYaml, services)).ToHashSet(StringComparer.Ordinal);
            if (deployed.Count == 0 || deployed.SetEquals(plan.Of(app.Id)))
            {
                continue;
            }

            var joins = plan.Of(app.Id).Except(deployed).Select(n => NetworkService.LabelOf(n, _networks.Naming, groups, everyone)).ToList();
            var leaves = deployed.Except(plan.Of(app.Id)).Select(n => NetworkService.LabelOf(n, _networks.Naming, groups, everyone)).ToList();
            log($"{app.Name} {(joins.Count > 0 ? "joins " + string.Join(", ", joins) : string.Empty)}{(joins.Count > 0 && leaves.Count > 0 ? " and " : string.Empty)}{(leaves.Count > 0 ? "leaves " + string.Join(", ", leaves) : string.Empty)}, so it reaches the apps that use it.");
            if (ComposeHash.Of(stack.Compose) != app.ComposeSha && app.ComposeSha is not null)
            {
                log($"Warning: the stack of {app.Name} was changed by hand in MatDock. Deploying it again writes MatOS's version over that change.");
            }

            try
            {
                await RunRedeployAsync(app.Id, log, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "{App} could not follow the networks of the apps that use it", app.Slug);
                log($"Warning: {app.Name} could not be deployed again: {ex.Message}");
            }
        }
    }
}
