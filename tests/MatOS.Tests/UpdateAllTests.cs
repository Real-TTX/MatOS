using MatOS.Core.Entities;
using MatOS.Core.Updates;

namespace MatOS.Tests;

/// <summary>
/// Settings, Updates as one page (docs/ARCHITECTURE.md "Settings, Updates"): an Update of any single app, Update all in its safe order (the apps, this computer,
/// MatOS last), the state of each block in one word, and the parts of Update all read by the progress and the update screen.
/// </summary>
public class UpdateAllTests
{
    private static readonly DateTime Now = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    private static readonly UpdateBadge Ok = new(UpdateBadges.UpToDate, "Up to date", "ok");

    private static AppUpdateState Found(params string[] services)
        => new() { CheckedAt = Now, Source = "matdock", Items = services.Select(s => new AppUpdateItem(s, $"x/{s}:latest", "sha256:1", AppUpdateKind.Image)).ToList() };

    private static HostUpdateState Host(int pending = 0, bool reboot = false, bool apt = true, string reach = HostReach.Ok)
        => new() { Reach = reach, Supported = true, Apt = apt, CheckedAt = Now, Pending = pending, RebootRequired = reboot };

    // ------------------------------------------------------------------ the single app (the bug: "Einzelne Apps kann man nicht updaten")

    [Fact]
    public void Update_takes_any_installed_app_whatever_its_last_look_found()
    {
        // Before, Settings, Updates offered an update only to the apps whose last look had found something (and that were not off): an app that looked up to
        // date, could not be checked or was set to off had no Update at all. Now every installed app asked for is taken.
        long[] installed = [1, 2, 3, 9];
        var settings = new UpdateSettings { Mode = UpdateMode.Apps };
        settings.Apps["1"] = new AppUpdateState { CheckedAt = Now, Problems = ["matdock: The image is private."] }; // could not check
        settings.Apps["3"] = new AppUpdateState { CheckedAt = Now }; // up to date
        settings.AppPolicies["9"] = AppUpdatePolicy.Off;
        Assert.Empty(AppUpdateRules.Waiting(settings, installed)); // what the page used to offer

        foreach (var id in installed)
        {
            var (take, busy) = AppUpdateRules.Request(installed, [id], new HashSet<long>());
            Assert.Equal([id], take);
            Assert.Empty(busy);
        }
    }

    [Fact]
    public void Update_keeps_the_order_of_the_night_and_leaves_out_what_updates_already()
    {
        var (take, busy) = AppUpdateRules.Request([1, 2, 5, 9], [9, 5, 1, 77], new HashSet<long> { 5 });
        Assert.Equal([1, 9], take); // engines first, as installed; 77 is not installed
        Assert.Equal([5], busy);
    }

    // ------------------------------------------------------------------ Update all

    [Fact]
    public void Update_all_takes_the_waiting_apps_this_computer_and_MatOS()
    {
        var settings = new UpdateSettings
        {
            Mode = UpdateMode.Apps,
            Check = new SelfUpdateCheck { CheckedAt = Now, Available = true },
            Host = Host(pending: 12),
        };
        settings.Apps["2"] = Found("web", "db");
        settings.Apps["9"] = Found("web");
        settings.Apps["4"] = new AppUpdateState { CheckedAt = Now };
        settings.Apps["7"] = Found("web");
        settings.AppPolicies["7"] = AppUpdatePolicy.Off; // off is about the night: what a look found is shown and taken all the same

        var plan = UpdateAll.Plan(new UpdateAllInput { Installed = [1, 2, 4, 7, 9], Settings = settings });

        Assert.Equal([2, 7, 9], plan.Apps);
        Assert.True(plan.Host);
        Assert.Equal(12, plan.HostPending);
        Assert.True(plan.Self);
        Assert.Equal(5, plan.Count);
        Assert.True(plan.LocksScreen);
        Assert.Equal(("5 updates available", "accent"), (UpdateAll.Headline(plan, Ok, Ok, Ok).Text, UpdateAll.Headline(plan, Ok, Ok, Ok).Tone));
        Assert.Equal("3 apps, this computer (12 updates), MatOS", UpdateAll.Parts(plan));
    }

