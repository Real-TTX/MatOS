using MatOS.Core.Entities;

namespace MatOS.Core.Backups;

/// <summary>
/// One backup, wherever it is kept. <see cref="Id"/> is <c>&lt;engine&gt;:&lt;id in that engine&gt;</c>. A backup of an app holds its volumes (<see cref="Volumes"/>
/// when the engine names them), its compose file and its settings; a backup of one volume (<see cref="Volume"/> set) holds only that volume.
/// </summary>
public sealed record BackupItem(
    string Id,
    string Engine,
    string AppSlug,
    string AppName,
    string CatalogId,
    BackupKind Kind,
    BackupStatus Status,
    DateTime CreatedUtc,
    long SizeBytes,
    int VolumeCount,
    bool Consistent,
    string? Note,
    string? Error,
    string? TargetName = null,
    string? PlanName = null,
    string? Volume = null,
    IReadOnlyList<BackupVolume>? Volumes = null)
{
    /// <summary>A backup of one volume, not of an app.</summary>
    public bool IsVolume => Volume is not null;

    /// <summary>What the backup is of, for the lists: the app's name or the volume's.</summary>
    public string Subject => Volume ?? AppName;

    /// <summary>Its volumes can be restored as copies (new volumes beside the old ones).</summary>
    public bool CanCopy => Status == BackupStatus.Succeeded && (IsVolume || Volumes is { Count: > 0 });
}

/// <summary>A volume inside a backup: <see cref="Id"/> is the engine's id of its archive.</summary>
public sealed record BackupVolume(string Id, string Name, long SizeBytes);

/// <summary>One volume of a backup to restore as a copy: the archive (<see cref="BackupVolumeId"/>), the volume it was, the new volume's name.</summary>
public sealed record VolumeCopy(string BackupVolumeId, string From, string NewName);

/// <summary>Where one backup goes: <see cref="Default"/> (the default target, else this machine), <see cref="ThisMachine"/>, or a target's id.</summary>
public readonly record struct BackupDestination(long? TargetId, bool UseDefault)
{
    public static BackupDestination Default => new(null, true);

    public static BackupDestination ThisMachine => new(null, false);

    public static BackupDestination Target(long id) => new(id, false);

    /// <summary>The value of a form's choice: "" = the default, "0" = this machine, else a target's id.</summary>
    public static BackupDestination Parse(string? value)
        => string.IsNullOrEmpty(value) ? Default : long.TryParse(value, out var id) && id > 0 ? Target(id) : ThisMachine;
}

/// <summary>A backup as a download: the file name and a writer that streams it.</summary>
public sealed record BackupDownload(string FileName, Func<Stream, CancellationToken, Task> WriteToAsync);

/// <summary>
/// Where backups are made and kept. MatDock keeps the backups and plans of the stacks it runs (they are then also visible in MatDock);
/// MatOS's own runner keeps those of the stacks it runs itself.
/// </summary>
public interface IBackupProvider
{
    /// <summary>The engine id: <c>matdock</c> or <c>local</c>.</summary>
    string Engine { get; }

    /// <summary>Can this provider be used right now (MatDock must be installed and answer)?</summary>
    Task<bool> IsAvailableAsync(CancellationToken ct = default);

    Task<List<BackupItem>> ListAsync(CancellationToken ct = default);

    Task<BackupItem?> GetAsync(string id, CancellationToken ct = default);

    /// <summary>Makes a backup; <paramref name="destination"/> is where it is kept (MatOS's own backups always stay on this machine).</summary>
    Task BackupAsync(InstalledApp app, BackupKind kind, bool stopContainers, string? note, BackupDestination destination, Action<string> log, CancellationToken ct = default);

    /// <summary>Puts a backup back where it came from (an app: its volumes and its stack; a volume: into that volume).</summary>
    Task RestoreAsync(string id, bool backupCurrentFirst, Action<string> log, CancellationToken ct = default);

    /// <summary>Restores volumes of a backup as copies: new volumes beside the old ones, the app is not touched.</summary>
    Task RestoreCopiesAsync(string id, IReadOnlyList<VolumeCopy> copies, Action<string> log, CancellationToken ct = default);

    Task DeleteAsync(string id, CancellationToken ct = default);

    Task<BackupDownload?> OpenDownloadAsync(string id, CancellationToken ct = default);

    // ------------------------------------------------------------------ plans

    Task<List<BackupPlan>> ListPlansAsync(CancellationToken ct = default);

    Task<BackupPlan?> GetPlanAsync(string id, CancellationToken ct = default);

    /// <summary>What this provider can run: null when it runs <paramref name="input"/>, else the reason in plain words.</summary>
    Task<string?> CannotRunAsync(PlanInput input, CancellationToken ct = default);

    /// <summary>Saves a plan; <see cref="PlanInput.Id"/> is the id in this provider (without the engine), empty for a new one.</summary>
    Task SavePlanAsync(PlanInput input, CancellationToken ct = default);

    Task DeletePlanAsync(string id, CancellationToken ct = default);

    /// <summary>Runs a plan now (also a paused one) and waits until it is done; false when it was running already.</summary>
    Task<bool> RunPlanAsync(string id, Action<string> log, CancellationToken ct = default);

    /// <summary>Pauses (false) or resumes (true) a plan.</summary>
    Task SetPlanEnabledAsync(string id, bool enabled, CancellationToken ct = default);
}
