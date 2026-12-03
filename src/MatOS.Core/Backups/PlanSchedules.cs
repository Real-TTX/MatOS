using System.Globalization;
using System.Text.Json.Nodes;
using MatOS.Core.Engines;

namespace MatOS.Core.Backups;

/// <summary>
/// A plan as MatDock keeps it: a bundle schedule (<c>/api/v1/backup-schedules</c>, docs/ENGINES.md "Backup plans"). Pure: the body MatOS sends and the plan it
/// reads back, also from the schedules an older MatOS or MatDock made (daily or weekly, one app or all, keep the last N): those are plans as they are.
/// </summary>
public static class PlanSchedules
{
    /// <summary>The body of <c>PUT backup-schedules/{name}</c>. <paramref name="stacks"/> are the stacks this copy backs up (null = every app of MatOS there).</summary>
    public static JsonObject ToBody(PlanInput input, IReadOnlyList<string>? stacks, IReadOnlyList<string> volumes, bool planApi)
    {
        var body = new JsonObject
        {
            ["retention"] = input.Keep.Last,
            ["stopContainers"] = input.StopApps,
            ["enabled"] = input.Enabled,
            ["targetId"] = input.TargetId,
        };

        if (!planApi)
        {
            // An older MatDock: one stack or all, daily or weekly at a time of UTC.
            body["stack"] = stacks is { Count: 1 } ? stacks[0] : null;
            var (minute, weekday) = InUtc(input.When);
            body["frequency"] = input.When.Repeat == PlanRepeat.Weekly ? "weekly" : "daily";
            body["time"] = PlanWhen.Clock(minute);
            body["weekday"] = weekday.ToString();
            return body;
        }

        body["stack"] = null;
        body["stacks"] = stacks is null ? null : new JsonArray(stacks.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());
        body["volumes"] = new JsonArray(volumes.Select(v => (JsonNode?)JsonValue.Create(v)).ToArray());
        body["manual"] = input.When.Repeat == PlanRepeat.Manual;
        if (input.When.ToCron() is { } cron)
        {
            body["cron"] = cron;
        }

        body["keepDaily"] = input.Keep.Daily;
        body["keepWeekly"] = input.Keep.Weekly;
        body["keepMonthly"] = input.Keep.Monthly;
        return body;
    }

    /// <summary>The time of a plan in UTC (for an older MatDock that runs its schedules in UTC), with today's offset of its zone.</summary>
    public static (int MinuteOfDay, DayOfWeek Weekday) InUtc(PlanWhen when, DateTime? today = null)
    {
        if (when.IsUtc || !TimeZoneInfo.TryFindSystemTimeZoneById(when.TimeZone!, out var zone))
        {
            return (when.MinuteOfDay, when.Weekday);
        }

        var date = (today ?? DateTime.UtcNow).Date;
        var local = DateTime.SpecifyKind(date.AddMinutes(when.MinuteOfDay), DateTimeKind.Unspecified);
        var utc = TimeZoneInfo.ConvertTimeToUtc(local, zone);
        var shift = (utc.Date - date).Days;
        return ((int)utc.TimeOfDay.TotalMinutes, (DayOfWeek)(((int)when.Weekday + shift + 7) % 7));
    }

    /// <summary>
    /// A schedule as MatDock lists it, as a plan; <paramref name="slugOf"/> turns a stack into the slug of one of MatOS's apps (null for a stack of someone else).
    /// The fields of the plans (apiVersion 10) win; without them the schedule is read the old way (frequency, time, weekday in UTC, retention).
    /// </summary>
    public static BackupPlan FromSchedule(JsonObject s, Func<string, string?> slugOf)
    {
        var name = Text(s, "name") ?? string.Empty;
        var stacks = s["stacks"] as JsonArray;
        var single = Text(s, "stack");
        var apps = stacks is not null
            ? stacks.Select(n => n?.GetValue<string>()).Where(n => !string.IsNullOrEmpty(n)).Select(n => slugOf(n!) ?? n!).Distinct().ToList()
            : single is null ? [] : [slugOf(single) ?? single];
        var volumes = (s["volumes"] as JsonArray)?.Select(n => n?.GetValue<string>()).Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).ToList() ?? [];
        var what = new PlanWhat(stacks is null && single is null, apps, volumes);