    [Fact]
    public void Update_all_asks_in_the_order_it_works_apps_then_this_computer_then_MatOS()
    {
        var plan = new UpdateAllPlan([2, 9], true, 3, false, true);
        var text = UpdateAll.Confirm(plan, backupFirst: true);

        var apps = text.IndexOf("the 2 apps, each backed up first when it has something new", StringComparison.Ordinal);
        var host = text.IndexOf("this computer", StringComparison.Ordinal);
        var self = text.IndexOf("MatOS itself", StringComparison.Ordinal);
        Assert.True(apps > 0 && host > apps && self > host, text);
        Assert.Contains("First the 2 apps", text, StringComparison.Ordinal);
        Assert.Contains("last MatOS itself", text, StringComparison.Ordinal);
        Assert.Contains("every app restarts for a moment", text, StringComparison.Ordinal);
        // a restart the updates may need is never predicted as certain, and never done
        Assert.Contains("If its updates need a restart, Update all does not do it: that stays your click", text, StringComparison.Ordinal);
        Assert.Contains("needs a restart already", UpdateAll.Confirm(plan with { HostRestart = true }, backupFirst: true), StringComparison.Ordinal);

        Assert.Equal("Update everything that waits? The app.", UpdateAll.Confirm(new UpdateAllPlan([2], false, 0, false, false), backupFirst: false));
        // a restart that is needed already, while this computer is not part of the plan: not said in the question (the summary says it)
        Assert.Equal("Update everything that waits? The app.", UpdateAll.Confirm(new UpdateAllPlan([2], false, 0, true, false), backupFirst: false));
        Assert.Contains("The 2 apps (1 of them could not be checked)", UpdateAll.Confirm(new UpdateAllPlan([2, 9], false, 0, false, false) { Unsure = 1 }, false), StringComparison.Ordinal);
    }

