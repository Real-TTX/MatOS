using System.Text.Json.Nodes;
using MatOS.Core.Backups;
using MatOS.Core.Entities;

namespace MatOS.Tests;

/// <summary>
/// The backup plans (docs/ARCHITECTURE.md "Backup plans"): what + when + where. The presets in words become cron and come back from it, the retention keeps the
/// last N or daily, weekly and monthly copies, a plan becomes MatDock's schedule and is read back (also the schedules an older MatOS or MatDock made: the migration),
/// and the restore as a copy names its volumes.
/// </summary>
public class BackupPlanTests
{
    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    private static string? Slug(string stack) => stack.StartsWith("matos-", StringComparison.Ordinal) ? stack["matos-".Length..] : null;

    // ------------------------------------------------------------------ when: presets and cron

    [Theory]
    [InlineData(PlanRepeat.Daily, 180, DayOfWeek.Sunday, 1, null, "0 3 * * *")]
    [InlineData(PlanRepeat.Weekly, 270, DayOfWeek.Sunday, 1, null, "30 4 * * 0")]
    [InlineData(PlanRepeat.Weekly, 0, DayOfWeek.Saturday, 1, null, "0 0 * * 6")]
    [InlineData(PlanRepeat.Monthly, 180, DayOfWeek.Sunday, 15, null, "0 3 15 * *")]
    [InlineData(PlanRepeat.Daily, 1439, DayOfWeek.Sunday, 1, "Europe/Berlin", "CRON_TZ=Europe/Berlin 59 23 * * *")]
    [InlineData(PlanRepeat.Cron, 0, DayOfWeek.Sunday, 1, "Europe/Berlin", "CRON_TZ=Europe/Berlin 0 */6 * * *")]
    public void A_preset_becomes_cron_with_its_zone(PlanRepeat repeat, int minute, DayOfWeek day, int dom, string? zone, string expected)
    {
        var when = new PlanWhen(repeat, minute, day, dom, repeat == PlanRepeat.Cron ? "0 */6 * * *" : null, zone);
        Assert.Equal(expected, when.ToCron());
    }

    [Fact]
    public void By_hand_only_has_no_cron_and_utc_has_no_prefix()
    {
        Assert.Null(new PlanWhen(PlanRepeat.Manual).ToCron());
        Assert.Equal("0 3 * * *", new PlanWhen(PlanRepeat.Daily, TimeZone: "UTC").ToCron());
        Assert.Equal("0 3 * * *", new PlanWhen(PlanRepeat.Daily, TimeZone: "Etc/UTC").ToCron());
    }

    [Theory]
    [InlineData("0 3 * * *", PlanRepeat.Daily, 180, DayOfWeek.Sunday, 1, null)]
    [InlineData("CRON_TZ=Europe/Berlin 15 2 * * MON", PlanRepeat.Weekly, 135, DayOfWeek.Monday, 1, "Europe/Berlin")]
    [InlineData("0 4 * * 7", PlanRepeat.Weekly, 240, DayOfWeek.Sunday, 1, null)]
    [InlineData("30 1 28 * *", PlanRepeat.Monthly, 90, DayOfWeek.Sunday, 28, null)]
    [InlineData("CRON_TZ=UTC 0 3 * * *", PlanRepeat.Daily, 180, DayOfWeek.Sunday, 1, null)]
    public void Cron_that_is_a_preset_comes_back_as_the_preset(string cron, PlanRepeat repeat, int minute, DayOfWeek day, int dom, string? zone)
    {
        var when = PlanWhen.FromCron(cron);
        Assert.Equal((repeat, minute, zone), (when.Repeat, when.MinuteOfDay, when.TimeZone));
        if (repeat == PlanRepeat.Weekly) { Assert.Equal(day, when.Weekday); }
        if (repeat == PlanRepeat.Monthly) { Assert.Equal(dom, when.DayOfMonth); }
    }

    [Theory]
    [InlineData("0 */6 * * *")]
    [InlineData("0 3 31 * *")]
    [InlineData("0 3 * * 1-5")]
    [InlineData("0 3 1 1 *")]
    public void Any_other_cron_stays_advanced(string cron)
    {
        var when = PlanWhen.FromCron("CRON_TZ=Europe/Berlin " + cron);
        Assert.Equal(PlanRepeat.Cron, when.Repeat);
        Assert.Equal(cron, when.Cron);
        Assert.Equal("Europe/Berlin", when.TimeZone);
        Assert.Equal("CRON_TZ=Europe/Berlin " + cron, when.ToCron());
    }

