using System.Text.RegularExpressions;
using MatOS.Core.Entities;

namespace MatOS.Core.Updates;

/// <summary>What the update screen is about (<see cref="UpdateScreenView.Kind"/>).</summary>
public static class UpdateScreenKind
{
    /// <summary>MatOS updates itself.</summary>
    public const string MatOS = "matos";

    /// <summary>The updates of this computer's operating system are installed.</summary>
    public const string Host = "host";

    /// <summary>This computer restarts.</summary>
    public const string Restart = "restart";
}

/// <summary>The state of one step of the screen.</summary>
public static class UpdateStepState
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Done = "done";
}

/// <summary>One step of an update as the screen lists it.</summary>
public sealed record UpdateStep(string Id, string Label, string State);

/// <summary>A job of an update as the screen needs it: its log only while it runs, or when it ended a short while ago.</summary>
public sealed record UpdateJobInfo(long Id, string Title, JobStatus Status, string Log, string? Error, DateTime? FinishedAt)
{
    public bool Active => Status is JobStatus.Queued or JobStatus.Running;

    /// <summary>It ended because MatOS restarted under it (<see cref="Jobs.JobRunnerService"/>), not by itself.</summary>
    public bool Interrupted => Status == JobStatus.Failed && Error?.StartsWith("Interrupted", StringComparison.Ordinal) == true;
}

/// <summary>How an update ended: the screen shows it to whoever watched it, then unlocks.</summary>
/// <param name="Link">Where to see what happened (an administrator's page), or null.</param>
public sealed record UpdateEnd(string Kind, bool Success, string Title, string Message, string? Link, DateTime At);

/// <summary>
/// What the update screen shows (docs/ARCHITECTURE.md "The update screen"): while <see cref="Active"/> the screen is locked for every signed-in person, with
/// what is updated, the steps, the current one in plain words and the progress (null: not known, the bar moves without a value).
/// </summary>
public sealed record UpdateScreenView(
    bool Active,
    string? Kind,
    string? Title,
    string? Step,
    int? Percent,
    IReadOnlyList<UpdateStep> Steps,
    string? Note,
    UpdateEnd? Ended)
{
    public static UpdateScreenView Idle(UpdateEnd? ended) => new(false, null, null, null, null, [], null, ended);
}

/// <summary>What the screen is built from: the settings of the updates, the newest job of each kind and the log of the upgrade on the host.</summary>
public sealed class UpdateScreenInput
{
    public DateTime NowUtc { get; init; }

    /// <summary>When this process of MatOS started (UTC): after a self-update it is the new one (or the old one put back).</summary>
    public DateTime ProcessStartedUtc { get; init; }

    /// <summary>The version this MatOS runs.</summary>
    public string Version { get; init; } = string.Empty;

    public UpdateSettings Settings { get; init; } = new();

    /// <summary>The newest *Update MatOS* job.</summary>
    public UpdateJobInfo? SelfJob { get; init; }

    /// <summary>The newest night of the automatic updates.</summary>
    public UpdateJobInfo? NightJob { get; init; }

    /// <summary>The newest *Update this computer* job.</summary>
    public UpdateJobInfo? HostJob { get; init; }

    /// <summary>The log of the upgrade on the host (MatDock), when no job of this MatOS follows it (MatOS restarted with Docker).</summary>
    public string? HostRunLog { get; init; }
}

/// <summary>Where a self-update is, read from its log (<see cref="UpdateScreen.ReadSelf"/>).</summary>
/// <param name="Stage">download, backup or restart.</param>
public sealed record SelfProgress(string Stage, int LayersDone, int LayersTotal, bool BackupDatabase, bool BackupData, bool UpToDate, string? ToVersion);

/// <summary>Where an upgrade of the host is, read from apt's output (<see cref="UpdateScreen.ReadHost"/>).</summary>
/// <param name="Stage">lists, download, install, setup or finish.</param>
/// <param name="Total">The packages apt upgrades and installs (null before it said).</param>
/// <param name="Package">The package it unpacks or sets up now.</param>
public sealed record HostProgress(string Stage, int? Total, int Downloaded, int Unpacked, int SetUp, string? Package);

