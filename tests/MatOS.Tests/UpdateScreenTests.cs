using MatOS.Core.Entities;
using MatOS.Core.Updates;

namespace MatOS.Tests;

/// <summary>
/// The update screen (docs/ARCHITECTURE.md "The update screen"): when it locks, what it shows of a self-update, of the updates of this computer and of a restart,
/// the progress read from Docker's and apt's lines, and how an update ended.
/// </summary>
public class UpdateScreenTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 3, 10, 0, DateTimeKind.Utc);

    private static UpdateJobInfo Job(string title, JobStatus status, string log = "", string? error = null, DateTime? finished = null, long id = 7)
        => new(id, title, status, log, error, finished);

    private static UpdateScreenInput Input(UpdateSettings? settings = null, UpdateJobInfo? self = null, UpdateJobInfo? night = null, UpdateJobInfo? host = null,
        string? runLog = null, DateTime? started = null)
        => new()
        {
            NowUtc = Now,
            ProcessStartedUtc = started ?? Now.AddDays(-1),
            Version = "1.4.7-20261130",
            Settings = settings ?? new UpdateSettings(),
            SelfJob = self,
            NightJob = night,
            HostJob = host,
            HostRunLog = runLog,
        };

    private static string Lines(params string[] lines) => string.Join('\n', lines) + "\n";

    // ------------------------------------------------------------------ nothing runs

    [Fact]
    public void Nothing_running_locks_nothing()
    {
        var view = UpdateScreen.Build(Input());
        Assert.False(view.Active);
        Assert.Null(view.Ended);
    }

    [Fact]
    public void An_update_that_ended_longAgo_tells_nothing()
    {
        var longAgo = Now - UpdateScreen.EndShownFor - TimeSpan.FromMinutes(1);
        var view = UpdateScreen.Build(Input(
            self: Job(AutoUpdate.SelfJobTitle, JobStatus.Failed, error: "x", finished: longAgo),
            host: Job(HostUpdateService.InstallJobTitle, JobStatus.Succeeded, finished: longAgo)));
        Assert.False(view.Active);
        Assert.Null(view.Ended);
    }

    // ------------------------------------------------------------------ MatOS itself

    private const string Pull = """
        ▶ Update MatOS
        MatOS 1.4.6-20261120 runs as matos from ghcr.io/real-ttx/matos:latest.
        Downloading the newest ghcr.io/real-ttx/matos:latest ...
        latest: Pulling from real-ttx/matos
        3f4ca61aafcd: Already exists
        8a1e25ce7c4f: Pulling fs layer
        c2b9f0e4b1aa: Pulling fs layer
        77d0a3e9f2c1: Pulling fs layer
        8a1e25ce7c4f: Downloading
        8a1e25ce7c4f: Download complete
        8a1e25ce7c4f: Pull complete

        """;

    [Fact]
    public void Update_MatOS_locks_from_its_start_and_counts_the_parts_of_the_image()
    {
        var view = UpdateScreen.Build(Input(self: Job(AutoUpdate.SelfJobTitle, JobStatus.Running, Pull)));

        Assert.True(view.Active);
        Assert.Equal(UpdateScreenKind.MatOS, view.Kind);
        Assert.Equal("Updating MatOS", view.Title);
        Assert.Equal("Downloading the new version (2 of 4 parts)", view.Step);
        Assert.Equal(2 + 53 * 2 / 4, view.Percent);
        Assert.Equal(["download", "backup", "restart", "health"], view.Steps.Select(s => s.Id));
        Assert.Equal(UpdateStepState.Running, view.Steps[0].State);
        Assert.Equal(UpdateStepState.Pending, view.Steps[1].State);
        Assert.Equal(UpdateScreen.SelfNote, view.Note);
    }

    [Fact]
    public void A_waiting_update_of_MatOS_says_it_waits()
    {
        var view = UpdateScreen.Build(Input(self: Job(AutoUpdate.SelfJobTitle, JobStatus.Queued)));
        Assert.True(view.Active);
        Assert.Equal("Waiting for the tasks before it to finish", view.Step);
        Assert.Equal(0, view.Percent);
    }

    [Fact]
    public void After_the_download_come_the_backups_with_the_new_version_named()
    {
        var log = Pull + Lines(
            "The running image stays on this machine as ghcr.io/real-ttx/matos:previous.",
            "The new version is 1.4.7-20261130.",
            "The database was copied to /data/self-update/matos-before-update-20261130-031000.db.");
        var view = UpdateScreen.Build(Input(self: Job(AutoUpdate.SelfJobTitle, JobStatus.Running, log)));

        Assert.Equal("Updating MatOS to 1.4.7-20261130", view.Title);
        Assert.Equal("Backing up the database and the data", view.Step);
        Assert.Equal(63, view.Percent);
        Assert.Equal(UpdateStepState.Done, view.Steps[0].State);
        Assert.Equal(UpdateStepState.Running, view.Steps[1].State);
    }

    [Fact]
    public void Reading_the_log_of_a_self_update_finds_every_mark()
    {
        var progress = UpdateScreen.ReadSelf(Pull + Lines(
            "Warning: the running image could not be tagged ghcr.io/real-ttx/matos:previous: no space",
            "The new version is 1.4.7-20261130.",
            "The database was copied to /data/x.db.",
            "The data of MatOS (without the backups of the apps) was backed up to /data/x.tar.gz.",
            "MatOS restarts on the new version in a few seconds. This page comes back once it is up again."));

        Assert.Equal("restart", progress.Stage);
        Assert.Equal(2, progress.LayersDone);
        Assert.Equal(4, progress.LayersTotal);
        Assert.True(progress.BackupDatabase);
        Assert.True(progress.BackupData);
        Assert.False(progress.UpToDate);
        Assert.Equal("1.4.7-20261130", progress.ToVersion);
    }

    [Fact]
    public void A_pull_without_layer_lines_has_no_count()
    {
        var progress = UpdateScreen.ReadSelf("Downloading the newest ghcr.io/real-ttx/matos:latest ...\nlatest: Pulling from real-ttx/matos\n");
        Assert.Equal(0, progress.LayersTotal);
        var view = UpdateScreen.Build(Input(self: Job(AutoUpdate.SelfJobTitle, JobStatus.Running, "Downloading the newest x ...\n")));
        Assert.Equal("Downloading the new version", view.Step);
        Assert.Equal(2, view.Percent);
    }

    [Fact]
    public void A_pending_update_restarts_and_the_new_process_waits_for_the_health_check()
    {
        var settings = new UpdateSettings
        {
            Pending = new SelfUpdatePending { StartedAt = Now.AddMinutes(-1), FromVersion = "1.4.6", ToVersion = "1.4.7" },
        };

        var old = UpdateScreen.Build(Input(settings, started: Now.AddDays(-2)));
        Assert.True(old.Active);
        Assert.Equal("Updating MatOS to 1.4.7", old.Title);
        Assert.Equal("Restarting on the new version", old.Step);
        Assert.Equal("restart", old.Steps.Single(s => s.State == UpdateStepState.Running).Id);

        var fresh = UpdateScreen.Build(Input(settings, started: Now.AddSeconds(-20)));
        Assert.Equal("Checking that the new version runs", fresh.Step);
        Assert.Equal("health", fresh.Steps.Single(s => s.State == UpdateStepState.Running).Id);
        Assert.All(fresh.Steps.Take(3), s => Assert.Equal(UpdateStepState.Done, s.State));
    }

    [Fact]
    public void The_night_locks_for_MatOS_only_when_there_is_something_to_install()
    {
        var apps = Lines("▶ Automatic updates", "--- Matcad", "Matcad is up to date.");
        var quiet = apps + Lines(AutoUpdate.SelfSection, "MatOS 1.4.6 runs as matos from ghcr.io/real-ttx/matos:latest.", "Downloading the newest ghcr.io/real-ttx/matos:latest ...");

        // Not known to be newer: only once the download found one.
        Assert.False(UpdateScreen.Build(Input(night: Job(AutoUpdate.JobTitle, JobStatus.Running, apps))).Active);
        Assert.False(UpdateScreen.Build(Input(night: Job(AutoUpdate.JobTitle, JobStatus.Running, quiet))).Active);
        var found = quiet + Lines("The running image stays on this machine as ghcr.io/real-ttx/matos:previous.");
        var view = UpdateScreen.Build(Input(night: Job(AutoUpdate.JobTitle, JobStatus.Running, found)));
        Assert.True(view.Active);
        Assert.Equal("backup", view.Steps.Single(s => s.State == UpdateStepState.Running).Id);

        // Known to be newer (the check of the day): from the download on.
        var known = new UpdateSettings { Check = new SelfUpdateCheck { Available = true } };
        Assert.True(UpdateScreen.Build(Input(known, night: Job(AutoUpdate.JobTitle, JobStatus.Running, quiet))).Active);
        Assert.False(UpdateScreen.Build(Input(known, night: Job(AutoUpdate.JobTitle, JobStatus.Running, quiet + Lines("MatOS is up to date: there is no newer image.")))).Active);
    }

    [Fact]
    public void The_section_of_the_night_ends_at_the_next_part()
    {
        var log = Lines("▶ Automatic updates", "--- This computer", "Get:1 x", "--- MatOS", "Downloading the newest x ...");
        Assert.Equal("Get:1 x\n", UpdateScreen.Section(log, AutoUpdate.HostSection)!.TrimStart('\n'));
        Assert.Equal("\nDownloading the newest x ...\n", UpdateScreen.Section(log, AutoUpdate.SelfSection));
        Assert.Null(UpdateScreen.Section(Lines("▶ Automatic updates", "--- Matcad"), AutoUpdate.SelfSection));
    }

    // ------------------------------------------------------------------ this computer

    private const string Apt = """
        Hit:1 http://deb.debian.org/debian trixie InRelease
        Get:2 http://security.debian.org/debian-security trixie-security InRelease [43.4 kB]
        Reading package lists...
        Building dependency tree...
        Reading state information...
        Calculating upgrade...
        The following NEW packages will be installed:
          linux-image-6.12.9-amd64
        The following packages will be upgraded:
          docker-ce libssl3 openssl
        3 upgraded, 1 newly installed, 0 to remove and 0 not upgraded.
        Need to get 120 MB of archives.
        Get:1 https://download.docker.com/linux/debian trixie/stable amd64 docker-ce amd64 5:29.9.3-1~debian.13~trixie [21.0 MB]
        Get:2 http://security.debian.org/debian-security trixie-security/main amd64 libssl3t64 amd64 3.5.1-1+deb13u1 [2,410 kB]

        """;

    [Fact]
    public void Reading_apt_finds_the_lists_the_downloads_and_the_packages()
    {
        Assert.Equal("lists", UpdateScreen.ReadHost("Hit:1 http://deb.debian.org/debian trixie InRelease\nReading package lists...\n").Stage);

        var downloading = UpdateScreen.ReadHost(Apt);
        Assert.Equal("download", downloading.Stage);
        Assert.Equal(4, downloading.Total);
        Assert.Equal(2, downloading.Downloaded);

        var installing = UpdateScreen.ReadHost(Apt + Lines(
            "Fetched 120 MB in 9s (13.3 MB/s)",
            "Preparing to unpack .../docker-ce_5%3a29.9.3-1~debian.13~trixie_amd64.deb ...",
            "Unpacking docker-ce (5:29.9.3-1~debian.13~trixie) over (5:29.9.2-1~debian.13~trixie) ...",
            "Unpacking libssl3t64:amd64 (3.5.1-1+deb13u1) over (3.5.0-2) ..."));
        Assert.Equal("install", installing.Stage);
        Assert.Equal(4, installing.Downloaded);
        Assert.Equal(2, installing.Unpacked);
        Assert.Equal("libssl3t64", installing.Package);

        var settingUp = UpdateScreen.ReadHost(Apt + Lines("Unpacking docker-ce (5:29.9.3) over (5:29.9.2) ...", "Setting up docker-ce (5:29.9.3) ..."));
        Assert.Equal("setup", settingUp.Stage);
        Assert.Equal(1, settingUp.SetUp);
        Assert.Equal("docker-ce", settingUp.Package);

        var done = UpdateScreen.ReadHost(Apt + Lines("Setting up a (1) ...", "Setting up b (1) ...", "Setting up c (1) ...", "Setting up d (1) ...", "Processing triggers for man-db (2.13.0-1) ..."));
        Assert.Equal("finish", done.Stage);

        Assert.Equal("finish", UpdateScreen.ReadHost("0 upgraded, 0 newly installed, 0 to remove and 0 not upgraded.\n").Stage);
    }

    [Fact]
    public void Installing_the_updates_of_this_computer_locks_with_the_package_in_plain_words()
    {
        var settings = new UpdateSettings { Host = new HostUpdateState { Pending = 4 } };
        var log = Apt + Lines("Fetched 120 MB in 9s (13.3 MB/s)", "Unpacking docker-ce (5:29.9.3) over (5:29.9.2) ...");
        var view = UpdateScreen.Build(Input(settings, host: Job(HostUpdateService.InstallJobTitle, JobStatus.Running, log)));

        Assert.True(view.Active);
        Assert.Equal(UpdateScreenKind.Host, view.Kind);
        Assert.Equal("Updating this computer (4 updates)", view.Title);
        Assert.Equal("Installing docker-ce (1 of 4)", view.Step);
        Assert.Equal(35 + 30 * 1 / 4, view.Percent);
        Assert.Equal(["lists", "download", "install", "setup", "finish"], view.Steps.Select(s => s.Id));
        Assert.Equal(UpdateScreen.HostNote, view.Note);

        var downloading = UpdateScreen.Build(Input(settings, host: Job(HostUpdateService.InstallJobTitle, JobStatus.Running, Apt)));
        Assert.Equal("Downloading 4 updates (2 of 4)", downloading.Step);
        Assert.Equal(10 + 25 * 2 / 4, downloading.Percent);
    }

    [Fact]
    public void An_upgrade_that_MatOS_lost_with_a_restart_of_Docker_is_read_from_the_host()
    {
        var settings = new UpdateSettings { Host = new HostUpdateState { RunUnit = "matdock-host-update-1", RunStartedAt = Now.AddMinutes(-3) } };
        var interrupted = Job(HostUpdateService.InstallJobTitle, JobStatus.Failed, error: "Interrupted: MatOS was restarted while this job was running.", finished: Now.AddMinutes(-1));
        var view = UpdateScreen.Build(Input(settings, host: interrupted, runLog: Apt + "Setting up docker-ce (5:29.9.3) ...\n"));

        Assert.True(view.Active);
        Assert.Equal("Setting up docker-ce (1 of 4)", view.Step);
    }

    [Fact]
    public void The_night_locks_for_this_computer_once_the_upgrade_runs()
    {
        var night = Lines("▶ Automatic updates", AutoUpdate.HostSection, "Looking for updates of this computer ...") + Apt;
        Assert.False(UpdateScreen.Build(Input(night: Job(AutoUpdate.JobTitle, JobStatus.Running, night))).Active);

        var settings = new UpdateSettings { Host = new HostUpdateState { RunUnit = "u", RunStartedAt = Now.AddMinutes(-1) } };
        var view = UpdateScreen.Build(Input(settings, night: Job(AutoUpdate.JobTitle, JobStatus.Running, night)));
        Assert.True(view.Active);
        Assert.Equal("download", view.Steps.Single(s => s.State == UpdateStepState.Running).Id);
    }

    [Fact]
    public void A_restart_of_this_computer_locks_without_a_value_and_names_the_way_back()
    {
        var asked = new HostUpdateState { Reach = HostReach.Ok, RestartRequestedAt = Now.AddSeconds(-5), RestartPending = true };
        var view = UpdateScreen.Build(Input(new UpdateSettings { Host = asked }));
        Assert.True(view.Active);
        Assert.Equal(UpdateScreenKind.Restart, view.Kind);
        Assert.Null(view.Percent);
        Assert.Equal("restart", view.Steps.Single(s => s.State == UpdateStepState.Running).Id);

        var away = new HostUpdateState { Reach = HostReach.Unavailable, RestartRequestedAt = Now.AddMinutes(-2) };
        var waiting = UpdateScreen.Build(Input(new UpdateSettings { Host = away }));
        Assert.Equal("Waiting for the computer to come back", waiting.Step);
        Assert.Equal("back", waiting.Steps.Single(s => s.State == UpdateStepState.Running).Id);
    }

    // ------------------------------------------------------------------ the end

    [Fact]
    public void The_report_of_the_helper_ends_a_self_update()
    {
        var ok = new UpdateSettings { Last = new SelfUpdateResult { Outcome = SelfUpdateResult.Succeeded, At = Now.AddSeconds(-10), ToVersion = "1.4.7", Message = "MatOS was updated and started." } };
        var end = UpdateScreen.Build(Input(ok)).Ended!;
        Assert.True(end.Success);
        Assert.Equal(UpdateScreenKind.MatOS, end.Kind);
        Assert.Equal("MatOS 1.4.7 is ready", end.Title);

        var back = new UpdateSettings { Last = new SelfUpdateResult { Outcome = SelfUpdateResult.RolledBack, At = Now.AddSeconds(-10), Message = "The new MatOS did not start." } };
        var put = UpdateScreen.Build(Input(back)).Ended!;
        Assert.False(put.Success);
        Assert.Equal("MatOS was put back", put.Title);
        Assert.Equal("/Settings/Updates", put.Link);

        var old = new UpdateSettings { Last = new SelfUpdateResult { Outcome = SelfUpdateResult.Succeeded, At = Now - UpdateScreen.EndShownFor - TimeSpan.FromMinutes(1) } };
        Assert.Null(UpdateScreen.Build(Input(old)).Ended);
    }

    [Fact]
    public void A_failed_job_ends_with_its_reason_and_its_log()
    {
        var failed = Job(AutoUpdate.SelfJobTitle, JobStatus.Failed, Pull, "ghcr.io/real-ttx/matos:latest could not be downloaded.", Now.AddSeconds(-30), id: 42);
        var end = UpdateScreen.Build(Input(self: failed)).Ended!;
        Assert.False(end.Success);
        Assert.Equal("MatOS could not be updated", end.Title);
        Assert.Equal("ghcr.io/real-ttx/matos:latest could not be downloaded.", end.Message);
        Assert.Equal("/Jobs/Details?id=42", end.Link);

        var upToDate = Job(AutoUpdate.SelfJobTitle, JobStatus.Succeeded, Pull + "MatOS is up to date: there is no newer image.\n", finished: Now.AddSeconds(-5));
        Assert.Equal("MatOS is up to date", UpdateScreen.Build(Input(self: upToDate)).Ended!.Title);
    }

    [Fact]
    public void The_end_of_the_updates_of_this_computer_says_when_it_needs_a_restart()
    {
        var settings = new UpdateSettings { Host = new HostUpdateState { RebootRequired = true } };
        var end = UpdateScreen.Build(Input(settings, host: Job(HostUpdateService.InstallJobTitle, JobStatus.Succeeded, finished: Now.AddSeconds(-5)))).Ended!;
        Assert.True(end.Success);
        Assert.Equal(UpdateScreenKind.Host, end.Kind);
        Assert.Contains("needs a restart", end.Message);

        var failed = UpdateScreen.Build(Input(host: Job(HostUpdateService.InstallJobTitle, JobStatus.Failed, error: "Installing the updates failed (apt-get ended with 100).",
            finished: Now.AddSeconds(-5), id: 9))).Ended!;
        Assert.False(failed.Success);
        Assert.Equal("/Jobs/Details?id=9", failed.Link);

        // The night's upgrade (or one whose job was interrupted): the host says how it ended.
        var run = new UpdateSettings { Host = new HostUpdateState { RunUnit = "u", RunStartedAt = Now.AddMinutes(-10), RunFinished = true, RunExitCode = 100 } };
        var fromHost = UpdateScreen.Build(Input(run)).Ended!;
        Assert.False(fromHost.Success);
        Assert.Contains("100", fromHost.Message);
    }

    [Fact]
    public void A_restart_ends_when_MatDock_answers_again()
    {
        var back = new HostUpdateState { Reach = HostReach.Ok, RestartRequestedAt = Now.AddMinutes(-4), RestartPending = false };
        var end = UpdateScreen.Build(Input(new UpdateSettings { Host = back })).Ended!;
        Assert.True(end.Success);
        Assert.Equal(UpdateScreenKind.Restart, end.Kind);

        var silent = new HostUpdateState { Reach = HostReach.Unavailable, RestartRequestedAt = Now - HostUpdateState.RestartWait - TimeSpan.FromMinutes(1) };
        Assert.False(UpdateScreen.Build(Input(new UpdateSettings { Host = silent })).Ended!.Success);
    }

    [Fact]
    public void The_newest_end_is_told()
    {
        var settings = new UpdateSettings
        {
            Last = new SelfUpdateResult { Outcome = SelfUpdateResult.Succeeded, At = Now.AddMinutes(-8) },
            Host = new HostUpdateState { Reach = HostReach.Ok, RestartRequestedAt = Now.AddMinutes(-2) },
        };
        Assert.Equal(UpdateScreenKind.Restart, UpdateScreen.Build(Input(settings)).Ended!.Kind);
    }

    [Fact]
    public void An_update_of_MatOS_comes_before_a_restart_of_the_computer()
    {
        var settings = new UpdateSettings
        {
            Pending = new SelfUpdatePending { StartedAt = Now.AddMinutes(-1) },
            Host = new HostUpdateState { Reach = HostReach.Ok, RestartRequestedAt = Now.AddSeconds(-5), RestartPending = true },
        };
        Assert.Equal(UpdateScreenKind.MatOS, UpdateScreen.Build(Input(settings)).Kind);
    }

    [Fact]
    public void The_version_label_of_an_image_is_read()
    {
        Assert.Equal("1.4.7-20261130", SelfUpdateService.ParseLabel("1.4.7-20261130\n"));
        Assert.Null(SelfUpdateService.ParseLabel("<no value>\n"));
        Assert.Null(SelfUpdateService.ParseLabel(""));
    }
}
