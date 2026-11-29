using System.Globalization;
using System.Text.RegularExpressions;

namespace MatOS.Core.Backups;

/// <summary>How often a plan runs (docs/ARCHITECTURE.md "Backup plans").</summary>
public enum PlanRepeat
{
    Daily,
    Weekly,
    Monthly,

    /// <summary>Never by itself: only <em>Run now</em>.</summary>
    Manual,

    /// <summary>An advanced cron expression of five fields.</summary>
    Cron,
}

/// <summary>
/// <b>What</b> a plan backs up: every app (also the ones installed later), a set of apps (their slugs), and volumes of this machine. A backup of an app holds all its
/// volumes, its compose file and its settings; a volume is copied as it is.
/// </summary>
public sealed record PlanWhat(bool AllApps, IReadOnlyList<string> Apps, IReadOnlyList<string> Volumes)
{
    public static PlanWhat Everything => new(true, [], []);

    public bool IsEmpty => !AllApps && Apps.Count == 0 && Volumes.Count == 0;

    /// <summary>In words, with the names of the apps (<paramref name="appName"/> turns a slug into its name).</summary>
    public string Describe(Func<string, string> appName)
    {
        var parts = new List<string>();
        if (AllApps)
        {
            parts.Add("All apps");
        }
        else if (Apps.Count > 0)
        {
            parts.Add(Apps.Count <= 3 ? string.Join(", ", Apps.Select(appName)) : $"{Apps.Count} apps");
        }

        if (Volumes.Count > 0)
        {
            parts.Add(Volumes.Count <= 2 ? (Volumes.Count == 1 ? "the volume " : "the volumes ") + string.Join(", ", Volumes) : $"{Volumes.Count} volumes");
        }

        return parts.Count == 0 ? "Nothing" : string.Join(" and ", parts);
    }
}

/// <summary>
/// <b>When</b> a plan runs: a preset in plain words (every day, week or month at a time), by hand only, or an advanced cron expression. Times are of
/// <see cref="TimeZone"/> (an IANA name; null = UTC), which the engine runs the plan in.
/// </summary>
public sealed record PlanWhen(PlanRepeat Repeat, int MinuteOfDay = 3 * 60, DayOfWeek Weekday = DayOfWeek.Sunday, int DayOfMonth = 1, string? Cron = null, string? TimeZone = null)
{
    /// <summary>The prefix of a cron expression with its zone (as in cronie): <c>CRON_TZ=Europe/Berlin 0 3 * * *</c>.</summary>
    public const string ZonePrefix = "CRON_TZ=";

    public static PlanWhen Nightly(string? zone = null) => new(PlanRepeat.Daily, 3 * 60, TimeZone: zone);

    public bool IsUtc => string.IsNullOrEmpty(TimeZone) || TimeZone is "UTC" or "Etc/UTC";

    /// <summary>The five fields of the cron expression (without the zone); null for <see cref="PlanRepeat.Manual"/>.</summary>
    public string? Expression => Repeat switch
    {
        PlanRepeat.Manual => null,
        PlanRepeat.Cron => Cron?.Trim(),
        PlanRepeat.Weekly => $"{MinuteOfDay % 60} {MinuteOfDay / 60} * * {(int)Weekday}",
        PlanRepeat.Monthly => $"{MinuteOfDay % 60} {MinuteOfDay / 60} {DayOfMonth} * *",
        _ => $"{MinuteOfDay % 60} {MinuteOfDay / 60} * * *",
    };

    /// <summary>The cron expression the engine gets, with <c>CRON_TZ=</c> unless the zone is UTC; null when the plan runs by hand only.</summary>
    public string? ToCron() => Expression is not { Length: > 0 } expression ? null : IsUtc ? expression : $"{ZonePrefix}{TimeZone} {expression}";

