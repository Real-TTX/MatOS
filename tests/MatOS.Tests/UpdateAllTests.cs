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
        settings.AppPolicies["7"] = AppUpdatePolicy.Off; // not looked for: not taken by Update all (its own Update still works)

        var plan = UpdateAll.Plan(new UpdateAllInput { Installed = [1, 2, 4, 7, 9], Settings = settings });

        Assert.Equal([2, 9], plan.Apps);
        Assert.True(plan.Host);
        Assert.Equal(12, plan.HostPending);
        Assert.True(plan.Self);
        Assert.Equal(4, plan.Count);
        Assert.True(plan.LocksScreen);
        Assert.Equal("4 updates available", UpdateAll.Headline(plan));
        Assert.Equal("2 apps, this computer (12 updates), MatOS", UpdateAll.Parts(plan));
    }

    [Fact]
    public void Update_all_asks_in_the_order_it_works_apps_then_this_computer_then_MatOS()
    {
        var plan = new UpdateAllPlan([2, 9], true, 3, true, true);
        var text = UpdateAll.Confirm(plan, backupFirst: true);

        var apps = text.IndexOf("the 2 apps, each backed up first", StringComparison.Ordinal);
        var host = text.IndexOf("this computer", StringComparison.Ordinal);
        var self = text.IndexOf("MatOS itself", StringComparison.Ordinal);
        Assert.True(apps > 0 && host > apps && self > host, text);
        Assert.Contains("First the 2 apps", text, StringComparison.Ordinal);
        Assert.Contains("last MatOS itself", text, StringComparison.Ordinal);
        Assert.Contains("every app restarts for a moment", text, StringComparison.Ordinal);
        Assert.Contains("needs a restart afterwards: that stays your click", text, StringComparison.Ordinal);

        Assert.Equal("Update everything that waits? The app.", UpdateAll.Confirm(new UpdateAllPlan([2], false, 0, false, false), backupFirst: false));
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
        Assert.Equal("Everything is up to date", UpdateAll.Headline(plan));
        Assert.Null(UpdateAll.Parts(plan));
        Assert.Equal("1 update available", UpdateAll.Headline(new UpdateAllPlan([4], false, 0, false, false)));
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
        Assert.Equal(UpdateBadges.Off, UpdateBadges.ForApp(null, off, false, false, checking: true).Key); // off is not looked for
        Assert.Equal(UpdateBadges.Failed, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now, UpdateOk = false }, auto, false, false, false).Key);
        Assert.Equal(UpdateBadges.Unknown, UpdateBadges.ForApp(null, auto, false, false, false).Key);
        var two = UpdateBadges.ForApp(Found("web", "db"), auto, false, false, false);
        Assert.Equal((UpdateBadges.Waiting, "2 updates", "accent"), (two.Key, two.Label, two.Tone));
        Assert.Equal(UpdateBadges.Unsure, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now, Problems = ["x"] }, auto, false, false, false).Key);
        Assert.Equal(UpdateBadges.UpToDate, UpdateBadges.ForApp(new AppUpdateState { CheckedAt = Now }, auto, false, false, false).Key);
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

        Assert.Equal(UpdateBadges.Unavailable, UpdateBadges.ForHost(Host(reach: HostReach.Unavailable), Now, false, false).Key);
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
