using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>
/// Writes the lines of <see cref="LogSink"/> into <see cref="LogStore"/> in batches (at most a second late, everything that is left when MatOS stops), applies
/// the settings of the log when MatOS starts, and once a day removes what is older than they keep: the lines, the entries of the audit log and the
/// finished jobs. docs/ARCHITECTURE.md "Logging".
/// </summary>
public sealed class LogWriter : BackgroundService
{
    private const int BatchSize = 500;
    private static readonly TimeSpan CleanEvery = TimeSpan.FromHours(24);

    private readonly LogSink _sink;
    private readonly LogStore _store;
    private readonly LogLevels _levels;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<LogWriter> _logger;
    private DateTime _nextClean = DateTime.UtcNow.AddMinutes(5);

    public LogWriter(LogSink sink, LogStore store, LogLevels levels, IServiceScopeFactory scopes, ILogger<LogWriter> logger)
    {
        _sink = sink;
        _store = store;
        _levels = levels;
        _scopes = scopes;
        _logger = logger;
    }

    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopes.CreateScope();
            var config = await scope.ServiceProvider.GetRequiredService<SystemConfigService>().GetAsync(cancellationToken);
            _levels.Apply(config.Logging);
            _store.EnsureCreated();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "The log could not be prepared; its lines stay on the console");
        }

        await base.StartAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<LogRecord>(BatchSize);
        try
        {
            while (await _sink.Reader.WaitToReadAsync(stoppingToken))
            {
                // Lines come in bursts: a moment's wait makes one write of many.
                await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                Drain(batch);
                await CleanIfDueAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping: what is left is written below.
        }

        Drain(batch);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        Drain(new List<LogRecord>(BatchSize));
    }

    private void Drain(List<LogRecord> batch)
    {
        while (true)
        {
            batch.Clear();
            while (batch.Count < BatchSize && _sink.Reader.TryRead(out var record))
            {
                batch.Add(record);
            }

            if (batch.Count == 0)
            {
                return;
            }

            try
            {
                _store.Add(batch);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "{Count} lines could not be written to the log", batch.Count);
                return;
            }
        }
    }

    private async Task CleanIfDueAsync(CancellationToken ct)
    {
        if (DateTime.UtcNow < _nextClean)
        {
            return;
        }

        _nextClean = DateTime.UtcNow + CleanEvery;
        await CleanAsync(ct);
    }

    /// <summary>Removes what the settings no longer keep; also called when they are saved.</summary>
    public async Task CleanAsync(CancellationToken ct)
    {
        var settings = _levels.Current;
        try
        {
            var (lines, entries) = _store.Clean(settings, DateTime.UtcNow);
            var jobs = await CleanJobsAsync(settings, ct);
            if (lines + entries + jobs > 0)
            {
                _logger.LogInformation("Log cleaned: {Lines} lines, {Entries} audit entries and {Jobs} finished jobs removed", lines, entries, jobs);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "The log could not be cleaned");
        }
    }

    /// <summary>The finished jobs older than the settings keep, except those an app source or a version of the App Builder still points at.</summary>
    private async Task<int> CleanJobsAsync(LogSettings settings, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<MatOSDbContext>();
        var before = DateTime.UtcNow.AddDays(-settings.Normalized().JobKeepDays);
        var kept = await db.AppSources.IgnoreQueryFilters().Where(s => s.FetchJobId != null).Select(s => s.FetchJobId!.Value)
            .Concat(db.BuiltVersions.IgnoreQueryFilters().Where(v => v.JobId != null).Select(v => v.JobId!.Value))
            .Concat(db.BuiltMessages.IgnoreQueryFilters().Where(m => m.JobId != null).Select(m => m.JobId!.Value))
            .ToListAsync(ct);
        var keep = kept.ToHashSet();
        var old = await db.Jobs.IgnoreQueryFilters()
            .Where(j => (j.Status == JobStatus.Succeeded || j.Status == JobStatus.Failed) && j.FinishedAt != null && j.FinishedAt < before)
            .Select(j => j.Id)
            .ToListAsync(ct);
        var remove = old.Where(id => !keep.Contains(id)).ToList();
        var removed = 0;
        foreach (var chunk in remove.Chunk(500))
        {
            removed += await db.Jobs.IgnoreQueryFilters().Where(j => chunk.Contains(j.Id)).ExecuteDeleteAsync(ct);
        }

        return removed;
    }
}
