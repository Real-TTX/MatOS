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

    [Fact]
    public void A_backup_belongs_to_the_plan_the_engine_names_and_MatOS_s_own_ones_to_its_plans_of_that_app()
    {
        var plan = Plan();
        Assert.True(BackupTasks.Belongs(plan, Item("1", "matdo", Night)));
        Assert.False(BackupTasks.Belongs(plan, Item("2", "matdo", Night, plan: "Weekly")));
        Assert.False(BackupTasks.Belongs(plan, Item("3", "matdo", Night, plan: null, kind: BackupKind.Manual)));

        // MatOS's own runner does not name the plan: a scheduled backup of an app it holds is its.
        var own = Plan("Own", new PlanWhat(false, ["matdo"], []), engine: "local");
        Assert.True(BackupTasks.Belongs(own, Item("4", "matdo", Night, plan: null, engine: "local")));
        Assert.False(BackupTasks.Belongs(own, Item("5", "matdrive", Night, plan: null, engine: "local")));
        Assert.False(BackupTasks.Belongs(own, Item("6", "matdo", Night, plan: null, engine: "local", kind: BackupKind.Manual)));

        var all = new[] { Item("1", "matdo", Night), Item("3", "matdo", Night, plan: null, kind: BackupKind.Manual), Item("7", "matdo", Night, plan: "Gone") };
        Assert.Equal(["matdock:3", "matdock:7"], BackupTasks.Unplanned(all, [plan]).Select(i => i.Id).OrderBy(i => i));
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
        Assert.True(runs[1].Ok);
        Assert.Equal(2000, runs[1].Bytes);

        // A short gap (an expression of its own, maybe hourly) splits them.
        Assert.Equal(4, BackupTasks.Runs(items, TimeSpan.FromMinutes(10)).Count);
        Assert.Equal(TimeSpan.FromMinutes(20), BackupTasks.GapFor(new PlanWhen(PlanRepeat.Cron, Cron: "0 * * * *")));
        Assert.Equal(TimeSpan.FromHours(3), BackupTasks.GapFor(PlanWhen.Nightly()));
    }

    [Fact]
    public void The_state_is_running_else_the_engine_s_word_else_the_newest_run_else_never_run()
    {
        var ok = BackupTasks.Runs([Item("1", "matdo", Night)], BackupTasks.DefaultGap);
        var failed = BackupTasks.Runs([Item("1", "matdo", Night, BackupStatus.Failed)], BackupTasks.DefaultGap);
        var busy = BackupTasks.Runs([Item("1", "matdo", Night, BackupStatus.Running)], BackupTasks.DefaultGap);

        Assert.Equal(TaskState.NeverRun, BackupTasks.StateOf(Plan(), []));
        Assert.Equal(TaskState.Running, BackupTasks.StateOf(Plan(running: true), ok));
        Assert.Equal(TaskState.Running, BackupTasks.StateOf(Plan(), busy));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(last: new PlanRun(Night, false, null, "The target did not answer")), ok));
        Assert.Equal(TaskState.Succeeded, BackupTasks.StateOf(Plan(last: new PlanRun(Night, true, 1000, null)), failed));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOf(Plan(), failed));
        Assert.Equal(TaskState.Succeeded, BackupTasks.StateOf(Plan(last: new PlanRun(Night, null, null, null)), []));

        Assert.Equal(TaskState.NeverRun, BackupTasks.StateOfOther([]));
        Assert.Equal(TaskState.Failed, BackupTasks.StateOfOther([Item("1", "matdo", Night, BackupStatus.Failed, plan: null)]));
        Assert.Equal("Never run", BackupTasks.Word(TaskState.NeverRun));
        Assert.Equal("error", BackupTasks.Tone(TaskState.Failed));
    }

    [Fact]
    public void The_last_run_is_the_engine_s_unless_a_newer_run_is_known()
    {
        var runs = BackupTasks.Runs([Item("1", "matdo", Night, size: 500)], BackupTasks.DefaultGap);
        Assert.Equal(Night.AddHours(1), BackupTasks.LastRunAt(Plan(last: new PlanRun(Night.AddHours(1), true, 700, null)), runs));
        Assert.Equal(Night, BackupTasks.LastRunAt(Plan(last: new PlanRun(Night.AddDays(-1), true, 700, null)), runs));
        Assert.Equal(700, BackupTasks.LastRunBytes(Plan(last: new PlanRun(Night, true, 700, null)), runs));
        Assert.Equal(500, BackupTasks.LastRunBytes(Plan(), runs));
        Assert.Null(BackupTasks.LastRunAt(Plan(), []));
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

        var progress = BackupTasks.ProgressOf(plan, runs, installedApps: 7, Night.AddMinutes(10));
        Assert.NotNull(progress);
        Assert.Equal(2, progress.Done);
        Assert.Equal(4, progress.Total);
        Assert.Equal("matphoto", progress.Now);
        Assert.Equal(50, progress.Percent);

        // A plan of all apps counts the apps installed now; the newest run of yesterday is not this one.
        var yesterday = BackupTasks.Runs([Item("1", "matdo", Night.AddDays(-1))], BackupTasks.DefaultGap);
        var all = BackupTasks.ProgressOf(Plan(running: true), yesterday, installedApps: 3, Night);
        Assert.Equal(new TaskProgress(0, 3, null), all);
        Assert.Equal(0, all!.Percent);

        Assert.Null(BackupTasks.ProgressOf(Plan(), yesterday, 3, Night));
        Assert.Null(new TaskProgress(0, 0, null).Percent);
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

        var overview = BackupTasks.Overview([nightly, manual, paused, broken], items, ["matdo", "matdrive", "matphoto", "matgame", "matvote"],
            p => p.Name == "Broken" ? TaskState.Failed : TaskState.Succeeded);

        Assert.Equal(1, overview.ProtectedApps);
        Assert.Equal(5, overview.TotalApps);
        Assert.Equal(Night, overview.LastSuccessUtc);
        Assert.Equal(["Broken", "matgame"], overview.Attention);
        Assert.Equal(500, overview.SpaceUsed);
        Assert.Equal(2, overview.Versions);
        Assert.Equal(1, overview.Targets);

        var all = BackupTasks.Overview([Plan()], [], ["matdo", "matdrive"], _ => TaskState.NeverRun);
        Assert.Equal(2, all.ProtectedApps);
        Assert.Null(all.LastSuccessUtc);
        Assert.Empty(all.Attention);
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
    }
}
