using System.Formats.Tar;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Backups;

/// <summary>MatOS's own backups (folders on the data volume, rows in SQLite) for the stacks that MatOS runs itself.</summary>
public sealed class LocalBackupProvider : IBackupProvider
{
    private readonly MatOSDbContext _db;
    private readonly BackupService _backups;
    private readonly ILogger<LocalBackupProvider> _logger;

    public LocalBackupProvider(MatOSDbContext db, BackupService backups, ILogger<LocalBackupProvider> logger)
    {
        _logger = logger;
        _db = db;
        _backups = backups;
    }

    public string Engine => "local";

    public Task<bool> IsAvailableAsync(CancellationToken ct = default) => Task.FromResult(true);

    public async Task<List<BackupItem>> ListAsync(CancellationToken ct = default)
        => (await _db.Backups.AsNoTracking().OrderByDescending(b => b.Id).ToListAsync(ct)).Select(ToItem).ToList();

    public async Task<BackupItem?> GetAsync(string id, CancellationToken ct = default)
    {
        var backup = long.TryParse(id, out var key) ? await _db.Backups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == key, ct) : null;
        return backup is null ? null : ToItem(backup);
    }

    public Task BackupAsync(InstalledApp app, BackupKind kind, bool stopContainers, string? note, BackupDestination destination, Action<string> log, CancellationToken ct = default)
        => _backups.RunBackupAsync(app, kind, stopContainers, note, log, ct);

    public Task RestoreAsync(string id, bool backupCurrentFirst, Action<string> log, CancellationToken ct = default)
        => _backups.RestoreAsync(long.Parse(id), backupCurrentFirst, log, ct);

    /// <summary>MatOS's own backups are folders of files: a copy into a new volume is the engine's work.</summary>
    public Task RestoreCopiesAsync(string id, IReadOnlyList<VolumeCopy> copies, Action<string> log, CancellationToken ct = default)
        => throw new InvalidOperationException("This backup can only be put back where it was.");

    public Task DeleteAsync(string id, CancellationToken ct = default)
        => long.TryParse(id, out var key) ? _backups.DeleteAsync(key, ct) : Task.CompletedTask;

    public async Task<BackupDownload?> OpenDownloadAsync(string id, CancellationToken ct = default)
    {
        var backup = long.TryParse(id, out var key)
            ? await _db.Backups.AsNoTracking().FirstOrDefaultAsync(b => b.Id == key && b.Status == BackupStatus.Succeeded, ct)
            : null;
        if (backup is null || !Directory.Exists(_backups.FolderOf(backup)))
        {
            return null;
        }

        var folder = _backups.FolderOf(backup);
        var prefix = $"{backup.AppSlug}-{backup.Folder}";
        return new BackupDownload($"{prefix}.tar", async (output, token) =>
        {
            await using var writer = new TarWriter(output, leaveOpen: true);
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                await writer.WriteEntryAsync(file, $"{prefix}/{Path.GetRelativePath(folder, file).Replace('\\', '/')}", token);
            }
        });
    }

    // ------------------------------------------------------------------ plans (the schedules of MatOS's own runner)

    public async Task<List<BackupPlan>> ListPlansAsync(CancellationToken ct = default)
    {
        var slugs = await _db.InstalledApps.AsNoTracking().ToDictionaryAsync(a => a.Id, a => a.Slug, ct);
        return (await _db.BackupSchedules.AsNoTracking().OrderBy(s => s.Name).ToListAsync(ct))
            .Select(s => ToPlan(s, s.AppId is { } appId ? slugs.GetValueOrDefault(appId) : null, DateTime.Now))
            .ToList();
    }

    public async Task<BackupPlan?> GetPlanAsync(string id, CancellationToken ct = default)
        => (await ListPlansAsync(ct)).FirstOrDefault(p => p.Id == $"local:{id}");

    public Task<string?> CannotRunAsync(PlanInput input, CancellationToken ct = default) => Task.FromResult(CannotRun(input));

    /// <summary>MatOS's own runner backs up one app or all apps it runs itself, every day or week, to this machine, keeping the last N.</summary>
    public static string? CannotRun(PlanInput input)
    {
        if (input.What.Volumes.Count > 0 || (!input.What.AllApps && input.What.Apps.Count != 1))
        {
            return "Without the backup engine a plan backs up one app or all apps, not volumes.";
        }

        if (input.When.Repeat is not (PlanRepeat.Daily or PlanRepeat.Weekly))
        {
            return "Without the backup engine a plan runs every day or every week.";
        }

        if (input.Keep.Tiered || input.Keep.Last <= 0)
        {
            return "Without the backup engine a plan keeps the last N backups.";
        }

        return input.TargetId is not null ? "Without the backup engine the backups stay on this machine." : null;
    }

    public async Task SavePlanAsync(PlanInput input, CancellationToken ct = default)
    {
        if (CannotRun(input) is { } reason)
        {
            throw new InvalidOperationException(reason);
        }

        BackupSchedule schedule;
        if (long.TryParse(input.Id, out var key))
        {
            schedule = await _db.BackupSchedules.FirstOrDefaultAsync(s => s.Id == key, ct)
                ?? throw new InvalidOperationException("The plan does not exist (any more).");
        }
        else
        {
            schedule = new BackupSchedule();
            _db.BackupSchedules.Add(schedule);
        }

        var slug = input.What.AllApps ? null : input.What.Apps[0];
        schedule.Name = input.Name.Trim();
        schedule.AppId = slug is null ? null : (await _db.InstalledApps.FirstOrDefaultAsync(a => a.Slug == slug, ct))?.Id;
        schedule.Frequency = input.When.Repeat == PlanRepeat.Weekly ? BackupFrequency.Weekly : BackupFrequency.Daily;
        schedule.MinuteOfDay = LocalMinute(input.When);
        schedule.Weekday = input.When.Weekday;
        schedule.Retention = input.Keep.Last;
        schedule.StopContainers = input.StopApps;
        schedule.Enabled = input.Enabled;
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeletePlanAsync(string id, CancellationToken ct = default)
    {
        var schedule = long.TryParse(id, out var key) ? await _db.BackupSchedules.FirstOrDefaultAsync(s => s.Id == key, ct) : null;
        if (schedule is not null)
        {
            _db.BackupSchedules.Remove(schedule);
            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>Backs up every app of the plan now, one after the other, with its retention; the result goes onto the plan.</summary>
    public async Task<bool> RunPlanAsync(string id, Action<string> log, CancellationToken ct = default)
    {
        var schedule = (long.TryParse(id, out var key) ? await _db.BackupSchedules.FirstOrDefaultAsync(s => s.Id == key, ct) : null)
            ?? throw new InvalidOperationException("The plan does not exist (any more).");
        var apps = await _db.InstalledApps
            .Where(a => a.Lifecycle == AppLifecycle.Installed && a.Engine == "local" && (schedule.AppId == null || a.Id == schedule.AppId))
            .ToListAsync(ct);
        var failed = new List<string>();
        foreach (var app in apps)
        {
            try
            {
                await _backups.RunBackupAsync(app, BackupKind.Scheduled, schedule.StopContainers, $"Plan '{schedule.Name}'", log, ct);
                await _backups.ApplyRetentionAsync(app.Slug, schedule.Retention, log, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "The backup plan {Plan} could not back up {App}", schedule.Name, app.Slug);
                log($"{app.Name}: {ex.Message}");
                failed.Add($"{app.Name} failed: {ex.Message}");
            }
        }

        schedule.LastRunAt = DateTime.UtcNow;
        schedule.LastStatus = apps.Count == 0 ? $"{DateTime.Now:g}: no app to back up."
            : failed.Count == 0 ? $"{DateTime.Now:g}: {apps.Count} app(s) backed up."
            : $"{DateTime.Now:g}: {string.Join("; ", failed)}";
        await _db.SaveChangesAsync(CancellationToken.None);
        if (failed.Count > 0)
        {
            throw new InvalidOperationException(string.Join("; ", failed));
        }

        return true;
    }

    public async Task SetPlanEnabledAsync(string id, bool enabled, CancellationToken ct = default)
    {
        var schedule = long.TryParse(id, out var key) ? await _db.BackupSchedules.FirstOrDefaultAsync(s => s.Id == key, ct) : null;
        if (schedule is not null)
        {
            schedule.Enabled = enabled;
            await _db.SaveChangesAsync(ct);
        }
    }

    /// <summary>MatOS's runner keeps the time of day of the host; a plan of another zone is turned into it with today's offset.</summary>
    public static int LocalMinute(PlanWhen when)
    {
        var zone = when.IsUtc ? TimeZoneInfo.Utc : TimeZoneInfo.TryFindSystemTimeZoneById(when.TimeZone!, out var found) ? found : TimeZoneInfo.Local;
        if (zone.Id == TimeZoneInfo.Local.Id)
        {
            return when.MinuteOfDay;
        }

        var there = DateTime.SpecifyKind(DateTime.Today.AddMinutes(when.MinuteOfDay), DateTimeKind.Unspecified);
        return (int)TimeZoneInfo.ConvertTime(there, zone, TimeZoneInfo.Local).TimeOfDay.TotalMinutes;
    }

    public static BackupItem ToItem(Backup b) => new(
        $"local:{b.Id}", "local", b.AppSlug, b.AppName, b.CatalogId, b.Kind, b.Status, b.CreateDate, b.SizeBytes, b.VolumeCount, b.Consistent, b.Note, b.Error,
        PlanName: b.Kind == BackupKind.Scheduled ? PlanOfNote(b.Note) : null);

    /// <summary>
    /// The plan a scheduled backup of MatOS's own runner was made by: the runner writes it into the note, <c>Plan '&lt;name&gt;'</c> (its plans) or
    /// <c>Schedule '&lt;name&gt;'</c> (the job of an older MatOS). Null for any other note.
    /// </summary>
    public static string? PlanOfNote(string? note)
    {
        foreach (var prefix in new[] { "Plan '", "Schedule '" })
        {
            if (note is not null && note.StartsWith(prefix, StringComparison.Ordinal) && note.EndsWith('\'') && note.Length > prefix.Length + 1)
            {
                return note[prefix.Length..^1];
            }
        }

        return null;
    }

    /// <summary>A schedule of MatOS's own runner as a plan (an older MatOS made them the same way): the time of the host, the last N, this machine.</summary>
    public static BackupPlan ToPlan(BackupSchedule s, string? slug, DateTime now)
    {
        var zone = TimeZoneInfo.Local.Id is "UTC" or "Etc/UTC" ? null : TimeZoneInfo.Local.Id;
        var when = new PlanWhen(s.Frequency == BackupFrequency.Weekly ? PlanRepeat.Weekly : PlanRepeat.Daily, s.MinuteOfDay, s.Weekday, TimeZone: zone);
        var failed = s.LastStatus?.Contains("failed", StringComparison.OrdinalIgnoreCase) == true;
        return new BackupPlan(
            $"local:{s.Id}",
            "local",
            s.Name,
            new PlanWhat(s.AppId is null, slug is null ? [] : [slug], []),
            when,
            PlanKeep.LastOf(s.Retention),
            null,
            s.StopContainers,
            s.Enabled,
            true,
            s.LastRunAt is { } at ? new PlanRun(DateTime.SpecifyKind(at, DateTimeKind.Utc), !failed, null, s.LastStatus) : null,
            s.Enabled ? DateTime.SpecifyKind(BackupScheduleCalculator.NextOccurrence(s, now), DateTimeKind.Local).ToUniversalTime() : null,
            false);
    }
}
