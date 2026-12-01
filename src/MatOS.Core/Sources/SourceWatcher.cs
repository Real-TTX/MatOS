using MatOS.Core.Configuration;
using MatOS.Core.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Sources;

/// <summary>
/// Fetches every app source once a day (docs/ARCHITECTURE.md "App sources"), as a job like every other fetch: a source that is on and was not fetched for a
/// day, once the first start is done. A fetch that waits or runs already is enough.
/// </summary>
public sealed class SourceWatcher : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<SourceWatcher> _logger;

    public SourceWatcher(IServiceScopeFactory scopes, ILogger<SourceWatcher> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(5), stoppingToken);
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "The daily fetch of the app sources could not be queued.");
                }

                await Task.Delay(TimeSpan.FromMinutes(30), stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private async Task RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        if (!(await scope.ServiceProvider.GetRequiredService<SystemConfigService>().GetAsync(ct)).WizardCompleted)
        {
            return;
        }

        var now = DateTime.UtcNow;
        var sources = scope.ServiceProvider.GetRequiredService<AppSourceService>();
        var due = (await scope.ServiceProvider.GetRequiredService<MatOSDbContext>().AppSources.AsNoTracking().ToListAsync(ct))
            .Where(s => AppSourceService.IsDue(s, now)).Select(s => s.Id).ToList();
        foreach (var id in due)
        {
            await sources.QueueFetchAsync(id, ct);
        }
    }
}