/// <summary>
/// The rules of the update screen, pure (docs/ARCHITECTURE.md "The update screen"): an update of MatOS itself or of this computer, or a restart of this computer,
/// locks the screen; the steps and the progress come from what the jobs really logged (the download of the image, the copy of the database, the restart, the
/// health check; apt's packages). How it ended is kept a while for whoever watched it.
/// </summary>
public static partial class UpdateScreen
{
    /// <summary>How long the end of an update is told to a screen that watched it.</summary>
    public static readonly TimeSpan EndShownFor = TimeSpan.FromMinutes(15);

    public const string SelfNote = "Your apps keep running. If the new version does not start, the old one is put back with its data.";
    public const string HostNote = "If Docker is among the updates, every app restarts for a moment, MatOS too. The update goes on regardless.";
    public const string RestartNote = "MatOS and every app are away for a few minutes and start again by themselves.";

    public static UpdateScreenView Build(UpdateScreenInput input)
        => SelfView(input) ?? RestartView(input) ?? HostView(input) ?? UpdateScreenView.Idle(LastEnd(input));

    // ------------------------------------------------------------------ MatOS itself

    private static UpdateScreenView? SelfView(UpdateScreenInput input)
    {
        var settings = input.Settings;
        if (settings.Pending is { } pending)
        {
            // The job is over and the helper took over: it stops this MatOS, starts the new one and waits until it is healthy. A process that started after
            // the update began is that new one (or the old one put back) and waits for the helper's report.
            var back = input.ProcessStartedUtc > pending.StartedAt;
            return Self(back ? "health" : "restart", null, pending.ToVersion);
        }

        UpdateJobInfo? job = null;
        string? log = null;
        if (input.SelfJob is { Active: true } self)
        {
            job = self;
            log = self.Log;
        }
        else if (input.NightJob is { Active: true } night && Section(night.Log, AutoUpdate.SelfSection) is { } part && NightLocks(part, settings))
        {
            job = night;
            log = part;
        }

        if (job is null || log is null)
        {
            return null;
        }

        if (job.Status == JobStatus.Queued)
        {
            return Self("download", null, null) with { Step = "Waiting for the tasks before it to finish", Percent = 0 };
        }

        var progress = ReadSelf(log);
        return Self(progress.Stage, progress, progress.ToVersion);
    }

    /// <summary>
    /// The night locks the screen for MatOS only when there is something to install: a newer version was known before (the download begins), or the download
    /// found one. A quiet night locks nothing.
    /// </summary>
    public static bool NightLocks(string selfPart, UpdateSettings settings)
        => settings.Check?.Available == true
            ? selfPart.Contains(SelfUpdateService.DownloadLine, StringComparison.Ordinal) && !selfPart.Contains(SelfUpdateService.UpToDateLine, StringComparison.Ordinal)
            : selfPart.Contains(SelfUpdateService.KeptLine, StringComparison.Ordinal) || selfPart.Contains(SelfUpdateService.KeptWarningLine, StringComparison.Ordinal);

    private static readonly string[] SelfStages = ["download", "backup", "restart", "health"];

    private static UpdateScreenView Self(string stage, SelfProgress? progress, string? toVersion)
    {
        var (step, percent) = stage switch
        {
            "download" when progress is { LayersTotal: > 0 } p => ($"Downloading the new version ({p.LayersDone} of {p.LayersTotal} parts)", 2 + 53 * p.LayersDone / p.LayersTotal),
            "download" => ("Downloading the new version", 2),
            "backup" => ("Backing up the database and the data", 58 + (progress?.BackupDatabase == true ? 5 : 0) + (progress?.BackupData == true ? 5 : 0)),
            "restart" => ("Restarting on the new version", 75),
            _ => ("Checking that the new version runs", 88),
        };
        if (progress?.UpToDate == true)
        {
            (step, percent) = ("MatOS is up to date", 100);
        }

        return new UpdateScreenView(true, UpdateScreenKind.MatOS, toVersion is null ? "Updating MatOS" : $"Updating MatOS to {toVersion}", step, percent,
            Steps(SelfStages, ["Download", "Back up", "Restart", "Check"], stage), SelfNote, null);
    }