        return new BackupPlan(
            $"matdock:{name}",
            "matdock",
            name,
            what,
            WhenOf(s),
            new PlanKeep(Int(s, "retention") ?? 7, Int(s, "keepDaily") ?? 0, Int(s, "keepWeekly") ?? 0, Int(s, "keepMonthly") ?? 0),
            Long(s, "targetId"),
            Bool(s, "stopContainers") ?? true,
            Bool(s, "enabled") ?? true,
            Owner.IsOurs(Text(s, "managedBy")),
            RunOf(s),
            Bool(s, "manual") == true || Bool(s, "enabled") == false ? null : Date(s, "nextRunAt"),
            Bool(s, "running") ?? false);
    }

    /// <summary>When a schedule runs: by hand, its cron (with its zone), or the old frequency/time/weekday (UTC).</summary>
    public static PlanWhen WhenOf(JsonObject s)
    {
        if (Bool(s, "manual") == true)
        {
            return new PlanWhen(PlanRepeat.Manual);
        }

        if (Text(s, "cron") is { Length: > 0 } cron)
        {
            return PlanWhen.FromCron(cron);
        }

        var time = TimeSpan.TryParse(Text(s, "time"), CultureInfo.InvariantCulture, out var t) ? (int)t.TotalMinutes : 3 * 60;
        return string.Equals(Text(s, "frequency"), "weekly", StringComparison.OrdinalIgnoreCase)
            ? new PlanWhen(PlanRepeat.Weekly, time, Enum.TryParse<DayOfWeek>(Text(s, "weekday"), true, out var day) ? day : DayOfWeek.Sunday)
            : new PlanWhen(PlanRepeat.Daily, time);
    }

    /// <summary>The last run: when, whether it worked (MatDock's <c>lastRunOk</c>, else read from its summary), the bytes, the summary.</summary>
    public static PlanRun? RunOf(JsonObject s)
    {
        if (Date(s, "lastRunAt") is not { } at)
        {
            return null;
        }

        var status = Text(s, "lastStatus");
        var ok = Bool(s, "lastRunOk");
        return new PlanRun(at, ok, Long(s, "lastRunBytes"), status);
    }

    /// <summary>The runs of a plan and its copies on the nodes as one: the newest time, failed when one failed, the bytes added up.</summary>
    public static PlanRun? Merge(IEnumerable<PlanRun?> runs)
    {
        var list = runs.Where(r => r is not null).Select(r => r!).ToList();
        if (list.Count == 0)
        {
            return null;
        }

        var newest = list.MaxBy(r => r.AtUtc)!;
        bool? ok = list.Any(r => r.Ok == false) ? false : list.All(r => r.Ok == true) ? true : null;
        long? bytes = list.Any(r => r.Bytes is not null) ? list.Sum(r => r.Bytes ?? 0) : null;
        var message = list.FirstOrDefault(r => r.Ok == false)?.Message ?? newest.Message;
        return new PlanRun(newest.AtUtc, ok, bytes, message);
    }

    /// <summary>
    /// The last run of a plan with its copies on the nodes: merged (<see cref="Merge"/>) while nothing runs; while a part of it runs, the plan's own mark, since a
    /// copy that ended early would put the mark after the start of the run going on (the tasks read the mark as the border of the last run).
    /// </summary>
    public static PlanRun? MergeLastRun(PlanRun? own, IEnumerable<PlanRun?> copies, bool running)
        => running ? own : Merge(copies.Append(own));

    /// <summary>
    /// The body that keeps a schedule as MatDock listed it (for the mark, a pause, a node's copy): its old fields, and the fields of the plans that it has
    /// (a field MatDock did not send is not sent back, so an older MatDock gets the body it knows).
    /// </summary>
    public static JsonObject BodyOf(JsonObject schedule)
    {
        var body = new JsonObject();
        var plan = schedule.ContainsKey("manual") || schedule.ContainsKey("stacks") || schedule.ContainsKey("keepDaily");
        foreach (var field in (string[])["stack", "frequency", "time", "weekday", "retention", "stopContainers", "enabled", "targetId"])
        {
            body[field] = schedule[field]?.DeepClone();
        }

        if (plan)
        {
            foreach (var field in (string[])["stacks", "volumes", "manual", "keepDaily", "keepWeekly", "keepMonthly"])
            {
                if (schedule.ContainsKey(field))
                {
                    body[field] = schedule[field]?.DeepClone();
                }
            }

            if (Text(schedule, "cron") is { Length: > 0 } cron && Bool(schedule, "manual") != true)
            {
                body["cron"] = cron;
            }
        }

        return body;
    }

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static int? Int(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    private static long? Long(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<long>(out var n) ? n : null;

    private static bool? Bool(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static DateTime? Date(JsonObject o, string name)
        => o[name] is JsonValue v && (v.TryGetValue<DateTime>(out var d) || (v.TryGetValue<string>(out var s) && DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out d)))
            ? d.ToUniversalTime()
            : null;
}
