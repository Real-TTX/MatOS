using MatOS.Core.Backups;
using MatOS.Core.Entities;

namespace MatOS.Tests;

/// <summary>
/// The backups seen as tasks, like Hyper Backup (docs/ARCHITECTURE.md "Backup tasks"): which backups a plan made, its runs, its state, how far a run is, the
/// version browser's apps and volumes, the strip on top and the chart.
/// </summary>
public class BackupTaskTests
{
    private static readonly DateTime Night = new(2026, 12, 1, 3, 0, 0, DateTimeKind.Utc);

    private static BackupItem Item(string id, string slug, DateTime at, BackupStatus status = BackupStatus.Succeeded, string? plan = "Nightly", long size = 1000,
        string engine = "matdock", BackupKind kind = BackupKind.Scheduled, string? volume = null, string? error = null)
        => new($"{engine}:{id}", engine, volume is null ? slug : "", volume ?? slug, slug, kind, status, at, size, 1, true, null, error, null, plan, volume);

    private static BackupPlan Plan(string name = "Nightly", PlanWhat? what = null, PlanRun? last = null, bool running = false, bool enabled = true,
        PlanRepeat repeat = PlanRepeat.Daily, string engine = "matdock")
        => new($"{engine}:{name}", engine, name, what ?? PlanWhat.Everything, new PlanWhen(repeat), PlanKeep.Tiers, null, true, enabled, true, last, null, running);

    private static List<InstalledRef> OnMatDock(params string[] slugs) => slugs.Select(s => new InstalledRef(s, "matdock")).ToList();

    private static BackupItem Local(long id, string slug, string? note, BackupKind kind = BackupKind.Scheduled)
        => LocalBackupProvider.ToItem(new Backup
        {
            Id = id, AppSlug = slug, AppName = slug, CatalogId = slug, Kind = kind, Status = BackupStatus.Succeeded, CreateDate = Night, SizeBytes = 10, Note = note,
        });

    [Fact]
    public void A_backup_belongs_to_the_plan_it_names_of_the_same_engine()
    {
        var plan = Plan();
        Assert.True(BackupTasks.Belongs(plan, Item("1", "matdo", Night)));
        Assert.False(BackupTasks.Belongs(plan, Item("2", "matdo", Night, plan: "Weekly")));
        Assert.False(BackupTasks.Belongs(plan, Item("3", "matdo", Night, plan: null, kind: BackupKind.Manual)));
        Assert.False(BackupTasks.Belongs(plan, Item("4", "matdo", Night, engine: "local")));

        var all = new[] { Item("1", "matdo", Night), Item("3", "matdo", Night, plan: null, kind: BackupKind.Manual), Item("7", "matdo", Night, plan: "Gone") };
        Assert.Equal(["matdock:3", "matdock:7"], BackupTasks.Unplanned(all, [plan]).Select(i => i.Id).OrderBy(i => i));
    }

    [Fact]
    public void MatOS_s_own_backups_name_their_plan_in_the_note_so_two_plans_of_one_app_and_a_deleted_plan_keep_theirs()
    {
        Assert.Equal("Nightly", LocalBackupProvider.PlanOfNote("Plan 'Nightly'"));
        Assert.Equal("Old one", LocalBackupProvider.PlanOfNote("Schedule 'Old one'"));
        Assert.Null(LocalBackupProvider.PlanOfNote("Before the update to 1.2"));
        Assert.Null(LocalBackupProvider.PlanOfNote("Plan ''"));
        Assert.Null(LocalBackupProvider.PlanOfNote(null));

        var nightly = Plan("Nightly", new PlanWhat(false, ["matdo"], []), engine: "local");
        var weekly = Plan("Weekly", new PlanWhat(true, [], []), engine: "local");
        var mine = Local(1, "matdo", "Plan 'Nightly'");
        var theirs = Local(2, "matdo", "Plan 'Weekly'");
        var older = Local(3, "matdo", "Schedule 'Gone'");
        var byHand = Local(4, "matdo", "Plan 'Nightly'", BackupKind.Manual);

        Assert.Equal("Nightly", mine.PlanName);
        Assert.Null(byHand.PlanName);
        Assert.True(BackupTasks.Belongs(nightly, mine));
        Assert.False(BackupTasks.Belongs(weekly, mine));
        Assert.True(BackupTasks.Belongs(weekly, theirs));
        Assert.False(BackupTasks.Belongs(nightly, theirs));

        // A new plan of all apps takes on nothing of before: the backups of the deleted plan and by hand are nobody's.
        var fresh = Plan("Fresh", PlanWhat.Everything, engine: "local");
        Assert.Empty(BackupTasks.Of(fresh, [mine, theirs, older, byHand]));
        Assert.Equal(TaskState.NeverRun, BackupTasks.StateOf(fresh, BackupTasks.Runs(BackupTasks.Of(fresh, [mine, theirs, older]), BackupTasks.DefaultGap)));
        Assert.Equal(["local:3", "local:4"], BackupTasks.Unplanned([mine, theirs, older, byHand], [nightly, weekly, fresh]).Select(i => i.Id).OrderBy(i => i));
    }