    [Fact]
    public void Update_all_takes_the_apps_the_look_could_not_check_as_the_night_does()
    {
        // MatDock, MatIdentity and MatSMTP on a private image: the look cannot compare them, the night updates them anyway, and so does Update all.
        var settings = new UpdateSettings { Mode = UpdateMode.Apps };
        settings.Apps["1"] = new AppUpdateState { CheckedAt = Now, Problems = ["matdock: The image is private: the registry wants a sign-in."] };
        settings.Apps["2"] = new AppUpdateState { CheckedAt = Now }; // up to date
        settings.Apps["3"] = Found("web");
        settings.Apps["4"] = new AppUpdateState { CheckedAt = Now, Problems = ["x"] };
        settings.AppPolicies["4"] = AppUpdatePolicy.Off; // off and unsure: left alone
        var plan = UpdateAll.Plan(new UpdateAllInput { Installed = [1, 2, 3, 4, 5], Settings = settings });

        Assert.Equal([1, 3], plan.Apps);
        Assert.Equal(1, plan.Unsure);
        Assert.Equal(2, plan.Count); // the button: Update all (2)
        Assert.Equal(1, plan.Updates); // the headline counts what is known to be new
        Assert.Equal("2 apps (1 could not be checked)", UpdateAll.Parts(plan));
        Assert.Equal("1 update available", UpdateAll.Headline(plan, Ok, Ok, Ok).Text);

        // only unsure apps: Update all is still offered, the headline says why
        settings.Apps.Remove("3");
        var unsure = UpdateAll.Plan(new UpdateAllInput { Installed = [1, 2, 3], Settings = settings });
        Assert.False(unsure.Empty);
        Assert.Equal(("Not everything could be checked", "warn"), (UpdateAll.Headline(unsure, Ok, Ok, Ok).Text, UpdateAll.Headline(unsure, Ok, Ok, Ok).Tone));
        Assert.Contains("Update all updates it anyway", Assert.Single(UpdateAll.Notes(unsure, Ok, Ok, 0, 1, null)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_headline_never_says_up_to_date_over_a_block_that_says_otherwise()
    {
        var empty = new UpdateAllPlan([], false, 0, false, false);
        UpdateBadge B(string key, string label = "") => new(key, label, string.Empty);
        Assert.Equal(("Everything is up to date", "ok"), Pair(UpdateAll.Headline(empty, Ok, Ok, Ok)));
        Assert.Equal("An update did not work", UpdateAll.Headline(empty, Ok, Ok, B(UpdateBadges.Failed)).Text);
        Assert.Equal("Not everything could be checked", UpdateAll.Headline(empty, B(UpdateBadges.Unsure), Ok, Ok).Text);
        Assert.Equal("This computer needs a restart", UpdateAll.Headline(empty, Ok, B(UpdateBadges.Restart), Ok).Text);
        Assert.Equal("Not checked yet", UpdateAll.Headline(empty, Ok, Ok, B(UpdateBadges.Unknown)).Text);
        Assert.Equal("MatOS and your apps are up to date", UpdateAll.Headline(empty, Ok, B(UpdateBadges.Unavailable), Ok).Text);

        // the lines under it say what and where
        var notes = UpdateAll.Notes(empty, B(UpdateBadges.Failed, "Put back"), B(UpdateBadges.Unavailable), failedApps: 2, unsureApps: 0,
            hostReason: UpdateBadges.HostReason(Host(reach: HostReach.Outdated)));
        Assert.Equal(3, notes.Count);
        Assert.StartsWith("The last updates of 2 apps did not work", notes[0], StringComparison.Ordinal);
        Assert.Contains("(put back)", notes[1], StringComparison.Ordinal);
        Assert.Contains("engines are up to date", notes[2], StringComparison.Ordinal);
        Assert.Empty(UpdateAll.Notes(empty, Ok, Ok, 0, 0, null));
        static (string, string) Pair(UpdateHeadline h) => (h.Text, h.Tone);
    }

    [Fact]
    public void Update_all_takes_this_computer_only_when_MatOS_can_update_it_unattended()
    {
        UpdateAllPlan Plan(HostUpdateState host, bool busy = false)
            => UpdateAll.Plan(new UpdateAllInput { Settings = new UpdateSettings { Host = host }, HostBusy = busy });

        Assert.True(Plan(Host(pending: 2)).Host);
        Assert.False(Plan(Host(pending: 0)).Host); // nothing waits
        Assert.False(Plan(Host(pending: 2, apt: false)).Host); // not Debian or Ubuntu
        Assert.False(Plan(Host(pending: 2, reach: HostReach.Outdated)).Host); // the engines are too old
        Assert.False(Plan(Host(pending: 2), busy: true).Host); // a check or an install runs
        var failedCheck = Host(pending: 2);
        failedCheck.Error = "apt-get update failed";
        Assert.False(Plan(failedCheck).Host);

        // A restart is never done by Update all, but said.
        var reboot = Plan(Host(pending: 0, reboot: true));
        Assert.False(reboot.Host);
        Assert.True(reboot.HostRestart);
        Assert.True(reboot.Empty);
    }

    [Fact]
    public void Update_all_leaves_out_MatOS_while_it_updates_itself_and_apps_that_update_already()
    {
        var settings = new UpdateSettings { Check = new SelfUpdateCheck { CheckedAt = Now, Available = true } };
        settings.Apps["2"] = Found("web");
        settings.Apps["3"] = Found("web");

        Assert.False(UpdateAll.Plan(new UpdateAllInput { Installed = [2, 3], Settings = settings, SelfBusy = true }).Self);
        settings.Pending = new SelfUpdatePending { StartedAt = Now };
        Assert.False(UpdateAll.Plan(new UpdateAllInput { Installed = [2, 3], Settings = settings }).Self);
        Assert.Equal([3], UpdateAll.Plan(new UpdateAllInput { Installed = [2, 3], Settings = settings, BusyApps = new HashSet<long> { 2 } }).Apps);
    }

    [Fact]
    public void Nothing_waits_says_everything_is_up_to_date()
    {
        var plan = UpdateAll.Plan(new UpdateAllInput { Installed = [1, 2], Settings = new UpdateSettings { Host = Host() } });
        Assert.True(plan.Empty);
        Assert.False(plan.LocksScreen);
        Assert.Equal("Everything is up to date", UpdateAll.Headline(plan, Ok, Ok, Ok).Text);
        Assert.Null(UpdateAll.Parts(plan));
        Assert.Equal("1 update available", UpdateAll.Headline(new UpdateAllPlan([4], false, 0, false, false), Ok, Ok, Ok).Text);
    }

    [Fact]
    public void The_parts_of_Update_all_are_read_from_its_log_and_are_not_apps()
    {
        const string log = "Apps to update: 2.\n--- MatDock\nok\n--- MatDrive\nok\n" + AutoUpdate.HostSection + "\nReading the lists\n" + AutoUpdate.SelfSection + "\nPulling\n";
        Assert.Equal("apps", UpdateAll.Phase("Apps to update: 2.\n--- MatDock\n"));
        Assert.Equal("host", UpdateAll.Phase(log[..log.IndexOf(AutoUpdate.SelfSection, StringComparison.Ordinal)]));
        Assert.Equal("matos", UpdateAll.Phase(log));

        // the sections of this computer and MatOS are not counted as apps (the bar of the apps stays at 2)
        Assert.Equal((1, 2, "MatDrive"), AppUpdateRules.Progress(log));
    }

    [Fact]
    public void The_update_screen_follows_Update_all_like_the_night()
    {
        var night = new UpdateJobInfo(5, AutoUpdate.JobTitle, JobStatus.Succeeded, string.Empty, null, Now);
        var all = new UpdateJobInfo(9, UpdateAll.JobTitle, JobStatus.Running, AutoUpdate.SelfSection + "\n", null, null);
        Assert.Same(all, UpdateScreen.Sequence(night, all));
        Assert.Equal(night.Id, UpdateScreen.Sequence(night with { Status = JobStatus.Running }, all with { Status = JobStatus.Succeeded })!.Id);
        Assert.Same(all, UpdateScreen.Sequence(null, all));
        Assert.Equal(all.Id, UpdateScreen.Sequence(night, all with { Status = JobStatus.Failed })!.Id); // neither runs: the newer
        // the night queued (newer) behind a running Update all: the screen follows the one that runs, not the empty log of the one that waits
        Assert.Same(all, UpdateScreen.Sequence(night with { Id = 12, Status = JobStatus.Queued }, all));
        Assert.Equal(12, UpdateScreen.Sequence(night with { Id = 12, Status = JobStatus.Queued }, all with { Status = JobStatus.Succeeded })!.Id);

        // Update all with a newer MatOS locks the screen once the download begins, as the night does.
        var settings = new UpdateSettings { Check = new SelfUpdateCheck { CheckedAt = Now, Available = true } };
        var view = UpdateScreen.Build(new UpdateScreenInput
        {
            NowUtc = Now,
            ProcessStartedUtc = Now.AddHours(-1),
            Settings = settings,
            NightJob = UpdateScreen.Sequence(night, all with { Log = AutoUpdate.SelfSection + "\n" + SelfUpdateService.DownloadLine + " ghcr.io/real-ttx/matos:latest\n" }),
        });
        Assert.True(view.Active);
        Assert.Equal(UpdateScreenKind.MatOS, view.Kind);
    }

    // ------------------------------------------------------------------ the states of the blocks

    [Fact]
    public void An_app_says_where_it_is_in_one_word()
    {
        var off = AppUpdatePolicy.Off;
        var auto = AppUpdatePolicy.Auto;
        Assert.Equal(UpdateBadges.Updating, UpdateBadges.ForApp(Found("web"), auto, updating: true, queued: false, checking: true).Key);
        Assert.Equal(UpdateBadges.Queued, UpdateBadges.ForApp(null, off, updating: false, queued: true, checking: false).Key);
        Assert.Equal(UpdateBadges.Checking, UpdateBadges.ForApp(null, auto, false, false, checking: true).Key);
        Assert.Equal("In line", UpdateBadges.ForApp(null, auto, updating: false, queued: true, checking: false).Label);
        Assert.Equal(UpdateBadges.Checking, UpdateBadges.ForApp(null, off, false, false, checking: true).Key); // Check this app looks at an app set to off too
        Assert.Equal((UpdateBadges.Off, "Not looked for"), Pair(UpdateBadges.ForApp(null, off, false, false, false))); // off and never looked at
        Assert.Equal(UpdateBadges.Failed, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now, UpdateOk = false }, auto, false, false, false).Key);
        Assert.Equal(UpdateBadges.Unknown, UpdateBadges.ForApp(null, auto, false, false, false).Key);
        var two = UpdateBadges.ForApp(Found("web", "db"), auto, false, false, false);
        Assert.Equal((UpdateBadges.Waiting, "2 updates", "accent"), (two.Key, two.Label, two.Tone));
        Assert.Equal(UpdateBadges.Unsure, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now, Problems = ["x"] }, auto, false, false, false).Key);
        Assert.Equal(UpdateBadges.UpToDate, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now }, auto, false, false, false).Key);
        // what a look found for an app set to off is shown, not hidden behind "off"
        Assert.Equal((UpdateBadges.Waiting, "1 update"), Pair(UpdateBadges.ForApp(Found("web"), off, false, false, false)));
        Assert.Equal(UpdateBadges.UpToDate, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now }, off, false, false, false).Key);
        static (string, string) Pair(UpdateBadge b) => (b.Key, b.Label);
    }

    [Fact]
    public void The_apps_line_says_only_what_the_pill_does_not()
    {
        UpdateBadge B(string key) => new(key, string.Empty, string.Empty);
        Assert.Null(UpdateBadges.AppsLine([B(UpdateBadges.UpToDate), B(UpdateBadges.Off)]));
        Assert.Equal("2 with updates, 1 failed, 1 could not be checked.",
            UpdateBadges.AppsLine([B(UpdateBadges.Waiting), B(UpdateBadges.Failed), B(UpdateBadges.Waiting), B(UpdateBadges.Unsure), B(UpdateBadges.UpToDate)]));
        Assert.Equal("1 updating, 2 in line.", UpdateBadges.AppsLine([B(UpdateBadges.Updating), B(UpdateBadges.Queued), B(UpdateBadges.Queued)]));
    }

    [Fact]
    public void An_update_is_backed_up_first_only_when_it_has_something_new_or_cannot_tell()
    {
        Assert.False(AppUpdateRules.BackupNeeded(new AppUpdateState { CheckedAt = Now })); // up to date: a backup would only stop it
        Assert.True(AppUpdateRules.BackupNeeded(Found("web")));
        Assert.True(AppUpdateRules.BackupNeeded(new AppUpdateState { CheckedAt = Now, Problems = ["private"] }));
        Assert.True(AppUpdateRules.BackupNeeded(null)); // not looked at
        Assert.True(AppUpdateRules.BackupNeeded(new AppUpdateState()));
    }

    [Fact]
    public void A_job_of_several_updates_is_remembered_so_its_parts_are_not_offered_twice()
    {
        var batches = new UpdateBatches();
        batches.Set(7, new UpdateBatch([3, 4], Host: true, Self: true));
        Assert.Equal([3L, 4L], batches.Get(7)!.Apps);
        Assert.True(batches.Get(7)!.Self);
        Assert.Null(batches.Get(8));
        for (var id = 100; id < 200; id++)
        {
            batches.Set(id, new UpdateBatch([]));
        }

        Assert.Null(batches.Get(7)); // only the newest are kept
        Assert.NotNull(batches.Get(199));
        var batch = new UpdateAllPlan([2], true, 3, false, true).Batch;
        Assert.Equal([2L], batch.Apps);
        Assert.True(batch.Host && batch.Self);

        // the apps the running job has begun, from its log: those before the last are done, the rest of the job is in line
        Assert.Equal(["MatDock", "MatDrive"], AppUpdateRules.Started("Apps to update: 3.\n--- MatDock\nok\n--- MatDrive\n" + AutoUpdate.HostSection + "\n"));
    }

    [Fact]
    public void A_block_opens_by_itself_when_something_waits_failed_or_runs()
    {
        var waiting = UpdateBadges.ForApps([new(UpdateBadges.UpToDate, "", "ok"), new(UpdateBadges.Waiting, "", "accent"), new(UpdateBadges.Waiting, "", "accent")], false, true);
        Assert.Equal((UpdateBadges.Waiting, "2 waiting"), (waiting.Key, waiting.Label));
        Assert.True(waiting.Opens);
        Assert.Equal(UpdateBadges.Updating, UpdateBadges.ForApps([new(UpdateBadges.Queued, "", "busy"), new(UpdateBadges.Waiting, "", "accent")], true, true).Key);
        Assert.Equal(UpdateBadges.Checking, UpdateBadges.ForApps([new(UpdateBadges.Waiting, "", "accent")], true, true).Key);
        Assert.Equal(UpdateBadges.Failed, UpdateBadges.ForApps([new(UpdateBadges.Failed, "", "error")], false, true).Key);
        var fine = UpdateBadges.ForApps([new(UpdateBadges.UpToDate, "", "ok"), new(UpdateBadges.Off, "", "")], false, true);
        Assert.Equal(UpdateBadges.UpToDate, fine.Key);
        Assert.False(fine.Opens);
        Assert.Equal(UpdateBadges.Unknown, UpdateBadges.ForApps([], false, false).Key);
    }

    [Fact]
    public void MatOS_and_this_computer_say_where_they_are_in_one_word()
    {
        Assert.Equal(UpdateBadges.Unknown, UpdateBadges.ForSelf(new UpdateSettings(), false).Key);
        Assert.Equal(UpdateBadges.Updating, UpdateBadges.ForSelf(new UpdateSettings(), true).Key);
        Assert.Equal(UpdateBadges.Waiting, UpdateBadges.ForSelf(new UpdateSettings { Check = new SelfUpdateCheck { CheckedAt = Now, Available = true } }, false).Key);
        var putBack = new UpdateSettings
        {
            Check = new SelfUpdateCheck { CheckedAt = Now.AddHours(-1) },
            Last = new SelfUpdateResult { At = Now, Outcome = SelfUpdateResult.RolledBack },
        };
        Assert.Equal((UpdateBadges.Failed, "Put back"), (UpdateBadges.ForSelf(putBack, false).Key, UpdateBadges.ForSelf(putBack, false).Label));
        putBack.Check.CheckedAt = Now.AddMinutes(1); // a newer look says how it is now
        Assert.Equal(UpdateBadges.UpToDate, UpdateBadges.ForSelf(putBack, false).Key);

        Assert.Equal(UpdateBadges.Queued, UpdateBadges.ForSelf(new UpdateSettings { Check = new SelfUpdateCheck { CheckedAt = Now, Available = true } }, false, queued: true).Key);
        Assert.Equal(UpdateBadges.Queued, UpdateBadges.ForHost(Host(pending: 3), Now, false, false, queued: true).Key);

        // a computer MatOS cannot update says why, folded too, never a bare "Not available"
        Assert.Equal((UpdateBadges.Unavailable, "No answer"), (UpdateBadges.ForHost(Host(reach: HostReach.Unavailable), Now, false, false).Key, UpdateBadges.ForHost(Host(reach: HostReach.Unavailable), Now, false, false).Label));
        Assert.Equal("Engines too old", UpdateBadges.ForHost(Host(reach: HostReach.Outdated), Now, false, false).Label);
        var other = Host();
        other.Supported = false;
        Assert.Equal("Another MatDock", UpdateBadges.ForHost(other, Now, false, false).Label);
        Assert.Contains("another MatDock", UpdateBadges.HostReason(other), StringComparison.Ordinal);
        Assert.Contains("not updated by MatOS", UpdateBadges.HostReason(Host(apt: false)), StringComparison.Ordinal);
        Assert.Null(UpdateBadges.HostReason(Host()));
        Assert.Equal(UpdateBadges.Off, UpdateBadges.ForHost(Host(apt: false), Now, false, false).Key);
        Assert.Equal(UpdateBadges.Checking, UpdateBadges.ForHost(Host(), Now, false, checking: true).Key);
        Assert.Equal(UpdateBadges.Updating, UpdateBadges.ForHost(Host(pending: 3), Now, installing: true, checking: false).Key);
        var security = Host(pending: 3);
        security.Security = 2;
        Assert.Equal("2 for security", UpdateBadges.ForHost(security, Now, false, false).Label);
        Assert.Equal("3 updates", UpdateBadges.ForHost(Host(pending: 3), Now, false, false).Label);
        Assert.Equal(UpdateBadges.Restart, UpdateBadges.ForHost(Host(reboot: true), Now, false, false).Key);
        Assert.True(UpdateBadges.ForHost(Host(reboot: true), Now, false, false).Opens);
        Assert.Equal(UpdateBadges.UpToDate, UpdateBadges.ForHost(Host(), Now, false, false).Key);
    }
}
