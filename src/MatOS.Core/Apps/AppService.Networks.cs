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
    /// Saves which networks an app is on (on another node: the networks of its choice on that node). Refused for an engine (it is on All apps and joins the networks of
    /// the apps that use it), a choice without a network or with a group that does not exist, and while MatDock cannot make networks. The app is deployed again by <see cref="RunNetworksAsync"/>, which
    /// puts the choice of before back when it fails.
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

        var errors = AppNetworks.Validate(choice, await _networks.GroupsAsync(ct));
        if (errors.Count == 0 && (!choice.IsDefault || app.NodeId is not null) && await _networks.UnavailableAsync(ct) is { } reason)
        {
            errors.Add(reason);
        }

        if (errors.Count > 0)
        {
            return errors;
        }

        await StoreChoiceAsync(app, catalog, choice, ct);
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
    /// The networks the app is deployed on now, read from its stack in the engine (the external networks of its web service and its <c>shared</c> services, without
    /// those only its catalog entry names, neither the <paramref name="plan"/> nor MatOS); null when the stack cannot be read or names none (one without such a service, an app on a node deployed before its
    /// networks there).
    /// </summary>
    public async Task<IReadOnlySet<string>?> DeployedNetworksAsync(InstalledApp app, NetworkPlan plan, CancellationToken ct = default)
    {
        if (_catalog.Get(app.CatalogId) is not { } catalog)
        {
            return null;
        }

        try
        {
            // An app on a node deployed before it had networks there is on none of them (empty); on this machine none named is the shared network of before (null).
            return await ReadStackAsync(app, ct) is { } stack && NetworksIn(catalog, stack.Compose, plan, app.Id) is var deployed && (deployed.Count > 0 || app.NodeId is not null) ? deployed : null;
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogDebug(ex, "The stack of {App} could not be read for its networks", app.Slug);
            return null;
        }
    }

    /// <summary>
    /// The job of a change of networks, in this order: the networks that are missing are made through MatDock and MatOS joins them, the system parts whose networks
    /// change are deployed again (so they are there when the app comes), then the app, and last an own network nothing uses any more is removed. All or nothing: when a
    /// system part the app needs cannot follow, or the app does not land on its networks, the job fails and <paramref name="previous"/> (the choice of before, the value
    /// of <see cref="AppNetworks.Key"/>) is put back, so no later deploy applies a choice that never worked.
    /// </summary>
    public async Task RunNetworksAsync(long appId, string? previous, Action<string> log, CancellationToken ct = default)
    {
        var app = await RequireAsync(appId, ct);
        var catalog = _catalog.Get(app.CatalogId) ?? throw new InvalidOperationException($"The catalog entry '{app.CatalogId}' no longer exists.");
        var groups = await _networks.GroupsAsync(ct);
        var choice = AppNetworks.ChoiceOf(app.VariablesJson);
        log($"{app.Name} is to be on: {AppNetworks.Describe(choice, groups)}{(app.NodeId is null ? string.Empty : " (the networks of its node)")}.");
        if (await StackChangedAsync(app, ct))
        {
            log($"Warning: the stack of {app.Name} was changed by hand in MatDock. Deploying it again writes MatOS's version over that change.");
        }

        if (app.NodeId is { } node)
        {
            await RunNodeNetworksAsync(app, catalog, choice, previous, node, log, ct);
            return;
        }

        var deployed = false;
        NetworkPlan plan;
        try
        {
            await _docker.EnsureNetworkAsync(ct);
            plan = await _networks.PlanAsync(ct);
            if (await _networks.CanManageAsync(ct))
            {
                await _networks.EnsureAsync(plan.Networks, log, ct);
            }
            else if (!plan.IsDefault(app.Id) && await _networks.UnavailableAsync(ct) is { } reason)
            {
                throw new InvalidOperationException(reason);
            }

            // The system parts first: one the app needs on its networks that cannot follow stops the job before the app leaves the networks where it reaches it.
            var failed = await SyncNetworksAsync(plan, new HashSet<long> { app.Id }, log, ct);
            var neededIds = plan.NeededBy(app.Id, failed.Select(f => f.Id));
            var needed = failed.Where(f => neededIds.Contains(f.Id)).ToList();
            if (needed.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{string.Join(", ", needed.Select(a => a.Name))} could not join the networks of {app.Name}, so {app.Name} stays where it was: there it would not reach {(needed.Count == 1 ? "it" : "them")}.");
            }

            deployed = true;
            var spec = await RedeployOneAsync(app.Id, log, ct);
            var rendered = NetworksIn(catalog, spec.Compose, plan, app.Id);
            if (rendered.Count > 0 && !rendered.SetEquals(plan.Of(app.Id)))
            {
                var everyone = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
                throw new InvalidOperationException(
                    $"{app.Name} could not be put on its networks: it was deployed on {string.Join(", ", rendered.Select(n => NetworkService.LabelOf(n, _networks.Naming, groups, everyone)))}.");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The networks of {App} could not be applied", app.Slug);
            await PutChoiceBackAsync(app, catalog, choice, previous, deployed, log, ct);
            throw;
        }

        try
        {
            await _networks.CleanUpAsync(log, ct);
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogWarning(ex, "The networks nothing uses could not be removed after the change of {App}", app.Slug);
            log($"Warning: the networks nothing uses any more could not be removed: {NetworkService.Reason(ex)}");
        }

        var names = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
        // What it is on now: the plan, which the deploy was checked against.
        var on = plan.Of(app.Id);
        log(on is [var only] && only == plan.Shared
            ? $"{app.Name} is on All apps."
            : $"{app.Name} is on {string.Join(", ", on.Select(n => NetworkService.LabelOf(n, _networks.Naming, groups, names)))}.");
    }

    /// <summary>
    /// The change of networks of an app on another node (docs/ARCHITECTURE.md "Networks", "Nodes"): its networks are made on its node, it is deployed again and checked,
    /// and a network of MatOS that no app of the node uses any more goes. No system part follows: they are on this machine. All or nothing, as on this machine.
    /// </summary>
    private async Task RunNodeNetworksAsync(InstalledApp app, CatalogApp catalog, NetworkChoice choice, string? previous, long node, Action<string> log, CancellationToken ct)
    {
        var deployed = false;
        try
        {
            if (await _networks.UnavailableAsync(ct) is { } reason)
            {
                throw new InvalidOperationException(reason);
            }

            var plan = await _networks.PlanAsync(ct);
            await _networks.EnsureOnNodeAsync(node, plan.Of(app.Id), log, ct);
            deployed = true;
            var spec = await RedeployOneAsync(app.Id, log, ct);
            var rendered = NetworksIn(catalog, spec.Compose, plan, app.Id);
            if (!rendered.SetEquals(plan.Of(app.Id)))
            {
                throw new InvalidOperationException($"{app.Name} could not be put on its networks: it was deployed on {(rendered.Count == 0 ? "none of them" : string.Join(", ", rendered))}.");
            }

            var groups = await _networks.GroupsAsync(ct);
            log(plan.Of(app.Id) is [var only] && only == plan.Shared
                ? $"{app.Name} is on All apps of its node."
                : $"{app.Name} is on {string.Join(", ", plan.Of(app.Id).Select(n => NetworkService.LabelOf(n, _networks.Naming, groups, [app])))} of its node.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The networks of {App} on its node could not be applied", app.Slug);
            await PutChoiceBackAsync(app, catalog, choice, previous, deployed, log, ct);
            throw;
        }

        await _networks.CleanUpNodeAsync(node, log, ct);
    }

    /// <summary>
    /// After an install, a deploy of the app on its own (its data folders) or a move back to this machine: the system parts follow the networks of every app on this
    /// machine (the app's own choice, or one of an app it is bound to now). Nothing happens while every app is on All apps; a failure is a warning (the app runs).
    /// </summary>
    private async Task FollowNetworksAsync(InstalledApp app, Action<string> log, CancellationToken ct)
    {
        if (app.NodeId is not null)
        {
            return;
        }

        await SyncNetworksQuietlyAsync(new HashSet<long>(), force: false, log, ct);
    }

    /// <summary>
    /// <see cref="SyncNetworksAsync"/> with its failure as a warning, then the own networks nothing uses removed. Without <paramref name="force"/> it does nothing while
    /// every app is on All apps (nothing to follow); with it (an app with a choice was removed or moved to a node) the system parts also leave what nobody needs.
    /// When MatDock does not answer it asks once more after a moment, and says so in the log when it still does not.
    /// </summary>
    private async Task SyncNetworksQuietlyAsync(IReadOnlySet<long> except, bool force, Action<string> log, CancellationToken ct)
    {
        try
        {
            var plan = await _networks.PlanAsync(ct);
            if (!force && !plan.HasChoices)
            {
                return;
            }

            if (!await _networks.CanManageAsync(ct))
            {
                _networks.ForgetAvailability();
                await Task.Delay(NetworkRetryDelay, ct);
                if (await _networks.UnavailableAsync(ct) is { } reason)
                {
                    _logger.LogWarning("The system parts could not follow the networks of the apps: {Reason}", reason);
                    log($"Warning: the parts of the system could not follow the networks of the apps: {reason} Saving the app's networks again on its tab Network tries once more.");
                    return;
                }
            }

            await _networks.EnsureAsync(plan.Networks, log, ct);
            if ((await SyncNetworksAsync(plan, except, log, ct)).Count > 0)
            {
                log("Saving the app's networks again on its tab Network tries once more for what could not follow.");
            }

            await _networks.CleanUpAsync(log, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The networks of the system parts could not follow");
            log($"Warning: the networks could not follow everywhere: {ex.Message} Saving the app's networks again on its tab Network tries once more.");
        }
    }

    /// <summary>The networks of MatOS on a node that no app there uses any more removed; a failure is a warning (the app was removed or moved anyway).</summary>
    private async Task CleanUpNodeQuietlyAsync(long node, Action<string> log, CancellationToken ct)
    {
        try
        {
            await _networks.CleanUpNodeAsync(node, log, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The networks of node {Node} could not be cleaned up", node);
            log($"Warning: the networks nothing uses any more on the node could not be removed: {ex.Message}");
        }
    }

    /// <summary>How long a follow waits before it asks MatDock once more (a test sets none).</summary>
    internal TimeSpan NetworkRetryDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Deploys again every app on this machine (<paramref name="except"/> is deployed by the caller) whose deployed networks are not those of the plan: the providers and
    /// proxies the hub rule moves, and one that was a provider of an app that is gone. Read from its stack in the engine, so nothing is deployed that is right already;
    /// one whose stack cannot be read is deployed anyway when the plan puts it on more than All apps (the deploy renders from the plan). Returns the apps that could not
    /// follow (each with a warning in the log).
    /// </summary>
    private async Task<List<InstalledApp>> SyncNetworksAsync(NetworkPlan plan, IReadOnlySet<long> except, Action<string> log, CancellationToken ct)
    {
        var apps = (await _db.InstalledApps.AsNoTracking()
                .Where(a => a.Lifecycle == AppLifecycle.Installed && a.NodeId == null)
                .OrderBy(a => a.SortOrder).ThenBy(a => a.Id)
                .ToListAsync(ct))
            .Where(a => !except.Contains(a.Id))
            .ToList();
        var everyone = await _db.InstalledApps.AsNoTracking().ToListAsync(ct);
        var groups = await _networks.GroupsAsync(ct);
        var failed = new List<InstalledApp>();
        string Labels(IEnumerable<string> networks) => string.Join(", ", networks.Select(n => NetworkService.LabelOf(n, _networks.Naming, groups, everyone)));

        foreach (var app in apps)
        {
            if (_catalog.Get(app.CatalogId) is not { } catalog)
            {
                continue;
            }

            StackSpec? stack;
            try
            {
                stack = await ReadStackAsync(app, ct);
            }
            catch (InvalidOperationException ex)
            {
                _logger.LogDebug(ex, "The stack of {App} could not be read for its networks", app.Slug);
                if (plan.IsDefault(app.Id))
                {
                    log($"Warning: the stack of {app.Name} could not be read ({NetworkService.Reason(ex)}), so its networks were not checked: a network it no longer needs stays until it is deployed again.");
                    continue;
                }

                log($"Warning: the stack of {app.Name} could not be read ({NetworkService.Reason(ex)}): it is deployed again, so it is surely on {Labels(plan.Of(app.Id))}.");
                await FollowOneAsync(app, log, failed, ct);
                continue;
            }

            if (stack is null)
            {
                if (!plan.IsDefault(app.Id))
                {
                    log($"Warning: the engine has no stack of {app.Name}, so it could not join {Labels(plan.Of(app.Id))}. Deploy it again on its page.");
                    failed.Add(app);
                }

                continue;
            }

            var deployed = NetworksIn(catalog, stack.Compose, plan, app.Id);
            if (deployed.Count == 0 || deployed.SetEquals(plan.Of(app.Id)))
            {
                continue;
            }

            var joins = plan.Of(app.Id).Except(deployed).ToList();
            var leaves = deployed.Except(plan.Of(app.Id)).ToList();
            log($"{app.Name} {(joins.Count > 0 ? "joins " + Labels(joins) : string.Empty)}{(joins.Count > 0 && leaves.Count > 0 ? " and " : string.Empty)}{(leaves.Count > 0 ? "leaves " + Labels(leaves) : string.Empty)}, so it reaches the apps that use it.");
            if (ComposeHash.Of(stack.Compose) != app.ComposeSha && app.ComposeSha is not null)
            {
                log($"Warning: the stack of {app.Name} was changed by hand in MatDock. Deploying it again writes MatOS's version over that change.");
            }

            await FollowOneAsync(app, log, failed, ct);
        }

        return failed;
    }

    /// <summary>One app deployed again for the networks of the plan; a failure is a warning and the app is added to <paramref name="failed"/>.</summary>
    private async Task FollowOneAsync(InstalledApp app, Action<string> log, List<InstalledApp> failed, CancellationToken ct)
    {
        try
        {
            await RedeployOneAsync(app.Id, log, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "{App} could not follow the networks of the apps that use it", app.Slug);
            log($"Warning: {app.Name} could not be deployed again: {ex.Message}");
            failed.Add(app);
        }
    }

    /// <summary>The choice of an app kept with its variables (only when it is not All apps).</summary>
    private async Task StoreChoiceAsync(InstalledApp app, CatalogApp catalog, NetworkChoice choice, CancellationToken ct)
    {
        var errors = new List<string>();
        var existing = AppVariables.Deserialize(catalog, app.VariablesJson, _protector);
        var variables = AppVariables.Resolve(catalog, new Dictionary<string, string?> { [AppNetworks.Key] = AppNetworks.Format(choice) }, existing, errors);
        if (errors.Count > 0)
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        app.VariablesJson = AppVariables.Serialize(catalog, variables, _protector);
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// After a failed change of networks: the choice of before is kept again, the app is deployed with it once more when it was deployed already, and the system parts
    /// leave the networks they joined for nothing (each step a warning when it fails: the job fails anyway).
    /// </summary>
    private async Task PutChoiceBackAsync(InstalledApp app, CatalogApp catalog, NetworkChoice choice, string? previous, bool deployed, Action<string> log, CancellationToken ct)
    {
        if (previous is null)
        {
            return;
        }

        var before = AppNetworks.Parse(previous);
        if (before.Equals(choice))
        {
            return;
        }

        try
        {
            await StoreChoiceAsync(app, catalog, before, ct);
            log($"The networks of {app.Name} are put back to what they were: {AppNetworks.Describe(before, await _networks.GroupsAsync(ct))}.");
            _logger.LogInformation("{App} keeps the networks {Networks} after a failed change", app.Slug, AppNetworks.Format(before));
            if (deployed)
            {
                await RedeployOneAsync(app.Id, log, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The networks of {App} could not be put back", app.Slug);
            log($"Warning: {app.Name} could not be put back on its networks of before: {ex.Message}");
        }

        await SyncNetworksQuietlyAsync(new HashSet<long>(), force: true, log, ct);
    }

    /// <summary>
    /// The external networks a compose file puts the app's web service and its <c>shared</c> services on, to compare with its <paramref name="plan"/>: without those the
    /// catalog entry names itself, but always with the shared network and one the plan has too (an entry may write them down).
    /// </summary>
    public static IReadOnlySet<string> NetworksIn(CatalogApp catalog, string? compose, NetworkPlan plan, long app)
    {
        var services = catalog.Shared.Prepend(catalog.Ui?.Service).ToList();
        return AppNetworks.Deployed(compose, services).Except(AppNetworks.Deployed(catalog.ComposeYaml, services).Except([plan.Shared, .. plan.Of(app)])).ToHashSet(StringComparer.Ordinal);
    }
}
