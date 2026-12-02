using MatOS.Core.Apps;
using MatOS.Core.Entities;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Core.Engines;

/// <summary>
/// Deploys and manages the stacks through MatDock: the compose file and the env are saved in MatDock (so they are there to see and edit
/// in MatDock's own UI as a managed stack) and MatDock runs them.
/// </summary>
public sealed class MatDockEngine : IStackEngine
{
    private readonly MatDockClient _client;
    private readonly IMemoryCache _cache;
    private readonly ILogger<MatDockEngine> _logger;

    public MatDockEngine(MatDockClient client, IMemoryCache cache, ILogger<MatDockEngine>? logger = null)
    {
        _logger = logger ?? NullLogger<MatDockEngine>.Instance;
        _client = client;
        _cache = cache;
    }

    public string Id => "matdock";

    /// <summary>MatDock is installed and answers with an API (a released image from before the API existed does not).</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct = default)
    {
        if (_cache.TryGetValue("engine:matdock", out bool known))
        {
            return known;
        }

        var available = await _client.GetStatusAsync(ct) is { ApiVersion: >= 1 };
        _cache.Set("engine:matdock", available, available ? TimeSpan.FromSeconds(60) : TimeSpan.FromSeconds(10));
        return available;
    }

    /// <summary>Forgets what <see cref="IsAvailableAsync"/> found, so the next question asks MatDock again (after its install: "not there" is kept 10 seconds).</summary>
    public void Forget() => _cache.Remove("engine:matdock");

    public async Task DeployAsync(StackSpec spec, bool pull, Action<string> log, CancellationToken ct = default)
    {
        var operation = await _client.UpsertStackAsync(spec, deploy: true, pull: pull, ct)
            ?? throw new InvalidOperationException("MatDock did not start the deployment.");
        log("MatDock is deploying the stack ...");
        try
        {
            await _client.WaitOperationAsync(operation, log, ct);
        }
        catch (InvalidOperationException ex)
        {
            // MatDock answers as briefly as Docker ("Deploy failed: denied"): what that means goes with it.
            throw new InvalidOperationException($"MatDock could not deploy the stack: {ex.Message.TrimEnd('.')}.{ComposeSteps.Hint(ex.Message)}", ex);
        }
    }

    public async Task<bool> UpdateAsync(InstalledApp app, StackSpec? spec, Action<string> log, CancellationToken ct = default)
    {
        // A changed definition (a newer catalog entry) has to be applied even when no image is newer. MatDock's `update` pulls and runs `up -d` (which
        // re-creates what the definition changed) and, by its rule, checks that the containers come up healthy and puts the old images back when not.
        StackSpec? previous = null;
        var composeChanged = false;
        if (spec is not null)
        {
            previous = await _client.GetStackAsync(app.ProjectName, app.Slug, ct, app.NodeId);
            composeChanged = previous is null || ComposeHash.Of(previous.Compose) != ComposeHash.Of(spec.Compose) || previous.Env.Trim() != spec.Env.Trim();
            if (composeChanged)
            {
                await _client.UpsertStackAsync(spec, deploy: false, pull: false, ct);
                log("The app's definition changed: MatDock downloads the images and starts the new definition.");
            }
        }

        try
        {
            var result = await _client.WaitOperationAsync(await _client.StartActionAsync(app.ProjectName, "update", ct, app.NodeId), log, ct);
            return composeChanged || (result?["changed"]?.GetValue<bool>() ?? true);
        }
        catch (InvalidOperationException ex) when (composeChanged && previous is not null)
        {
            // Never half updated: MatDock would keep the new definition beside the old containers, and MatOS would take that for a stack the person changed and
            // never apply a newer entry again. The old definition goes back and runs.
            log($"The update did not work ({ex.Message.TrimEnd('.')}). Putting the app back as it was ...");
            _logger.LogWarning("The update of {App} did not work: its definition before is put back", app.Slug);
            try
            {
                var back = await _client.UpsertStackAsync(previous, deploy: true, pull: false, ct);
                if (back is not null)
                {
                    await _client.WaitOperationAsync(back, log, ct);
                }

                log("The app runs as before the update.");
            }
            catch (InvalidOperationException restore)
            {
                _logger.LogError(restore, "{App} could not be put back after a failed update", app.Slug);
                log($"The app could not be put back by itself: {restore.Message}");
            }

            throw new InvalidOperationException($"The update did not work and was put back: {ex.Message.TrimEnd('.')}.", ex);
        }
    }

    public async Task ControlAsync(InstalledApp app, StackAction action, Action<string> log, CancellationToken ct = default)
    {
        var operation = await _client.StartActionAsync(app.ProjectName, action.ToString().ToLowerInvariant(), ct, app.NodeId);
        await _client.WaitOperationAsync(operation, log, ct);
    }

    public async Task RemoveAsync(InstalledApp app, bool deleteVolumes, Action<string> log, CancellationToken ct = default)
    {
        string operation;
        try
        {
            operation = await _client.DeleteStackAsync(app.ProjectName, deleteVolumes, ct, app.NodeId);
        }
        catch (InvalidOperationException ex) when (ex.Message.Contains("HTTP 404", StringComparison.Ordinal))
        {
            // Never deployed (an install that failed before MatDock had the stack) or removed already: there is nothing to remove.
            _logger.LogDebug(ex, "MatDock has no stack of {App}: nothing to remove there", app.Slug);
            log("MatDock has no stack of this app: nothing to remove there.");
            return;
        }

        await _client.WaitOperationAsync(operation, log, ct);
    }

    public Task<StackSpec?> ReadAsync(InstalledApp app, CancellationToken ct = default)
        => _client.GetStackAsync(app.ProjectName, app.Slug, ct, app.NodeId);
}
