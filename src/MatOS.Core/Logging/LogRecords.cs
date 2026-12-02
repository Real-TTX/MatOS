using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>One line of the kept log, already without its secrets. The scope says where it happened: the request, the person, the app, the job, the engine.</summary>
public sealed record LogRecord
{
    public long Id { get; init; }

    public DateTime Time { get; init; }

    public LogLevel Level { get; init; }

    public string Area { get; init; } = LogAreas.System;

    public string Category { get; init; } = string.Empty;

    public int EventId { get; init; }

    public string Message { get; init; } = string.Empty;

    public string? Exception { get; init; }

    public string? RequestId { get; init; }

    public string? User { get; init; }

    /// <summary>The slug of the app the line is about.</summary>
    public string? App { get; init; }

    public long? JobId { get; init; }

    /// <summary>The engine or service a call went to (<c>MatDock</c>, <c>registry-1.docker.io</c>).</summary>
    public string? Target { get; init; }
}

/// <summary>How an action of the audit log ended.</summary>
public enum AuditOutcome
{
    Succeeded = 0,
    Failed = 1,
    Denied = 2,
}

/// <summary>One entry of the audit log: who did what, from where and how it ended. Never a secret: the names and words of the action only.</summary>
public sealed record AuditRecord
{
    public long Id { get; init; }

    public DateTime Time { get; init; }

    /// <summary>The person (their name or e-mail), <c>MatOS</c> for what MatOS did by itself, or the app that called.</summary>
    public string Actor { get; init; } = string.Empty;

    public long? UserId { get; init; }

    public string? Ip { get; init; }

    /// <summary>How it came: <c>web</c> (a page), <c>api</c>, <c>mcp</c> (an AI client), <c>system</c>.</summary>
    public string Via { get; init; } = AuditVia.Web;

    /// <summary>What was done, as <c>area.verb</c> (<c>app.install</c>); <see cref="AuditActions"/> has the words.</summary>
    public string Action { get; init; } = string.Empty;

    /// <summary>What it was done to (an app's name, a person, a page).</summary>
    public string? Target { get; init; }

    public string? Detail { get; init; }

    public AuditOutcome Outcome { get; init; }

    public string? RequestId { get; init; }

    public string? App { get; init; }
}

/// <summary>The ways an action reaches MatOS.</summary>
public static class AuditVia
{
    public const string Web = "web";
    public const string Api = "api";
    public const string Mcp = "mcp";
    public const string System = "system";
}

/// <summary>A filter of the kept log (the Logs page, the log of an app, the download).</summary>
public sealed record LogQuery
{
    public string? Search { get; init; }

    /// <summary>The least level shown.</summary>
    public LogLevel? Level { get; init; }

    public string? Area { get; init; }

    public DateTime? From { get; init; }

    public DateTime? To { get; init; }

    public string? App { get; init; }

    public long? JobId { get; init; }

    public string? RequestId { get; init; }

    public bool Descending { get; init; } = true;

    public int Skip { get; init; }

    public int Take { get; init; } = 50;
}

/// <summary>A filter of the audit log.</summary>
public sealed record AuditQuery
{
    public string? Search { get; init; }

    /// <summary>The area of the action (<c>app</c> for <c>app.install</c>).</summary>
    public string? Kind { get; init; }

    public AuditOutcome? Outcome { get; init; }

    public DateTime? From { get; init; }

    public DateTime? To { get; init; }

    public string? App { get; init; }

    public bool Descending { get; init; } = true;

    public int Skip { get; init; }

    public int Take { get; init; } = 50;
}

/// <summary>A page of a query: the rows, how many match and how many there are at all.</summary>
public sealed record LogPage<T>(IReadOnlyList<T> Items, int Matching, int Total);

/// <summary>The kept log as text and as JSON lines (the download). Pure.</summary>
public static class LogFormat
{
    /// <summary>The short name of a level (<c>INFO</c>).</summary>
    public static string LevelName(LogLevel level) => level switch
    {
        LogLevel.Trace => "TRACE",
        LogLevel.Debug => "DEBUG",
        LogLevel.Information => "INFO",
        LogLevel.Warning => "WARN",
        LogLevel.Error => "ERROR",
        LogLevel.Critical => "CRIT",
        _ => level.ToString().ToUpperInvariant(),
    };

    /// <summary>A line of text: time (UTC), level, area, the scope in brackets, the message; the error below it, indented.</summary>
    public static string Line(LogRecord record)
    {
        var text = new StringBuilder();
        text.Append(record.Time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture))
            .Append(' ').Append(LevelName(record.Level).PadRight(5))
            .Append(' ').Append(record.Area);
        var scope = Scope(record);
        if (scope.Length > 0)
        {
            text.Append(" [").Append(scope).Append(']');
        }

        text.Append(' ').Append(record.Message.ReplaceLineEndings("\n    "));
        if (!string.IsNullOrEmpty(record.Exception))
        {
            text.Append("\n    ").Append(record.Exception.ReplaceLineEndings("\n    "));
        }

        return text.ToString();
    }

    /// <summary>The scope of a line in words: <c>app=wiki job=12 user=admin@example.com request=0HN...</c>.</summary>
    public static string Scope(LogRecord record)
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(record.App))
        {
            parts.Add("app=" + record.App);
        }

        if (record.JobId is { } job)
        {
            parts.Add("job=" + job.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(record.Target))
        {
            parts.Add("to=" + record.Target);
        }

        if (!string.IsNullOrEmpty(record.User))
        {
            parts.Add("user=" + record.User);
        }

        if (!string.IsNullOrEmpty(record.RequestId))
        {
            parts.Add("request=" + record.RequestId);
        }

        return string.Join(' ', parts);
    }

    public static string Text(IEnumerable<LogRecord> records) => string.Join('\n', records.Select(Line)) + "\n";

    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <summary>One JSON object per line (<c>.jsonl</c>), the level by name.</summary>
    public static string JsonLines(IEnumerable<LogRecord> records)
    {
        var text = new StringBuilder();
        foreach (var record in records)
        {
            text.Append(JsonSerializer.Serialize(new
            {
                time = record.Time.ToUniversalTime(),
                level = record.Level.ToString(),
                record.Area,
                record.Category,
                eventId = record.EventId == 0 ? (int?)null : record.EventId,
                record.Message,
                record.Exception,
                record.RequestId,
                record.User,
                record.App,
                record.JobId,
                record.Target,
            }, Json)).Append('\n');
        }

        return text.ToString();
    }

    public static string OutcomeName(AuditOutcome outcome) => outcome switch
    {
        AuditOutcome.Failed => "FAILED",
        AuditOutcome.Denied => "DENIED",
        _ => "OK",
    };

    /// <summary>The audit log as text, one entry per line.</summary>
    public static string AuditText(IEnumerable<AuditRecord> records)
    {
        var text = new StringBuilder();
        foreach (var r in records)
        {
            text.Append(r.Time.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss'Z'", CultureInfo.InvariantCulture))
                .Append(' ').Append(OutcomeName(r.Outcome).PadRight(6))
                .Append(' ').Append(r.Actor)
                .Append(" (").Append(r.Via).Append(string.IsNullOrEmpty(r.Ip) ? string.Empty : ", " + r.Ip).Append(')')
                .Append(' ').Append(r.Action);
            if (!string.IsNullOrEmpty(r.Target))
            {
                text.Append(' ').Append(r.Target);
            }

            if (!string.IsNullOrEmpty(r.Detail))
            {
                text.Append(": ").Append(r.Detail.ReplaceLineEndings(" "));
            }

            text.Append('\n');
        }

        return text.ToString();
    }
}
