using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>
/// The settings of the log (<c>SystemConfig.Logging</c>, the page Settings, Logs): how much is kept, per area as well, and for how long.
/// docs/ARCHITECTURE.md "Logging".
/// </summary>
public sealed class LogSettings
{
    public const int DefaultKeepDays = 14;
    public const int DefaultAuditKeepDays = 365;
    public const int DefaultJobKeepDays = 90;
    public const int DefaultMaxMegabytes = 200;

    /// <summary>The least level that is kept (<see cref="LogLevel"/> by name): <c>Information</c> unless the person chose another.</summary>
    public string Level { get; set; } = nameof(LogLevel.Information);

    /// <summary>The level of an area that differs (<see cref="LogAreas"/> ids); an area that is not named follows <see cref="Level"/>.</summary>
    public Dictionary<string, string> Areas { get; set; } = new();

    /// <summary>Days the lines of the log are kept.</summary>
    public int KeepDays { get; set; } = DefaultKeepDays;

    /// <summary>Days the entries of the audit log are kept.</summary>
    public int AuditKeepDays { get; set; } = DefaultAuditKeepDays;

    /// <summary>Days a finished job (its log) is kept.</summary>
    public int JobKeepDays { get; set; } = DefaultJobKeepDays;

    /// <summary>The most the file of the log may take; the oldest lines go first.</summary>
    public int MaxMegabytes { get; set; } = DefaultMaxMegabytes;

    /// <summary>The levels a person can choose, from the most to the least.</summary>
    public static IReadOnlyList<LogLevel> Choices { get; } = [LogLevel.Trace, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error, LogLevel.Critical];

    /// <summary>A level by name; <paramref name="fallback"/> when it is not one (or <c>None</c>).</summary>
    public static LogLevel Parse(string? value, LogLevel fallback)
        => Enum.TryParse<LogLevel>(value, ignoreCase: true, out var level) && level != LogLevel.None && Enum.IsDefined(level) ? level : fallback;

    /// <summary>The least level kept of <paramref name="category"/>: its area's own, else the general one; the framework never below Warning unless its area asks.</summary>
    public LogLevel MinimumFor(string? category)
    {
        var general = Parse(Level, LogLevel.Information);
        var area = LogAreas.Of(category);
        if (Areas.TryGetValue(area, out var own) && Parse(own, LogLevel.None) is var level && level != LogLevel.None)
        {
            return level;
        }

        return LogAreas.IsFramework(category) || IsLibrary(category) ? (LogLevel)Math.Max((int)general, (int)LogLevel.Warning) : general;
    }

    /// <summary>The settings checked: the days and the size within bounds, unknown areas and levels dropped.</summary>
    public LogSettings Normalized()
    {
        return new LogSettings
        {
            Level = Parse(Level, LogLevel.Information).ToString(),
            Areas = Areas
                .Where(a => LogAreas.IsKnown(a.Key) && Parse(a.Value, LogLevel.None) != LogLevel.None)
                .ToDictionary(a => a.Key, a => Parse(a.Value, LogLevel.Information).ToString()),
            KeepDays = Math.Clamp(KeepDays, 1, 365),
            AuditKeepDays = Math.Clamp(AuditKeepDays, 7, 3650),
            JobKeepDays = Math.Clamp(JobKeepDays, 7, 3650),
            MaxMegabytes = Math.Clamp(MaxMegabytes, 10, 10_000),
        };
    }

    private static bool IsLibrary(string? category) => category?.StartsWith("ModelContextProtocol", StringComparison.Ordinal) == true;
}

/// <summary>
/// The settings of the log while MatOS runs: the logger asks it for every line (a singleton without dependencies, so the logger can have it; the
/// settings arrive through <see cref="Apply"/> when MatOS starts and whenever they are saved).
/// </summary>
public sealed class LogLevels
{
    // The settings and the levels worked out from them change together: a line asks one state, so a level of the settings before is never kept in the cache of
    // the new ones (a cache that is cleared beside a new value could get an old level back from a line that read the old settings).
    private volatile State _state = new(new LogSettings().Normalized());

    public LogSettings Current => _state.Settings;

    public void Apply(LogSettings settings) => _state = new State(settings.Normalized());

    public bool IsEnabled(string category, LogLevel level)
    {
        var state = _state;
        return level != LogLevel.None && level >= state.Minimum.GetOrAdd(category, state.Settings.MinimumFor);
    }

    private sealed class State(LogSettings settings)
    {
        public LogSettings Settings { get; } = settings;

        public ConcurrentDictionary<string, LogLevel> Minimum { get; } = new(StringComparer.Ordinal);
    }
}