    /// <summary>Reads the log of a self-update: the step it is in, the parts of the image downloaded (Docker's lines <c>&lt;layer&gt;: Pull complete</c>), the backups.</summary>
    public static SelfProgress ReadSelf(string log)
    {
        var stage = "download";
        var layers = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool database = false, data = false, upToDate = false;
        string? version = null;
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (LayerRegex().Match(line) is { Success: true } layer)
            {
                var status = layer.Groups[2].Value;
                var done = status.StartsWith("Pull complete", StringComparison.Ordinal) || status.StartsWith("Already exists", StringComparison.Ordinal);
                layers[layer.Groups[1].Value] = (layers.TryGetValue(layer.Groups[1].Value, out var was) && was) || done;
            }
            else if (line.StartsWith(SelfUpdateService.KeptLine, StringComparison.Ordinal) || line.StartsWith(SelfUpdateService.KeptWarningLine, StringComparison.Ordinal))
            {
                stage = "backup";
            }
            else if (line.StartsWith(SelfUpdateService.NewVersionLine, StringComparison.Ordinal))
            {
                version = line[SelfUpdateService.NewVersionLine.Length..].Trim().TrimEnd('.');
            }
            else if (line.StartsWith(SelfUpdateService.DatabaseCopiedLine, StringComparison.Ordinal))
            {
                database = true;
            }
            else if (line.StartsWith(SelfUpdateService.DataArchivedLine, StringComparison.Ordinal))
            {
                data = true;
            }
            else if (line.StartsWith(SelfUpdateService.RestartLine, StringComparison.Ordinal))
            {
                stage = "restart";
            }
            else if (line.StartsWith(SelfUpdateService.UpToDateLine, StringComparison.Ordinal))
            {
                upToDate = true;
            }
        }