    [Fact]
    public void The_round_trip_keeps_every_preset()
    {
        foreach (var when in new[]
                 {
                     new PlanWhen(PlanRepeat.Daily, 5, TimeZone: "Europe/Berlin"),
                     new PlanWhen(PlanRepeat.Weekly, 600, DayOfWeek.Wednesday),
                     new PlanWhen(PlanRepeat.Monthly, 1, DayOfMonth: 7, TimeZone: "America/New_York"),
                 })
        {
            Assert.Equal(when, PlanWhen.FromCron(when.ToCron()));
        }

        Assert.Equal(PlanRepeat.Manual, PlanWhen.FromCron(null, manual: true).Repeat);
        Assert.Equal(PlanRepeat.Manual, PlanWhen.FromCron("0 3 * * *", manual: true).Repeat);
    }

    [Fact]
    public void When_says_itself_in_words()
    {
        Assert.Equal("Every day at 03:00", PlanWhen.Nightly().Describe());
        Assert.Equal("Every week on Sunday at 04:30", new PlanWhen(PlanRepeat.Weekly, 270).Describe());
        Assert.Equal("Every month on the 1st at 03:00", new PlanWhen(PlanRepeat.Monthly).Describe());
        Assert.Equal("Every month on the 22nd at 03:00", new PlanWhen(PlanRepeat.Monthly, DayOfMonth: 22).Describe());
        Assert.Equal("Every month on the 11th at 03:00", new PlanWhen(PlanRepeat.Monthly, DayOfMonth: 11).Describe());
        Assert.Equal("By hand only", new PlanWhen(PlanRepeat.Manual).Describe());
        Assert.Equal("Cron 0 */6 * * *", new PlanWhen(PlanRepeat.Cron, Cron: "0 */6 * * *").Describe());
        Assert.Equal("UTC", PlanWhen.Nightly().ZoneLabel);
        Assert.Null(new PlanWhen(PlanRepeat.Manual).ZoneLabel);
    }

    [Theory]
    [InlineData("0 3 * *")]
    [InlineData("0 3 * * * *")]
    [InlineData("0 3 * * ; rm")]
    [InlineData("")]
    public void A_wrong_cron_is_refused(string cron)
    {
        Assert.NotNull(PlanWhen.CronProblem(cron));
        Assert.NotNull(new PlanWhen(PlanRepeat.Cron, Cron: cron).Problem());
    }

    [Fact]
    public void A_day_of_the_month_past_28_and_an_unknown_zone_are_refused()
    {
        Assert.NotNull(new PlanWhen(PlanRepeat.Monthly, DayOfMonth: 29).Problem());
        Assert.NotNull(new PlanWhen(PlanRepeat.Daily, TimeZone: "Mars/Olympus").Problem());
        Assert.Null(new PlanWhen(PlanRepeat.Daily, TimeZone: "Europe/Berlin").Problem());
    }

    // ------------------------------------------------------------------ retention

    [Fact]
    public void Keep_says_itself_in_words()
    {
        Assert.Equal("The last 7", PlanKeep.LastOf(7).Describe());
        Assert.Equal("The last one", PlanKeep.LastOf(1).Describe());
        Assert.Equal("Daily for 7 days, weekly for 4 weeks", new PlanKeep(0, 7, 4).Describe());
        Assert.Equal("Daily for 7 days, weekly for 4 weeks, monthly for 6 months", PlanKeep.Tiers.Describe());
        Assert.Equal("The last 3, monthly for 1 month", new PlanKeep(3, Monthly: 1).Describe());
        Assert.NotNull(new PlanKeep(0).Problem());
        Assert.NotNull(new PlanKeep(-1, 3).Problem());
        Assert.Null(new PlanKeep(0, 1).Problem());
    }

    [Fact]
    public void Daily_weekly_and_monthly_keep_the_newest_of_each_bucket()
    {
        // A backup every night for 60 nights, the newest on Sunday 2026-11-29.
        var newest = new DateTime(2026, 11, 29, 3, 0, 0);
        var nights = Enumerable.Range(0, 60).Select(i => newest.AddDays(-i)).ToList();

        var kept = new PlanKeep(0, 7, 4, 3).Select(nights, d => d).OrderByDescending(d => d).ToList();

        var expected = Enumerable.Range(0, 7).Select(i => newest.AddDays(-i)).ToList(); // Nov 23 .. 29
        expected.AddRange([new DateTime(2026, 11, 22, 3, 0, 0), new DateTime(2026, 11, 15, 3, 0, 0), new DateTime(2026, 11, 8, 3, 0, 0)]); // the weeks before
        expected.Add(new DateTime(2026, 10, 31, 3, 0, 0)); // October (September has none)
        Assert.Equal(expected.OrderByDescending(d => d), kept);
    }