    [Fact]
    public void Backups_close_together_are_one_run_and_the_newest_run_comes_first()
    {
        var items = new[]
        {
            Item("1", "matdo", Night.AddDays(-1)),
            Item("2", "matdrive", Night.AddDays(-1).AddMinutes(20)),
            Item("3", "matdo", Night),
            Item("4", "matdrive", Night.AddMinutes(50), BackupStatus.Failed, size: 0),
        };

        var runs = BackupTasks.Runs(items, TimeSpan.FromHours(3));
        Assert.Equal(2, runs.Count);
        Assert.Equal("matdock:3", runs[0].Key);
        Assert.Equal(Night, runs[0].StartedUtc);
        Assert.Equal(Night.AddMinutes(50), runs[0].EndedUtc);
        Assert.False(runs[0].Ok);
        Assert.Equal(1, runs[0].FailedCount);
        Assert.Equal(1000, runs[0].Bytes);
        Assert.Equal(["matdock:3"], runs[0].Restorable.Select(i => i.Id));
        Assert.Equal(("Partly failed", "warn"), (runs[0].Word, runs[0].Tone));
        Assert.True(runs[1].Ok);
        Assert.Equal(("Succeeded", "ok"), (runs[1].Word, runs[1].Tone));
        Assert.Equal(2000, runs[1].Bytes);

        // A short gap splits them.
        Assert.Equal(4, BackupTasks.Runs(items, TimeSpan.FromMinutes(10)).Count);
    }

    [Fact]
    public void A_long_backup_does_not_split_a_run_for_any_rhythm()
    {
        // One large app takes two hours: the next one starts then. Every rhythm has the same long gap; a repeated app ends a run.
        var items = new[] { Item("1", "nextcloud", Night), Item("2", "matdo", Night.AddHours(2)) };
        foreach (var repeat in Enum.GetValues<PlanRepeat>())
        {
            Assert.Single(BackupTasks.Runs(items, BackupTasks.GapFor(new PlanWhen(repeat, Cron: "0 3 * * 1-5"))));
        }

        // Exactly the gap apart is still one run; a little more is two.
        Assert.Single(BackupTasks.Runs([Item("1", "a", Night), Item("2", "b", Night.Add(BackupTasks.DefaultGap))], BackupTasks.DefaultGap));
        Assert.Equal(2, BackupTasks.Runs([Item("1", "a", Night), Item("2", "b", Night.Add(BackupTasks.DefaultGap).AddSeconds(1))], BackupTasks.DefaultGap).Count);
    }

    [Fact]
    public void Backups_of_the_same_moment_are_ordered_by_their_number_so_the_key_of_a_run_is_its_first()
    {
        var runs = BackupTasks.Runs([Item("10", "b", Night), Item("9", "a", Night)], BackupTasks.DefaultGap);
        Assert.Equal("matdock:9", Assert.Single(runs).Key);
    }