        return new SelfProgress(stage, layers.Count(l => l.Value), layers.Count, database, data, upToDate, string.IsNullOrEmpty(version) ? null : version);
    }

    // ------------------------------------------------------------------ this computer

    private static UpdateScreenView? RestartView(UpdateScreenInput input)
    {
        var host = input.Settings.Host;
        if (!host.Restarting(input.NowUtc))
        {
            return null;
        }

        var step = host.Reach == HostReach.Ok ? "The computer restarts in a few seconds" : "Waiting for the computer to come back";
        return new UpdateScreenView(true, UpdateScreenKind.Restart, "Restarting this computer", step, null,
            Steps(["restart", "back"], ["Restart", "Back"], host.Reach == HostReach.Ok ? "restart" : "back"), RestartNote, null);
    }

    private static readonly string[] HostStages = ["lists", "download", "install", "setup", "finish"];

    private static UpdateScreenView? HostView(UpdateScreenInput input)
    {
        var host = input.Settings.Host;
        string? log;
        var queued = false;
        if (input.HostJob is { Active: true } job)
        {
            log = job.Log;
            queued = job.Status == JobStatus.Queued;
        }
        else if (!host.Installing(input.NowUtc))
        {
            return null;
        }
        else if (input.NightJob is { Active: true } night && Section(night.Log, AutoUpdate.HostSection) is { } part)
        {
            log = part;
        }
        else
        {
            log = input.HostRunLog ?? string.Empty;
        }

        var title = host.Pending > 0 ? $"Updating this computer ({(host.Pending == 1 ? "1 update" : $"{host.Pending} updates")})" : "Updating this computer";
        if (queued)
        {
            return new UpdateScreenView(true, UpdateScreenKind.Host, title, "Waiting for the tasks before it to finish", 0,
                Steps(HostStages, HostLabels, "lists"), HostNote, null);
        }

        var p = ReadHost(log);
        var total = Math.Max(p.Total ?? 0, 1);
        var (step, percent) = p.Stage switch
        {
            "download" => (p.Total is { } t ? $"Downloading {Updates(t)} ({Math.Min(p.Downloaded, t)} of {t})" : "Downloading the updates", 10 + 25 * Math.Min(p.Downloaded, total) / total),
            "install" => ($"Installing {p.Package} ({Math.Min(p.Unpacked, total)} of {p.Total})", 35 + 30 * Math.Min(p.Unpacked, total) / total),
            "setup" => ($"Setting up {p.Package} ({Math.Min(p.SetUp, total)} of {p.Total})", 65 + 30 * Math.Min(p.SetUp, total) / total),
            "finish" => ("Finishing the update", 97),
            _ => ("Looking for the newest packages", 3),
        };
        return new UpdateScreenView(true, UpdateScreenKind.Host, title, step, percent, Steps(HostStages, HostLabels, p.Stage), HostNote, null);
    }

    private static readonly string[] HostLabels = ["Prepare", "Download", "Install", "Set up", "Finish"];

    private static string Updates(int n) => n == 1 ? "1 update" : $"{n} updates";

    /// <summary>
    /// Reads apt's output (<c>apt-get update</c>, then the upgrade, as MatDock passes it on): the lists, the summary (<c>12 upgraded, 1 newly installed</c>),
    /// the downloads (<c>Get:3 ...</c>), <c>Unpacking</c> and <c>Setting up</c> of each package.
    /// </summary>
    public static HostProgress ReadHost(string log)
    {
        var stage = "lists";
        int? total = null;
        int downloaded = 0, unpacked = 0, setUp = 0;
        string? package = null;
        foreach (var raw in log.Split('\n'))
        {
            var line = raw.TrimEnd('\r').Trim();
            if (AptSummaryRegex().Match(line) is { Success: true } summary)
            {
                total = int.Parse(summary.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)
                        + int.Parse(summary.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                stage = total > 0 ? "download" : "finish";
            }
            else if (total is not null && AptGetRegex().Match(line) is { Success: true } get)
            {
                downloaded = Math.Max(downloaded, int.Parse(get.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
            }
            else if (total is { } t && line.StartsWith("Fetched ", StringComparison.Ordinal))
            {
                downloaded = t;
            }
            else if (AptPackageRegex().Match(line) is { Success: true } step)
            {
                package = step.Groups[2].Value.Split(':')[0];
                if (step.Groups[1].Value == "Unpacking")
                {
                    unpacked++;
                    stage = "install";
                }
                else
                {
                    setUp++;
                    stage = "setup";
                }
            }
        }

        if (total is > 0 && setUp >= total)
        {
            stage = "finish";
        }

        return new HostProgress(stage, total, downloaded, unpacked, setUp, package);
    }

    // ------------------------------------------------------------------ how it ended

    private static UpdateEnd? LastEnd(UpdateScreenInput input)
    {
        var now = input.NowUtc;
        bool Recent(DateTime? at) => at is { } t && now - t < EndShownFor;
        var settings = input.Settings;
        var host = settings.Host;
        var ends = new List<UpdateEnd>();

        if (settings.Last is { } last && Recent(last.At))
        {
            ends.Add(last.IsSuccess
                ? new UpdateEnd(UpdateScreenKind.MatOS, true, $"MatOS {last.ToVersion ?? input.Version} is ready", last.Message, "/Settings/Updates", last.At)
                : new UpdateEnd(UpdateScreenKind.MatOS, false, last.Outcome == SelfUpdateResult.RolledBack ? "MatOS was put back" : "MatOS could not be updated",
                    last.Message, "/Settings/Updates", last.At));
        }

        if (input.SelfJob is { Active: false, FinishedAt: { } selfEnd } self && Recent(selfEnd) && !self.Interrupted)
        {
            if (self.Status == JobStatus.Failed)
            {
                ends.Add(new UpdateEnd(UpdateScreenKind.MatOS, false, "MatOS could not be updated", self.Error ?? "The update failed.", JobLink(self), selfEnd));
            }
            else if (self.Log.Contains(SelfUpdateService.UpToDateLine, StringComparison.Ordinal))
            {
                ends.Add(new UpdateEnd(UpdateScreenKind.MatOS, true, "MatOS is up to date", "There is no newer version.", JobLink(self), selfEnd));
            }
        }

        if (input.HostJob is { Active: false, FinishedAt: { } hostEnd } job && Recent(hostEnd) && !job.Interrupted)
        {
            ends.Add(job.Status == JobStatus.Succeeded
                ? HostDone(host, JobLink(job), hostEnd)
                : new UpdateEnd(UpdateScreenKind.Host, false, "This computer could not be updated", job.Error ?? "The update failed.", JobLink(job), hostEnd));
        }
        else if (host is { RunUnit: not null, RunFinished: true, RunStartedAt: { } started } && now - started < HostUpdateState.RunWait + EndShownFor)
        {
            // The upgrade of the night, or one whose job MatOS lost when Docker restarted it: the host says how it ended.
            ends.Add(host.RunExitCode == 0
                ? HostDone(host, "/Settings/Updates", started)
                : new UpdateEnd(UpdateScreenKind.Host, false, "This computer could not be updated",
                    host.RunExitCode is { } code ? $"Installing the updates failed (apt-get ended with {code})." : "The updates did not report back.", "/Settings/Updates", started));
        }

        if (host.RestartRequestedAt is { } asked && now - asked < HostUpdateState.RestartWait + EndShownFor && !host.Restarting(now))
        {
            ends.Add(host.Reach == HostReach.Ok
                ? new UpdateEnd(UpdateScreenKind.Restart, true, "This computer was restarted", "MatOS and the apps run again.", null, asked)
                : new UpdateEnd(UpdateScreenKind.Restart, false, "This computer is back, MatDock is not",
                    "MatOS runs again, but MatDock does not answer yet; the apps may still be starting.", "/Settings/Updates", asked));
        }

        return ends.OrderByDescending(e => e.At).FirstOrDefault();
    }

    private static UpdateEnd HostDone(HostUpdateState host, string link, DateTime at)
        => new(UpdateScreenKind.Host, true, "This computer is up to date",
            host.RebootRequired ? "The updates are installed. It needs a restart to finish: Settings, Updates restarts it." : "The updates are installed.", link, at);

    private static string JobLink(UpdateJobInfo job) => $"/Jobs/Details?id={job.Id}";

    // ------------------------------------------------------------------ helpers

    /// <summary>The part of the night's log from its last line <paramref name="marker"/> to the next part (<c>--- </c>), or null when it did not get there.</summary>
    public static string? Section(string log, string marker)
    {
        var start = log.LastIndexOf(marker + "\n", StringComparison.Ordinal);
        if (start < 0)
        {
            if (!log.EndsWith(marker, StringComparison.Ordinal))
            {
                return null;
            }

            start = log.Length - marker.Length;
        }

        var from = start + marker.Length;
        var next = log.IndexOf("\n--- ", from, StringComparison.Ordinal);
        return next < 0 ? log[from..] : log[from..(next + 1)];
    }

    /// <summary>
    /// Of the night (<see cref="AutoUpdate.JobTitle"/>) and *Update all* (<see cref="UpdateAll.JobTitle"/>), both with the parts this computer and MatOS: the one
    /// that runs; else the one that waits (it runs next); else the newer of the two. A job that waits behind a running one is never taken for it: the screen
    /// would read an empty log and miss the restart of the one that runs.
    /// </summary>
    public static UpdateJobInfo? Sequence(UpdateJobInfo? night, UpdateJobInfo? all)
    {
        if (night is null || all is null)
        {
            return night ?? all;
        }

        static int Rank(UpdateJobInfo job) => job.Status switch { JobStatus.Running => 0, JobStatus.Queued => 1, _ => 2 };
        var (n, a) = (Rank(night), Rank(all));
        if (n != a)
        {
            return n < a ? night : all;
        }

        return night.Id > all.Id ? night : all;
    }

    /// <summary>The steps with the one <paramref name="current"/> running, those before it done.</summary>
    private static List<UpdateStep> Steps(string[] ids, string[] labels, string current)
    {
        var index = Array.IndexOf(ids, current);
        return ids.Select((id, i) => new UpdateStep(id, labels[i],
            i < index ? UpdateStepState.Done : i == index ? UpdateStepState.Running : UpdateStepState.Pending)).ToList();
    }

    [GeneratedRegex(@"^([0-9a-f]{12}): (.+)$")]
    private static partial Regex LayerRegex();

    [GeneratedRegex(@"^(\d+) upgraded, (\d+) newly installed")]
    private static partial Regex AptSummaryRegex();

    [GeneratedRegex(@"^Get:(\d+) ")]
    private static partial Regex AptGetRegex();

    [GeneratedRegex(@"^(Unpacking|Setting up) (\S+)")]
    private static partial Regex AptPackageRegex();
}
