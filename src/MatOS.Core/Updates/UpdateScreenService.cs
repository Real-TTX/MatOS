using System.Diagnostics;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Updates;

/// <summary>
/// The last answer of the update screen, shared by every request (a singleton): every open tab of every person asks, so the screen is built at most every
/// <see cref="Fresh"/>, and MatDock is asked about the host at most every <see cref="AskHostEvery"/>.
/// </summary>
public sealed class UpdateScreenCache
{
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(2);

    public static readonly TimeSpan AskHostEvery = TimeSpan.FromSeconds(5);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private UpdateScreenView? _view;
    private DateTime _builtAt;
    private DateTime _askedHostAt;

    /// <summary>When this process started (UTC).</summary>
    public DateTime ProcessStartedUtc { get; } = StartTime();

    /// <summary>The last log of the upgrade read from the host.</summary>
    public string? HostRunLog { get; set; }

    public async Task<UpdateScreenView> GetAsync(Func<CancellationToken, Task<UpdateScreenView>> build, CancellationToken ct)
    {
        if (_view is { } kept && DateTime.UtcNow - _builtAt < Fresh)
        {
            return kept;
        }

        await _gate.WaitAsync(ct);
        try
        {
            if (_view is { } again && DateTime.UtcNow - _builtAt < Fresh)
            {
                return again;
            }

            var view = await build(ct);
            _view = view;
            _builtAt = DateTime.UtcNow;
            return view;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>The next request builds the screen anew: an update was just started (it locks at once, not after the answer kept).</summary>
    public void Invalidate() => _view = null;

    /// <summary>True (and remembered) when MatDock may be asked about the host again.</summary>
    public bool TimeToAskHost(DateTime nowUtc)
    {
        if (nowUtc - _askedHostAt < AskHostEvery)
        {
            return false;
        }

        _askedHostAt = nowUtc;
        return true;
    }

    private static DateTime StartTime()
    {
        try
        {
            return Process.GetCurrentProcess().StartTime.ToUniversalTime();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return DateTime.UtcNow;
        }
    }
}

/// <summary>
/// The update screen (docs/ARCHITECTURE.md "The update screen"): gathers what <see cref="UpdateScreen.Build"/> needs (the settings of the updates, the newest
/// job of each kind with its live log, the host's upgrade when MatOS restarted under it) and answers <c>GET /api/updates/screen</c>.
/// </summary>
public sealed class UpdateScreenService
{
    private readonly SystemConfigService _config;
    private readonly SelfUpdateService _self;
    private readonly HostUpdateService _host;
    private readonly MatDockClient _matdock;
    private readonly MatOSDbContext _db;
    private readonly JobLogStore _logs;
    private readonly UpdateScreenCache _cache;
    private readonly ILogger<UpdateScreenService> _logger;

    public UpdateScreenService(SystemConfigService config, SelfUpdateService self, HostUpdateService host, MatDockClient matdock, MatOSDbContext db,
        JobLogStore logs, UpdateScreenCache cache, ILogger<UpdateScreenService> logger)
    {
        _config = config;
        _self = self;
        _host = host;
        _matdock = matdock;
        _db = db;
        _logs = logs;
        _cache = cache;
        _logger = logger;
    }

    public Task<UpdateScreenView> GetAsync(CancellationToken ct = default) => _cache.GetAsync(BuildAsync, ct);

    private async Task<UpdateScreenView> BuildAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await _self.TakeOverResultAsync(ct);
        var settings = (await _config.GetAsync(ct)).Updates;
        var selfJob = await LatestAsync(AutoUpdate.SelfJobTitle, now, ct);
        // Update all has the parts of the night (this computer, MatOS): the screen reads whichever of the two runs.
        var night = UpdateScreen.Sequence(await LatestAsync(AutoUpdate.JobTitle, now, ct), await LatestAsync(UpdateAll.JobTitle, now, ct));
        var hostJob = await LatestAsync(HostUpdateService.InstallJobTitle, now, ct);

        // The host restarts, or upgrades without a job of this MatOS that follows it (Docker restarted MatOS): MatDock is asked how it is going.
        var followed = hostJob?.Active == true || night?.Active == true;
        var host = settings.Host;
        if ((host.Restarting(now) || (host.Installing(now) && !followed)) && _cache.TimeToAskHost(now))
        {
            try
            {
                host = await _host.ReadAsync(ct);
                if (host.Installing(now) && !followed && host.RunUnit is { } unit)
                {
                    _cache.HostRunLog = (await _matdock.GetHostRunAsync(unit, ct)).Log;
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                _logger.LogDebug(ex, "The upgrade of this computer could not be read for the update screen.");
            }

            settings = (await _config.GetAsync(ct)).Updates;
        }

        return UpdateScreen.Build(new UpdateScreenInput
        {
            NowUtc = now,
            ProcessStartedUtc = _cache.ProcessStartedUtc,
            Version = AppVersion.Current,
            Settings = settings,
            SelfJob = selfJob,
            NightJob = night,
            HostJob = hostJob,
            HostRunLog = _cache.HostRunLog,
        });
    }

    /// <summary>The newest job with <paramref name="title"/>; its log live while it runs, from the database when it ended a short while ago.</summary>
    private async Task<UpdateJobInfo?> LatestAsync(string title, DateTime now, CancellationToken ct)
    {
        var job = await _db.Jobs.AsNoTracking().Where(j => j.Title == title).OrderByDescending(j => j.Id)
            .Select(j => new { j.Id, j.Title, j.Status, j.Error, j.FinishedAt })
            .FirstOrDefaultAsync(ct);
        if (job is null)
        {
            return null;
        }

        string log;
        if (job.Status is JobStatus.Queued or JobStatus.Running)
        {
            log = _logs.Snapshot(job.Id);
        }
        else if (job.FinishedAt is { } finished && now - finished < UpdateScreen.EndShownFor)
        {
            log = await _db.Jobs.AsNoTracking().Where(j => j.Id == job.Id).Select(j => j.Log).FirstAsync(ct);
        }
        else
        {
            log = string.Empty;
        }

        return new UpdateJobInfo(job.Id, job.Title, job.Status, log, job.Error, job.FinishedAt);
    }
}