    [Fact]
    public void Keep_the_last_n_and_everything()
    {
        var days = Enumerable.Range(0, 10).Select(i => new DateTime(2026, 11, 1).AddDays(i)).ToList();
        Assert.Equal(days.OrderByDescending(d => d).Take(3), PlanKeep.LastOf(3).Select(days, d => d).OrderByDescending(d => d));
        Assert.Equal(10, new PlanKeep(0).Select(days, d => d).Count);

        // Several a day: the daily tier keeps only the newest of each.
        var twice = days.SelectMany(d => new[] { d.AddHours(1), d.AddHours(13) }).ToList();
        var daily = new PlanKeep(0, 2).Select(twice, d => d);
        Assert.Equal([new DateTime(2026, 11, 10, 13, 0, 0), new DateTime(2026, 11, 9, 13, 0, 0)], daily.OrderByDescending(d => d));
    }

    // ------------------------------------------------------------------ the plan as MatDock's schedule

    [Fact]
    public void A_plan_of_chosen_apps_and_volumes_becomes_the_schedule_body()
    {
        var input = new PlanInput
        {
            Name = "Data", What = new PlanWhat(false, ["nextcloud"], ["photos"]), When = new PlanWhen(PlanRepeat.Monthly, 120, DayOfMonth: 2, TimeZone: "Europe/Berlin"),
            Keep = new PlanKeep(0, 7, 4, 6), TargetId = 5, StopApps = false, Enabled = true,
        };
        var body = PlanSchedules.ToBody(input, ["matos-nextcloud"], input.What.Volumes, planApi: true);

        Assert.Equal(["matos-nextcloud"], body["stacks"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(["photos"], body["volumes"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal("CRON_TZ=Europe/Berlin 0 2 2 * *", body["cron"]!.GetValue<string>());
        Assert.False(body["manual"]!.GetValue<bool>());
        Assert.Equal((0, 7, 4, 6), (body["retention"]!.GetValue<int>(), body["keepDaily"]!.GetValue<int>(), body["keepWeekly"]!.GetValue<int>(), body["keepMonthly"]!.GetValue<int>()));
        Assert.Equal(5L, body["targetId"]!.GetValue<long>());
        Assert.False(body["stopContainers"]!.GetValue<bool>());
        Assert.Null(body["stack"]);
    }

    [Fact]
    public void All_apps_by_hand_has_no_stacks_and_no_cron()
    {
        var input = new PlanInput { Name = "Now", When = new PlanWhen(PlanRepeat.Manual) };
        var body = PlanSchedules.ToBody(input, null, [], planApi: true);
        Assert.True(body.ContainsKey("stacks"));
        Assert.Null(body["stacks"]);
        Assert.True(body["manual"]!.GetValue<bool>());
        Assert.False(body.ContainsKey("cron"));
    }

    [Fact]
    public void An_older_engine_gets_frequency_time_and_weekday_in_utc()
    {
        var input = new PlanInput { Name = "Old", What = new PlanWhat(false, ["x"], []), When = new PlanWhen(PlanRepeat.Weekly, 30, DayOfWeek.Monday, TimeZone: "Europe/Berlin"), Keep = PlanKeep.LastOf(5) };
        Assert.False(input.NeedsPlanApi());
        var (minute, day) = PlanSchedules.InUtc(input.When, new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc));
        Assert.Equal((23 * 60 + 30, DayOfWeek.Sunday), (minute, day)); // 00:30 on Monday in Berlin (winter) is 23:30 on Sunday UTC

        var body = PlanSchedules.ToBody(input, ["matos-x"], [], planApi: false);
        Assert.Equal("matos-x", body["stack"]!.GetValue<string>());
        Assert.Equal("weekly", body["frequency"]!.GetValue<string>());
        Assert.Equal(5, body["retention"]!.GetValue<int>());
        Assert.False(body.ContainsKey("stacks"));
        Assert.False(body.ContainsKey("cron"));
    }

    [Fact]
    public void What_needs_the_plans_of_the_engine()
    {
        PlanInput Of(PlanWhat what, PlanWhen? when = null, PlanKeep? keep = null) => new() { Name = "p", What = what, When = when ?? PlanWhen.Nightly(), Keep = keep ?? PlanKeep.LastOf(7) };
        Assert.False(Of(PlanWhat.Everything).NeedsPlanApi());
        Assert.False(Of(new PlanWhat(false, ["a"], [])).NeedsPlanApi());
        Assert.True(Of(new PlanWhat(false, ["a", "b"], [])).NeedsPlanApi());
        Assert.True(Of(new PlanWhat(false, [], ["v"])).NeedsPlanApi());
        Assert.True(Of(PlanWhat.Everything, new PlanWhen(PlanRepeat.Monthly)).NeedsPlanApi());
        Assert.True(Of(PlanWhat.Everything, new PlanWhen(PlanRepeat.Manual)).NeedsPlanApi());
        Assert.True(Of(PlanWhat.Everything, keep: PlanKeep.Tiers).NeedsPlanApi());
    }

    [Fact]
    public void A_schedule_of_an_older_matos_is_a_plan_as_it_is()
    {
        // The migration: what the old schedule form made in MatDock (daily or weekly in UTC, one app or all, the last N).
        var all = PlanSchedules.FromSchedule(Json("""
            {"id":3,"name":"Nightly backup","stack":null,"managedBy":"matos","frequency":"weekly","time":"02:30","weekday":"Monday","retention":5,
             "stopContainers":true,"enabled":true,"targetId":4,"cron":"30 2 * * 1","lastRunAt":"2026-11-28T02:30:00Z","lastStatus":"3 stack bundle(s) created."}
            """), Slug);
        Assert.Equal(("matdock:Nightly backup", true, true), (all.Id, all.What.AllApps, all.Ours));
        Assert.Equal(new PlanWhen(PlanRepeat.Weekly, 150, DayOfWeek.Monday), all.When);
        Assert.Equal(PlanKeep.LastOf(5), all.Keep);
        Assert.Equal(4L, all.TargetId);
        Assert.Equal(new DateTime(2026, 11, 28, 2, 30, 0, DateTimeKind.Utc), all.LastRun!.AtUtc);
        Assert.Null(all.LastRun.Ok);

        var one = PlanSchedules.FromSchedule(Json("""{"name":"Cloud","stack":"matos-nextcloud","managedBy":"mattiverse","frequency":"daily","time":"04:00","retention":7}"""), Slug);
        Assert.False(one.What.AllApps);
        Assert.Equal(["nextcloud"], one.What.Apps);
        Assert.Equal(new PlanWhen(PlanRepeat.Daily, 240), one.When);
        Assert.True(one.Ours);

        var theirs = PlanSchedules.FromSchedule(Json("""{"name":"Mine","stack":"web","managedBy":null,"frequency":"daily","time":"01:00"}"""), Slug);
        Assert.False(theirs.Ours);
        Assert.Equal(["web"], theirs.What.Apps);
    }

    [Fact]
    public void A_schedule_of_the_plans_is_read_with_everything()
    {
        var plan = PlanSchedules.FromSchedule(Json("""
            {"name":"Data","stack":null,"stacks":["matos-nextcloud","matos-matfile"],"volumes":["photos"],"managedBy":"matos","manual":false,
             "cron":"CRON_TZ=Europe/Berlin 0 2 2 * *","retention":0,"keepDaily":7,"keepWeekly":4,"keepMonthly":6,"stopContainers":false,"enabled":false,"targetId":null,
             "lastRunAt":"2026-11-02T01:00:05Z","lastRunOk":false,"lastRunBytes":1048576,"lastStatus":"photos: no space left","nextRunAt":"2026-12-02T01:00:00Z","running":true}
            """), Slug);
        Assert.Equal(["nextcloud", "matfile"], plan.What.Apps);
        Assert.Equal(["photos"], plan.What.Volumes);
        Assert.False(plan.What.AllApps);
        Assert.Equal(new PlanWhen(PlanRepeat.Monthly, 120, DayOfMonth: 2, TimeZone: "Europe/Berlin"), plan.When);
        Assert.Equal(new PlanKeep(0, 7, 4, 6), plan.Keep);
        Assert.Null(plan.TargetId);
        Assert.False(plan.Enabled);
        Assert.Null(plan.NextRunUtc); // paused: no next run
        Assert.True(plan.Running);
        Assert.Equal((false, 1048576L, "photos: no space left"), (plan.LastRun!.Ok, plan.LastRun.Bytes, plan.LastRun.Message));

        var manual = PlanSchedules.FromSchedule(Json("""{"name":"Hand","stacks":[],"volumes":["v"],"manual":true,"cron":null,"nextRunAt":null,"managedBy":"matos"}"""), Slug);
        Assert.Equal(PlanRepeat.Manual, manual.When.Repeat);
        Assert.Equal((false, 0), (manual.What.AllApps, manual.What.Apps.Count));
    }

    [Fact]
    public void A_schedule_is_kept_as_it_was_by_its_body()
    {
        var old = PlanSchedules.BodyOf(Json("""{"name":"x","stack":null,"frequency":"daily","time":"03:00","weekday":"Sunday","retention":7,"stopContainers":true,"enabled":true,"targetId":null,"cron":"0 3 * * *"}"""));
        Assert.False(old.ContainsKey("cron"));
        Assert.False(old.ContainsKey("stacks"));
        Assert.Equal("daily", old["frequency"]!.GetValue<string>());

        var plan = PlanSchedules.BodyOf(Json("""{"name":"x","stack":null,"stacks":["matos-a"],"volumes":["v"],"manual":false,"cron":"CRON_TZ=Europe/Berlin 0 3 * * *","keepDaily":7,"keepWeekly":0,"keepMonthly":0,"retention":0}"""));
        Assert.Equal("CRON_TZ=Europe/Berlin 0 3 * * *", plan["cron"]!.GetValue<string>());
        Assert.Equal(["matos-a"], plan["stacks"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(7, plan["keepDaily"]!.GetValue<int>());

        var hand = PlanSchedules.BodyOf(Json("""{"name":"x","stacks":null,"manual":true,"cron":null}"""));
        Assert.True(hand["manual"]!.GetValue<bool>());
        Assert.False(hand.ContainsKey("cron"));
    }

    [Fact]
    public void The_runs_of_a_plan_and_its_node_copies_are_one()
    {
        var at = new DateTime(2026, 11, 29, 3, 0, 0, DateTimeKind.Utc);
        var merged = PlanSchedules.Merge([new PlanRun(at, true, 100, "ok"), new PlanRun(at.AddMinutes(2), false, 50, "node 3: refused"), null]);
        Assert.Equal((at.AddMinutes(2), false, 150L, "node 3: refused"), (merged!.AtUtc, merged.Ok, merged.Bytes, merged.Message));
        Assert.True(PlanSchedules.Merge([new PlanRun(at, true, null, null)])!.Ok);
        Assert.Null(PlanSchedules.Merge([null]));
    }

    [Fact]
    public void A_node_copy_is_known_by_its_name_mark_and_stacks()
    {
        Assert.Equal(("Nightly", 3L), MatDockBackupProvider.NodeCopyOf(Json("""{"name":"Nightly-node3","stack":null,"managedBy":"matos"}""")));
        Assert.Null(MatDockBackupProvider.NodeCopyOf(Json("""{"name":"Nightly-node3","stack":"matos-x","managedBy":"matos"}""")));
        Assert.Null(MatDockBackupProvider.NodeCopyOf(Json("""{"name":"Nightly-node3","stack":null,"managedBy":"someone"}""")));
        Assert.Null(MatDockBackupProvider.NodeCopyOf(Json("""{"name":"Nightly","stack":null,"managedBy":"matos"}""")));
        Assert.Equal("12", MatDockBackupProvider.VolumeId("v12"));
        Assert.Null(MatDockBackupProvider.VolumeId("12"));
    }

    // ------------------------------------------------------------------ the plan form, MatOS's own runner

    [Fact]
    public void A_plan_needs_a_name_and_something_to_back_up()
    {
        Assert.NotNull(new PlanInput { Name = " " }.Problem());
        Assert.NotNull(new PlanInput { Name = "x", What = new PlanWhat(false, [], []) }.Problem());
        Assert.NotNull(new PlanInput { Name = "x", Keep = new PlanKeep(0) }.Problem());
        Assert.Null(new PlanInput { Name = "x" }.Problem());
        Assert.Equal("All apps every night", PlanInput.SuggestName(PlanWhat.Everything, PlanWhen.Nightly(), s => s));
        Assert.Equal("Nextcloud every week", PlanInput.SuggestName(new PlanWhat(false, ["nextcloud"], []), new PlanWhen(PlanRepeat.Weekly, 600), _ => "Nextcloud"));
        Assert.Equal("All apps and the volume photos", (PlanWhat.Everything with { Volumes = ["photos"] }).Describe(s => s));
    }

    [Fact]
    public void Matos_own_runner_takes_one_app_or_all_daily_or_weekly_here_keeping_the_last_n()
    {
        Assert.Null(LocalBackupProvider.CannotRun(new PlanInput { Name = "x", What = new PlanWhat(false, ["matdock"], []) }));
        Assert.NotNull(LocalBackupProvider.CannotRun(new PlanInput { Name = "x", What = new PlanWhat(false, [], ["v"]) }));
        Assert.NotNull(LocalBackupProvider.CannotRun(new PlanInput { Name = "x", When = new PlanWhen(PlanRepeat.Monthly) }));
        Assert.NotNull(LocalBackupProvider.CannotRun(new PlanInput { Name = "x", Keep = PlanKeep.Tiers }));
        Assert.NotNull(LocalBackupProvider.CannotRun(new PlanInput { Name = "x", TargetId = 2 }));
    }

    [Fact]
    public void A_schedule_of_matos_own_runner_is_a_plan()
    {
        var schedule = new BackupSchedule
        {
            Id = 9, Name = "MatDock", AppId = 1, Frequency = BackupFrequency.Weekly, MinuteOfDay = 60, Weekday = DayOfWeek.Friday, Retention = 3, StopContainers = true,
            Enabled = true, LastRunAt = new DateTime(2026, 11, 28, 1, 0, 0, DateTimeKind.Utc), LastStatus = "28.11.2026 01:00: MatDock failed: disk full", CreateDate = new DateTime(2026, 11, 1),
        };
        var plan = LocalBackupProvider.ToPlan(schedule, "matdock", new DateTime(2026, 11, 29, 12, 0, 0));

        Assert.Equal(("local:9", "local", "MatDock"), (plan.Id, plan.Engine, plan.Name));
        Assert.Equal(["matdock"], plan.What.Apps);
        Assert.Equal((PlanRepeat.Weekly, 60, DayOfWeek.Friday), (plan.When.Repeat, plan.When.MinuteOfDay, plan.When.Weekday));
        Assert.Equal(PlanKeep.LastOf(3), plan.Keep);
        Assert.Null(plan.TargetId);
        Assert.False(plan.LastRun!.Ok);
        Assert.NotNull(plan.NextRunUtc);
    }

    [Fact]
    public void The_plan_of_one_click_backs_up_all_apps_every_night_to_the_target()
    {
        var plan = MatOS.Core.Setup.GettingStarted.NightlyPlan(4, "Europe/Berlin");
        Assert.True(plan.What.AllApps);
        Assert.Equal("CRON_TZ=Europe/Berlin 0 3 * * *", plan.When.ToCron());
        Assert.Equal(new PlanKeep(0, 7, 4), plan.Keep);
        Assert.Equal(4L, plan.TargetId);
        Assert.Null(plan.Problem());
    }

    // ------------------------------------------------------------------ restore as a copy

    [Fact]
    public void A_copy_gets_a_name_of_its_own()
    {
        var name = BackupCopies.CopyName("matos-nextcloud_data", new DateTime(2026, 11, 29, 2, 0, 0, DateTimeKind.Utc));
        Assert.StartsWith("matos-nextcloud_data-copy-20261129-", name);
        Assert.Equal(255, BackupCopies.CopyName(new string('a', 300), DateTime.UtcNow).Length);

        var existing = new HashSet<string> { "taken" };
        Assert.NotNull(BackupCopies.CopyProblem([], existing));
        Assert.NotNull(BackupCopies.CopyProblem([new VolumeCopy("1", "a", "taken")], existing));
        Assert.NotNull(BackupCopies.CopyProblem([new VolumeCopy("1", "a", "-bad")], existing));
        Assert.NotNull(BackupCopies.CopyProblem([new VolumeCopy("1", "a", "same"), new VolumeCopy("2", "b", "same")], existing));
        Assert.Null(BackupCopies.CopyProblem([new VolumeCopy("1", "a", "a-copy"), new VolumeCopy("2", "b", "b-copy")], existing));
    }
}