    [Fact]
    public void The_engine_s_mark_between_two_backups_is_a_border_of_runs()
    {
        // Two runs of other apps within the gap: MatDock's mark (the end of the first) lies between them.
        var items = new[] { Item("1", "matdo", Night), Item("2", "matdrive", Night.AddHours(1)) };
        Assert.Single(BackupTasks.Runs(items, BackupTasks.DefaultGap));
        Assert.Equal(2, BackupTasks.Runs(items, BackupTasks.DefaultGap, Night.AddMinutes(10)).Count);

        // A mark before the first or after the last backup splits nothing.
        Assert.Single(BackupTasks.Runs(items, BackupTasks.DefaultGap, Night.AddDays(-1)));
        Assert.Single(BackupTasks.Runs(items, BackupTasks.DefaultGap, Night.AddDays(1)));
    }

    [Fact]
    public void MatOS_s_own_runner_marks_a_run_when_it_queues_it_so_the_run_after_the_mark_decides()
    {
        // The runner set LastRunAt when it queued the run (03:00); its jobs wrote the word of the app that ended last.
        var plan = Plan("Own", new PlanWhat(true, [], []), new PlanRun(Night, true, null, "matdrive backed up."), engine: "local");
        var items = new[]
        {
            Item("1", "matdo", Night.AddDays(-1), plan: "Own", engine: "local"),
            Item("2", "matdo", Night.AddMinutes(1), BackupStatus.Failed, plan: "Own", engine: "local", size: 0, error: "disk full"),
            Item("3", "matdrive", Night.AddMinutes(4), plan: "Own", engine: "local", size: 300),
        };
        var runs = BackupTasks.Runs(items, BackupTasks.DefaultGap, plan.LastRun!.AtUtc);

        Assert.Equal(2, runs.Count);
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(plan, runs));
        Assert.Equal(Night.AddMinutes(1), BackupTasks.LastRunAt(plan, runs));
        Assert.Equal(300, BackupTasks.LastRunBytes(plan, runs));
        Assert.Equal("matdo: disk full", BackupTasks.FailureOf(plan, runs));
    }

    [Fact]
    public void The_failure_is_told_from_the_same_run_as_the_state()
    {
        var partly = BackupTasks.Runs(
        [
            Item("1", "matdo", Night, BackupStatus.Failed, size: 0, error: "the target did not answer"),
            Item("2", "matdrive", Night.AddMinutes(5)),
        ], BackupTasks.DefaultGap);

        // The engine's last word was good (the app that ended last): the failed part is told, not "matdrive backed up.".
        Assert.Equal("matdo: the target did not answer", BackupTasks.FailureOf(Plan(last: new PlanRun(Night.AddMinutes(6), true, 10, "matdrive backed up.")), partly));

        // The engine says the run failed and no backup tells more: its word.
        Assert.Equal("The target was full", BackupTasks.FailureOf(Plan(last: new PlanRun(Night.AddDays(1), false, 0, "The target was full")), partly));

        // A newer run failed without a word of its own: how many.
        var silent = BackupTasks.Runs([Item("3", "matdo", Night.AddDays(2), BackupStatus.Failed, size: 0)], BackupTasks.DefaultGap);
        Assert.Equal("1 of 1 failed.", BackupTasks.FailureOf(Plan(last: new PlanRun(Night, true, 10, "fine")), silent));

        // Nothing failed: nothing to tell.
        Assert.Null(BackupTasks.FailureOf(Plan(last: new PlanRun(Night, true, 10, "fine")), BackupTasks.Runs([Item("4", "matdo", Night)], BackupTasks.DefaultGap)));
    }

    [Fact]
    public void While_a_part_of_a_plan_runs_its_own_mark_counts_not_a_copy_s_that_ended_early()
    {
        var own = new PlanRun(Night.AddDays(-1), true, 100, null);
        var copy = new PlanRun(Night.AddMinutes(20), true, 10, null);
        Assert.Equal(own, PlanSchedules.MergeLastRun(own, [copy], running: true));
        Assert.Equal(new PlanRun(Night.AddMinutes(20), true, 110, null), PlanSchedules.MergeLastRun(own, [copy], running: false));

        // So the run going on counts between two backups: its start is after the plan's own mark.
        var plan = Plan(what: new PlanWhat(false, ["matdo", "matdrive"], []), running: true, last: PlanSchedules.MergeLastRun(own, [copy], running: true));
        var going = BackupTasks.Runs([Item("1", "matdo", Night.AddMinutes(10))], BackupTasks.DefaultGap);
        Assert.Equal(new TaskProgress(1, 2, null), BackupTasks.ProgressOf(plan, going, OnMatDock("matdo", "matdrive"), Night.AddMinutes(25)));
        Assert.Equal(Night.AddDays(-1), BackupTasks.LastRunAt(plan with { Running = false }, BackupTasks.Runs([Item("0", "matdo", Night.AddDays(-1).AddMinutes(-5))], BackupTasks.DefaultGap)));
    }

    [Fact]
    public void Without_a_mark_a_run_whose_last_backup_is_older_than_a_while_is_done()
    {
        var runs = BackupTasks.Runs([Item("1", "matdo", Night)], BackupTasks.DefaultGap);
        var plan = Plan(running: true);
        Assert.Equal(1, BackupTasks.ProgressOf(plan, runs, OnMatDock("matdo", "matdrive"), Night.Add(BackupTasks.BetweenBackups).AddMinutes(-1))!.Done);
        Assert.Equal(0, BackupTasks.ProgressOf(plan, runs, OnMatDock("matdo", "matdrive"), Night.AddHours(2))!.Done);
    }

    [Fact]
    public void An_app_backed_up_twice_close_together_is_two_runs()
    {
        // Back up now an hour after the night: within the gap, but the app comes a second time.
        var runs = BackupTasks.Runs(
        [
            Item("1", "matdo", Night),
            Item("2", "matdrive", Night.AddMinutes(10)),
            Item("3", "matdo", Night.AddHours(1)),
            Item("4", "matdrive", Night.AddHours(1).AddMinutes(10)),
        ], BackupTasks.GapFor(PlanWhen.Nightly()));

        Assert.Equal(2, runs.Count);
        Assert.Equal(["matdock:3", "matdock:4"], runs[0].Items.Select(i => i.Id));
        Assert.Equal(["matdock:1", "matdock:2"], runs[1].Items.Select(i => i.Id));
    }

    [Fact]
    public void The_state_is_running_else_a_run_newer_than_the_engine_s_mark_else_the_mark_but_a_failed_part_fails()
    {
        var ok = BackupTasks.Runs([Item("1", "matdo", Night)], BackupTasks.DefaultGap);
        var failed = BackupTasks.Runs([Item("1", "matdo", Night, BackupStatus.Failed)], BackupTasks.DefaultGap);
        var busy = BackupTasks.Runs([Item("1", "matdo", Night, BackupStatus.Running)], BackupTasks.DefaultGap);
        var partly = BackupTasks.Runs([Item("1", "matdo", Night, BackupStatus.Failed, size: 0), Item("2", "matdrive", Night.AddMinutes(5))], BackupTasks.DefaultGap);

        Assert.Equal(TaskState.NeverRun, BackupTasks.StateOf(Plan(), []));
        Assert.Equal(TaskState.Running, BackupTasks.StateOf(Plan(running: true), ok));
        Assert.Equal(TaskState.Running, BackupTasks.StateOf(Plan(), busy));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(last: new PlanRun(Night, false, null, "The target did not answer")), ok));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(), failed));
        Assert.Equal(TaskState.Succeeded, BackupTasks.StateOf(Plan(last: new PlanRun(Night, null, null, null)), []));

        // MatOS's own runner keeps the word of the app that ended last: a run where one app failed is Failed though the engine's last word was good.
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(last: new PlanRun(Night.AddMinutes(6), true, 1000, "matdrive backed up.")), partly));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(last: new PlanRun(Night, true, 1000, null)), failed));

        // A run newer than the engine's mark wins, good or bad.
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(last: new PlanRun(Night.AddDays(-1), true, 700, null)), failed));
        Assert.Equal(TaskState.Succeeded, BackupTasks.StateOf(Plan(last: new PlanRun(Night.AddDays(-1), false, 0, "broken")), ok));

        Assert.Equal(TaskState.NeverRun, BackupTasks.StateOfOther([]));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOfOther([Item("1", "matdo", Night, BackupStatus.Failed, plan: null)]));
        Assert.Equal("Never run", BackupTasks.Word(TaskState.NeverRun));
        Assert.Equal("error", BackupTasks.Tone(TaskState.Failed));
    }

    [Fact]
    public void The_last_run_its_size_and_its_state_come_from_the_same_run()
    {
        var runs = BackupTasks.Runs([Item("1", "matdo", Night, size: 500)], BackupTasks.DefaultGap);
        var marked = Plan(last: new PlanRun(Night.AddHours(1), true, 700, null));
        Assert.Equal(Night.AddHours(1), BackupTasks.LastRunAt(marked, runs));
        Assert.Equal(700, BackupTasks.LastRunBytes(marked, runs));
        Assert.Equal(500, BackupTasks.LastRunBytes(Plan(), runs));
        Assert.Null(BackupTasks.LastRunAt(Plan(), []));

        // The engine's mark is of yesterday (good, 700 B), today's run failed and wrote nothing: today, nothing, Failed.
        var today = BackupTasks.Runs([Item("2", "matdo", Night, BackupStatus.Failed, size: 0)], BackupTasks.DefaultGap);
        var stale = Plan(last: new PlanRun(Night.AddDays(-1), true, 700, null));
        Assert.Equal(Night, BackupTasks.LastRunAt(stale, today));
        Assert.Equal(0, BackupTasks.LastRunBytes(stale, today));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(stale, today));
    }

    [Fact]
    public void A_running_plan_says_how_many_of_its_apps_and_volumes_are_done_and_what_is_copied_now()
    {
        var plan = Plan(what: new PlanWhat(false, ["matdo", "matdrive", "matphoto"], ["shared"]), running: true);
        var runs = BackupTasks.Runs(
        [
            Item("1", "matdo", Night),
            Item("2", "matdrive", Night.AddMinutes(5)),
            Item("3", "matphoto", Night.AddMinutes(9), BackupStatus.Running),
        ], BackupTasks.DefaultGap);

        var progress = BackupTasks.ProgressOf(plan, runs, OnMatDock("matdo", "matdrive", "matphoto", "matgame"), Night.AddMinutes(10));
        Assert.NotNull(progress);
        Assert.Equal(new TaskProgress(2, 4, "matphoto"), progress);
        Assert.Equal(50, progress.Percent);

        // A plan of all apps counts the installed apps of its engine; the newest run of yesterday is not this one.
        var yesterday = BackupTasks.Runs([Item("1", "matdo", Night.AddDays(-1))], BackupTasks.DefaultGap);
        var installed = OnMatDock("matdo", "matdrive", "matgame").Append(new InstalledRef("matdock", "local")).ToList();
        var all = BackupTasks.ProgressOf(Plan(running: true), yesterday, installed, Night);
        Assert.Equal(new TaskProgress(0, 3, null), all);
        Assert.Equal(0, all!.Percent);

        Assert.Null(BackupTasks.ProgressOf(Plan(), yesterday, installed, Night));
        Assert.Null(new TaskProgress(0, 0, null).Percent);
        Assert.Null(new TaskProgress(3, 3, null).Percent); // all done while the engine finishes: an indeterminate meter

        // Without a mark: between two backups of the run (none being made) the newest run is this one while it is recent, not when it is old.
        var between = BackupTasks.Runs([Item("1", "matdo", Night)], BackupTasks.DefaultGap);
        Assert.Equal(new TaskProgress(1, 3, null), BackupTasks.ProgressOf(Plan(running: true), between, installed, Night.AddMinutes(30)));
        Assert.Equal(new TaskProgress(0, 3, null), BackupTasks.ProgressOf(Plan(running: true), between, installed, Night.AddDays(1)));

        // The engine marks a run when it ends: a run that ended before the mark is done, the new one has made nothing yet; one after the mark is this one.
        var done = BackupTasks.Runs([Item("1", "matdo", Night), Item("2", "matdrive", Night.AddMinutes(5))], BackupTasks.DefaultGap);
        var started = Plan(what: new PlanWhat(false, ["matdo", "matdrive"], []), running: true, last: new PlanRun(Night.AddMinutes(6), true, 2000, null));
        Assert.Equal(new TaskProgress(0, 2, null), BackupTasks.ProgressOf(started, done, installed, Night.AddMinutes(8)));
        var next = BackupTasks.Runs([Item("1", "matdo", Night), Item("2", "matdrive", Night.AddMinutes(5)), Item("3", "matdo", Night.AddMinutes(9))], BackupTasks.DefaultGap);
        Assert.Equal(new TaskProgress(1, 2, null), BackupTasks.ProgressOf(started, next, installed, Night.AddMinutes(10)));

        // A copy on a node ended (its mark is newer than the start of the run) while the base still makes a backup: that one counts.
        var copyEnded = Plan(what: new PlanWhat(false, ["matdo", "matdrive"], []), running: true, last: new PlanRun(Night.AddMinutes(20), true, 10, null));
        var going = BackupTasks.Runs([Item("1", "matdo", Night.AddMinutes(10)), Item("2", "matdrive", Night.AddMinutes(15), BackupStatus.Running)], BackupTasks.DefaultGap);
        Assert.Equal(new TaskProgress(1, 2, "matdrive"), BackupTasks.ProgressOf(copyEnded, going, installed, Night.AddMinutes(25)));
    }

    [Fact]
    public void The_version_browser_lists_the_apps_then_the_volumes_with_their_versions()
    {
        var subjects = BackupTasks.Subjects(
        [
            Item("1", "matdrive", Night, size: 300),
            Item("2", "matdo", Night, size: 100),
            Item("3", "matdo", Night.AddDays(-1), size: 200),
            Item("4", "matdo", Night.AddDays(1), BackupStatus.Failed),
            Item("5", "", Night, volume: "shared", size: 50),
        ]);

        Assert.Equal(["app:matdo", "app:matdrive", "volume:shared"], subjects.Select(s => s.Key));
        var matdo = subjects[0];
        Assert.Equal(2, matdo.Versions);
        Assert.Equal("matdock:2", matdo.Latest!.Id);
        Assert.Equal(300, matdo.Bytes);
        Assert.True(subjects[2].IsVolume);
        Assert.Equal("shared", subjects[2].Name);
    }

    [Fact]
    public void A_plan_protects_only_the_installed_apps_of_its_own_engine()
    {
        var installed = new List<InstalledRef> { new("matdo", "matdock"), new("matdrive", "matdock"), new("matdock", "local") };
        Assert.Equal(["matdo", "matdrive"], BackupTasks.AppsOf(Plan(), installed));
        Assert.Equal(["matdock"], BackupTasks.AppsOf(Plan("Own", engine: "local"), installed));
        Assert.Empty(BackupTasks.AppsOf(Plan("Gone", new PlanWhat(false, ["uninstalled"], [])), installed));
        Assert.Empty(BackupTasks.AppsOf(Plan("Other engine", new PlanWhat(false, ["matdock"], [])), installed));
        Assert.Equal(3, BackupTasks.Expected(Plan(what: new PlanWhat(true, [], ["shared"])), installed));
    }

    [Fact]
    public void The_strip_counts_the_apps_a_plan_backs_up_by_itself_the_last_success_what_failed_and_the_space()
    {
        var nightly = Plan("Nightly", new PlanWhat(false, ["matdo"], []));
        var manual = Plan("By hand", new PlanWhat(false, ["matdrive"], []), repeat: PlanRepeat.Manual);
        var paused = Plan("Paused", new PlanWhat(false, ["matphoto"], []), enabled: false);
        var broken = Plan("Broken", new PlanWhat(false, ["matdo"], []));
        var items = new[]
        {
            Item("1", "matdo", Night, size: 400),
            Item("2", "matdo", Night.AddHours(-1), plan: "Broken", status: BackupStatus.Failed, size: 0),
            Item("3", "matgame", Night.AddHours(2), plan: null, kind: BackupKind.Manual, status: BackupStatus.Failed, size: 0),
            Item("4", "matvote", Night.AddHours(-5), plan: null, kind: BackupKind.Manual, size: 100),
        };

        var overview = BackupTasks.Overview([nightly, manual, paused, broken], items, OnMatDock("matdo", "matdrive", "matphoto", "matgame", "matvote"),
            p => p.Name == "Broken" ? TaskState.Failed : TaskState.Succeeded);

        Assert.Equal(1, overview.ProtectedApps);
        Assert.Equal(5, overview.TotalApps);
        Assert.Equal(Night, overview.LastSuccessUtc);
        Assert.Equal(["Broken", "matgame"], overview.Attention);
        Assert.Equal(500, overview.SpaceUsed);
        Assert.Equal(2, overview.Versions);
        Assert.Equal(1, overview.Targets);

        // A plan of all apps on MatDock does not protect MatDock itself (MatOS runs it); a plan of an app that is gone protects nothing.
        var all = BackupTasks.Overview([Plan(), Plan("Gone", new PlanWhat(false, ["uninstalled"], []))], [],
            [new InstalledRef("matdo", "matdock"), new InstalledRef("matdrive", "matdock"), new InstalledRef("matdock", "local")], _ => TaskState.NeverRun);
        Assert.Equal(2, all.ProtectedApps);
        Assert.Equal(3, all.TotalApps);
        Assert.Null(all.LastSuccessUtc);
        Assert.Empty(all.Attention);
    }

    [Fact]
    public void A_failed_backup_by_hand_needs_attention_only_while_it_is_the_newest_of_an_installed_app()
    {
        var nightly = Plan("Nightly", new PlanWhat(false, ["nextcloud"], []));
        var failedByHand = Item("1", "nextcloud", Night, BackupStatus.Failed, plan: null, kind: BackupKind.Manual, size: 0);
        var laterByTask = Item("2", "nextcloud", Night.AddDays(1));
        var gone = Item("3", "removed", Night, BackupStatus.Failed, plan: null, kind: BackupKind.Manual, size: 0);
        var ofDeletedPlan = Item("4", "", Night, BackupStatus.Failed, plan: "Deleted", volume: "shared", size: 0);
        var installed = OnMatDock("nextcloud");

        Assert.Equal(["nextcloud", "shared"], BackupTasks.Overview([nightly], [failedByHand, gone, ofDeletedPlan], installed, _ => TaskState.Succeeded).Attention);
        Assert.Equal(["shared"], BackupTasks.Overview([nightly], [failedByHand, laterByTask, gone, ofDeletedPlan], installed, _ => TaskState.Succeeded).Attention);

        // A volume that is gone does not count; while the volumes are not known, it does.
        Assert.Empty(BackupTasks.Overview([nightly], [ofDeletedPlan], installed, _ => TaskState.Succeeded, volumes: ["other"]).Attention);
        Assert.Equal(["shared"], BackupTasks.Overview([nightly], [ofDeletedPlan], installed, _ => TaskState.Succeeded, volumes: ["shared"]).Attention);
    }

    [Fact]
    public void The_chart_shows_the_newest_runs_oldest_first_as_shares_of_the_largest()
    {
        var runs = BackupTasks.Runs(
        [
            Item("1", "matdo", Night.AddDays(-3), size: 1000),
            Item("2", "matdo", Night.AddDays(-2), size: 500),
            Item("3", "matdo", Night.AddDays(-1), BackupStatus.Failed, size: 0),
            Item("4", "matdo", Night, size: 250),
            Item("5", "matdrive", Night.AddMinutes(5), BackupStatus.Failed, size: 0),
        ], BackupTasks.DefaultGap);

        var bars = BackupTasks.Chart(runs, 3);
        Assert.Equal(3, bars.Count);
        Assert.Equal([100, 4, 50], bars.Select(b => b.Percent));
        Assert.Equal(["ok", "error", "warn"], bars.Select(b => b.Tone));
        Assert.Equal(Night.AddDays(-2), bars[0].Run.StartedUtc);
        Assert.Empty(BackupTasks.Chart([], 24));

        // A tiny run is at least 6 high; one being made is busy.
        var tiny = BackupTasks.Runs([Item("1", "a", Night.AddDays(-1), size: 10_000), Item("2", "a", Night, size: 1), Item("3", "a", Night.AddHours(1), BackupStatus.Running)],
            BackupTasks.DefaultGap);
        Assert.Equal([(100, "ok"), (6, "ok"), (4, "busy")], BackupTasks.Chart(tiny, 24).Select(b => (b.Percent, b.Tone)));
    }
}