    /// <summary>A plan's time as the engine keeps it: by hand only, or a cron expression that is turned back into its preset when it is one.</summary>
    public static PlanWhen FromCron(string? cron, bool manual = false)
    {
        var (expression, zone) = SplitZone(cron);
        if (manual || string.IsNullOrWhiteSpace(expression))
        {
            return new PlanWhen(PlanRepeat.Manual, TimeZone: zone);
        }

        var fields = expression.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length == 5 && Number(fields[0], 0, 59) is { } minute && Number(fields[1], 0, 23) is { } hour && fields[3] == "*")
        {
            var at = hour * 60 + minute;
            if (fields[2] == "*" && fields[4] == "*")
            {
                return new PlanWhen(PlanRepeat.Daily, at, TimeZone: zone);
            }

            if (fields[2] == "*" && WeekdayOf(fields[4]) is { } day)
            {
                return new PlanWhen(PlanRepeat.Weekly, at, day, TimeZone: zone);
            }

            if (fields[4] == "*" && Number(fields[2], 1, 28) is { } dom)
            {
                return new PlanWhen(PlanRepeat.Monthly, at, DayOfMonth: dom, TimeZone: zone);
            }
        }

        return new PlanWhen(PlanRepeat.Cron, Cron: string.Join(' ', fields), TimeZone: zone);
    }

    /// <summary>The expression and the zone of a cron text (<c>CRON_TZ=zone expr</c>); the zone is null for UTC.</summary>
    public static (string Expression, string? Zone) SplitZone(string? cron)
    {
        var text = (cron ?? string.Empty).Trim();
        if (!text.StartsWith(ZonePrefix, StringComparison.Ordinal))
        {
            return (text, null);
        }

        var space = text.IndexOf(' ');
        var zone = space < 0 ? text[ZonePrefix.Length..] : text[ZonePrefix.Length..space];
        return (space < 0 ? string.Empty : text[(space + 1)..].Trim(), zone is "UTC" or "Etc/UTC" or "" ? null : zone);
    }

    /// <summary>In plain words: "Every day at 03:00", "Every week on Sunday at 03:00", "Every month on the 1st at 03:00", "By hand only", "Cron 0 */6 * * *".</summary>
    public string Describe()
    {
        var at = Clock(MinuteOfDay);
        return Repeat switch
        {
            PlanRepeat.Manual => "By hand only",
            PlanRepeat.Weekly => $"Every week on {Weekday} at {at}",
            PlanRepeat.Monthly => $"Every month on the {Ordinal(DayOfMonth)} at {at}",
            PlanRepeat.Cron => $"Cron {Cron}",
            _ => $"Every day at {at}",
        };
    }

    /// <summary>The zone in words for the lists ("UTC" or the zone's name); null for a plan run by hand.</summary>
    public string? ZoneLabel => Repeat == PlanRepeat.Manual ? null : IsUtc ? "UTC" : TimeZone;

    /// <summary>What is wrong with it, or null.</summary>
    public string? Problem()
    {
        if (MinuteOfDay is < 0 or >= 24 * 60)
        {
            return "Please choose a time of day.";
        }

        if (Repeat == PlanRepeat.Monthly && DayOfMonth is < 1 or > 28)
        {
            return "Choose a day of the month from 1 to 28 (every month has those).";
        }

        if (Repeat == PlanRepeat.Cron && CronProblem(Cron) is { } cron)
        {
            return cron;
        }

        if (!IsUtc && !System.TimeZoneInfo.TryFindSystemTimeZoneById(TimeZone!, out _))
        {
            return $"The time zone {TimeZone} is not known.";
        }

        return null;
    }

    private static readonly Regex CronField = new(@"^[0-9A-Za-z*/,\-?#LW]+$", RegexOptions.CultureInvariant);

    /// <summary>A quick look at an advanced expression (the engine checks it exactly): five fields of the characters cron knows.</summary>
    public static string? CronProblem(string? cron)
    {
        var fields = (cron ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length != 5 || fields.Any(f => !CronField.IsMatch(f)))
        {
            return "A cron expression has five fields: minute, hour, day of the month, month and day of the week, like 0 3 * * *.";
        }

        return null;
    }

    public static string Clock(int minuteOfDay) => TimeSpan.FromMinutes(minuteOfDay).ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    public static string Ordinal(int day) => day + (day % 100 is 11 or 12 or 13 ? "th" : (day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" });

    private static int? Number(string text, int min, int max)
        => int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= min && n <= max ? n : null;

    private static DayOfWeek? WeekdayOf(string text)
    {
        if (Number(text, 0, 7) is { } n)
        {
            return (DayOfWeek)(n % 7);
        }

        return text.ToUpperInvariant() switch
        {
            "SUN" => DayOfWeek.Sunday,
            "MON" => DayOfWeek.Monday,
            "TUE" => DayOfWeek.Tuesday,
            "WED" => DayOfWeek.Wednesday,
            "THU" => DayOfWeek.Thursday,
            "FRI" => DayOfWeek.Friday,
            "SAT" => DayOfWeek.Saturday,
            _ => null,
        };
    }
}

/// <summary>
/// How many backups a plan keeps, per app and per volume: the last <see cref="Last"/>, and/or the newest of each of the last <see cref="Daily"/> days,
/// <see cref="Weekly"/> weeks and <see cref="Monthly"/> months (restic's <c>forget</c>). All zero keeps every backup.
/// </summary>
public sealed record PlanKeep(int Last, int Daily = 0, int Weekly = 0, int Monthly = 0)
{
    public const int Max = 1000;

    public static PlanKeep LastOf(int count) => new(count);

    /// <summary>Daily for 7 days, weekly for 4 weeks (and monthly for 6 months): the usual tiers.</summary>
    public static PlanKeep Tiers => new(0, 7, 4, 6);

    public bool Tiered => Daily > 0 || Weekly > 0 || Monthly > 0;

    public bool KeepsEverything => Last <= 0 && !Tiered;

    public string Describe()
    {
        if (KeepsEverything)
        {
            return "Every backup";
        }

        var parts = new List<string>();
        if (Daily > 0) { parts.Add($"daily for {Daily} day{(Daily == 1 ? "" : "s")}"); }
        if (Weekly > 0) { parts.Add($"weekly for {Weekly} week{(Weekly == 1 ? "" : "s")}"); }
        if (Monthly > 0) { parts.Add($"monthly for {Monthly} month{(Monthly == 1 ? "" : "s")}"); }
        if (Last > 0) { parts.Insert(0, Last == 1 ? "the last one" : $"the last {Last}"); }
        var text = string.Join(", ", parts);
        return char.ToUpperInvariant(text[0]) + text[1..];
    }

    public string? Problem()
    {
        if (new[] { Last, Daily, Weekly, Monthly }.Any(n => n is < 0 or > Max))
        {
            return $"Keep between 0 and {Max}.";
        }

        return KeepsEverything ? "Keep at least one backup: the last N, or daily, weekly or monthly ones." : null;
    }

    /// <summary>
    /// Which backups the rule keeps, newest first: the newest <see cref="Last"/>, plus the newest of each of the most recent <see cref="Daily"/> days (and weeks,
    /// months) that have a backup. The same rule as the engine's; MatOS's own runner uses it for the plans it runs itself.
    /// </summary>
    public IReadOnlySet<T> Select<T>(IEnumerable<T> backups, Func<T, DateTime> at) where T : notnull
    {
        var list = backups.OrderByDescending(at).ToList();
        if (KeepsEverything)
        {
            return list.ToHashSet();
        }

        var keep = list.Take(Math.Max(Last, 0)).ToHashSet();
        void Bucket(int count, Func<DateTime, string> key)
        {
            if (count <= 0)
            {
                return;
            }

            foreach (var newest in list.GroupBy(b => key(at(b))).Take(count).Select(g => g.First()))
            {
                keep.Add(newest);
            }
        }

        Bucket(Daily, d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Bucket(Weekly, d => $"{ISOWeek.GetYear(d)}-{ISOWeek.GetWeekOfYear(d)}");
        Bucket(Monthly, d => d.ToString("yyyy-MM", CultureInfo.InvariantCulture));
        return keep;
    }
}

/// <summary>The last run of a plan: when, whether it worked (null: not known), how much it wrote, and the engine's summary.</summary>
public sealed record PlanRun(DateTime AtUtc, bool? Ok, long? Bytes, string? Message);

/// <summary>
/// A backup plan: <b>what</b> + <b>when</b> + <b>where</b> (docs/ARCHITECTURE.md "Backup plans"). <see cref="Id"/> is <c>&lt;engine&gt;:&lt;id there&gt;</c>;
/// <see cref="TargetId"/> null = this machine. <see cref="Ours"/>: MatOS made it (it changes and deletes only those).
/// </summary>
public sealed record BackupPlan(
    string Id,
    string Engine,
    string Name,
    PlanWhat What,
    PlanWhen When,
    PlanKeep Keep,
    long? TargetId,
    bool StopApps,
    bool Enabled,
    bool Ours,
    PlanRun? LastRun,
    DateTime? NextRunUtc,
    bool Running);

/// <summary>What the plan form saves. <see cref="Id"/> is empty for a new plan.</summary>
public sealed class PlanInput
{
    public string? Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public PlanWhat What { get; set; } = PlanWhat.Everything;

    public PlanWhen When { get; set; } = PlanWhen.Nightly();

    public PlanKeep Keep { get; set; } = PlanKeep.LastOf(7);

    /// <summary>A backup target's id; null = this machine.</summary>
    public long? TargetId { get; set; }

    public bool StopApps { get; set; } = true;

    public bool Enabled { get; set; } = true;

    public static PlanInput From(BackupPlan plan) => new()
    {
        Id = plan.Id,
        Name = plan.Name,
        What = plan.What,
        When = plan.When,
        Keep = plan.Keep,
        TargetId = plan.TargetId,
        StopApps = plan.StopApps,
        Enabled = plan.Enabled,
    };

    /// <summary>What is wrong with it, or null.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            return "Please enter a name.";
        }

        if (Name.Trim().Length > 200 || Name.Any(char.IsControl))
        {
            return "The name is at most 200 characters, on one line.";
        }

        if (What.IsEmpty)
        {
            return "Choose what to back up: all apps, some apps or some volumes.";
        }

        return When.Problem() ?? Keep.Problem();
    }

    /// <summary>
    /// Whether the plan needs the plans of the engine (MatDock apiVersion 10): an older one knows a daily or weekly backup of one app or all apps,
    /// keeping the last N.
    /// </summary>
    public bool NeedsPlanApi()
        => What.Volumes.Count > 0
           || (!What.AllApps && What.Apps.Count != 1)
           || When.Repeat is not (PlanRepeat.Daily or PlanRepeat.Weekly)
           || Keep.Tiered;

    /// <summary>A name for a new plan from what and when: "All apps every night", "Nextcloud every week".</summary>
    public static string SuggestName(PlanWhat what, PlanWhen when, Func<string, string> appName)
    {
        var subject = what.AllApps ? "All apps" : what.Apps.Count == 1 && what.Volumes.Count == 0 ? appName(what.Apps[0]) : what.Describe(appName);
        var rhythm = when.Repeat switch
        {
            PlanRepeat.Daily => when.MinuteOfDay < 6 * 60 || when.MinuteOfDay >= 22 * 60 ? "every night" : "every day",
            PlanRepeat.Weekly => "every week",
            PlanRepeat.Monthly => "every month",
            PlanRepeat.Manual => "by hand",
            _ => "on a schedule",
        };
        return $"{subject} {rhythm}";
    }
}
