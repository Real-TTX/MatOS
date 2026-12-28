using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>Who is acting right now: the person of the request (and how it came), or MatOS itself.</summary>
public sealed record AuditActor(string Name, long? UserId, string? Ip, string Via, string? RequestId)
{
    public static AuditActor System { get; } = new("MatOS", null, null, AuditVia.System, null);
}

/// <summary>Says who acts (the web layer reads the request; without one it is MatOS) and remembers that a request wrote its own entry.</summary>
public interface IAuditContext
{
    AuditActor Actor { get; }

    /// <summary>The request has its own entry: the general one of <c>AuditMiddleware</c> is not needed.</summary>
    void MarkRecorded();
}

/// <summary>Outside a request: MatOS itself.</summary>
public sealed class SystemAuditContext : IAuditContext
{
    public AuditActor Actor => AuditActor.System;

    public void MarkRecorded()
    {
    }
}

/// <summary>
/// The audit log (docs/ARCHITECTURE.md "Logging"): who did what, from where and how it ended. The services call it for the actions that matter (an install,
/// a person, a source, the App Builder ...); every other change a person makes through a page or the API gets a general entry from the web layer. An entry
/// is written at once and a line goes to the log as well. Never put a secret into the target or the detail: they are redacted, but they are words for people.
/// </summary>
public sealed class AuditLog
{
    private readonly LogStore _store;
    private readonly IAuditContext _context;
    private readonly ILogger _logger;

    public AuditLog(LogStore store, IAuditContext context, ILoggerFactory loggers)
    {
        _store = store;
        _context = context;
        _logger = loggers.CreateLogger(LogAreas.AuditCategory);
    }

    public AuditActor Actor => _context.Actor;

    /// <summary>Records an action that worked.</summary>
    public void Record(string action, string? target = null, string? detail = null, string? app = null)
        => Record(action, target, detail, AuditOutcome.Succeeded, app);

    /// <summary>Records an action that did not work, with the reason.</summary>
    public void Failed(string action, string? target, string? reason, string? app = null)
        => Record(action, target, reason, AuditOutcome.Failed, app);

    public void Record(string action, string? target, string? detail, AuditOutcome outcome, string? app = null, AuditActor? actor = null)
    {
        var who = actor ?? _context.Actor;
        var record = new AuditRecord
        {
            Time = DateTime.UtcNow,
            Actor = Cut(who.Name, 200),
            UserId = who.UserId,
            Ip = who.Ip,
            Via = who.Via,
            Action = Cut(action, 100),
            Target = target is null ? null : Cut(LogRedactor.Redact(target), 300),
            Detail = detail is null ? null : Cut(LogRedactor.Redact(detail), 2_000),
            Outcome = outcome,
            RequestId = who.RequestId,
            App = app,
        };

        _context.MarkRecorded();
        try
        {
            _store.AddAudit(record);
        }
        catch (Exception ex)
        {
            // The action itself is done: a full disk must not undo it. The line below still says what happened.
            _logger.LogError(ex, "An entry of the audit log could not be written");
        }

        var level = outcome == AuditOutcome.Succeeded ? LogLevel.Information : LogLevel.Warning;
        using (_logger.BeginScope(new Dictionary<string, object?> { [LogScope.AppKey] = app }))
        {
            _logger.Log(level, "{Actor} ({Via}) {Action} {AuditTarget}: {Outcome}{Detail}", record.Actor, record.Via, record.Action, record.Target ?? string.Empty,
                outcome, record.Detail is null ? string.Empty : " - " + record.Detail);
        }
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max];
}

/// <summary>The words of the actions of the audit log (<c>app.install</c> is "Installed an app"); an unknown action is shown as it is.</summary>
public static class AuditActions
{
    private static readonly Dictionary<string, string> Words = new(StringComparer.Ordinal)
    {
        ["app.install"] = "Installed an app",
        ["app.update"] = "Updated an app",
        ["app.uninstall"] = "Removed an app",
        ["app.retry"] = "Tried an install again",
        ["app.start"] = "Started an app",
        ["app.stop"] = "Stopped an app",
        ["app.restart"] = "Restarted an app",
        ["app.move"] = "Moved an app to another node",
        ["app.settings"] = "Changed an app",
        ["app.folders"] = "Changed the folders of an app",
        ["app.networks"] = "Changed the networks of an app",
        ["app.share"] = "Shared an app",
        ["builder.build"] = "Built a version of an app",
        ["files.job"] = "Copied, moved or deleted files",
        ["backup.run"] = "Backed up",
        ["backup.restore"] = "Restored a backup",
        ["backup.delete"] = "Deleted a backup",
        ["backup.plan"] = "Saved a backup plan",
        ["backup.plan.delete"] = "Deleted a backup plan",
        ["backup.target"] = "Saved a backup target",
        ["backup.target.delete"] = "Deleted a backup target",
        ["volume.create"] = "Made a volume",
        ["volume.change"] = "Changed a volume",
        ["volume.delete"] = "Removed a volume",
        ["volume.assign"] = "Gave a volume to an app",
        ["network.create"] = "Made a group of networks",
        ["network.change"] = "Renamed a group of networks",
        ["network.delete"] = "Removed a group of networks",
        ["node.add"] = "Added a node",
        ["node.key"] = "Gave a node a new key",
        ["node.remove"] = "Removed a node",
        ["node.restart"] = "Restarted a node",
        ["source.add"] = "Added an app source",
        ["source.change"] = "Changed an app source",
        ["source.remove"] = "Removed an app source",
        ["source.fetch"] = "Fetched an app source",
        ["builder.new"] = "Started an app in the App Builder",
        ["builder.prompt"] = "Asked the App Builder for a change",
        ["builder.install"] = "Installed a built app",
        ["builder.apply"] = "Applied a version of a built app",
        ["builder.use"] = "Took back a version of a built app",
        ["builder.settings"] = "Changed a built app",
        ["builder.remove"] = "Removed a built app",
        ["update.check"] = "Looked for updates",
        ["update.apps"] = "Updated apps",
        ["update.all"] = "Updated everything",
        ["update.matos"] = "Updated MatOS",
        ["update.host"] = "Updated this computer",
        ["update.settings"] = "Changed the automatic updates",
        ["host.restart"] = "Restarted this computer",
        ["job.cancel"] = "Cancelled a task",
        ["person.create"] = "Added a person",
        ["person.change"] = "Changed a person",
        ["person.delete"] = "Removed a person",
        ["person.access"] = "Changed what a person may use",
        ["group.create"] = "Added a group",
        ["group.change"] = "Changed a group",
        ["group.delete"] = "Removed a group",
        ["user.create"] = "Added an account of MatOS",
        ["user.change"] = "Changed an account of MatOS",
        ["user.delete"] = "Removed an account of MatOS",
        ["token.create"] = "Made an access token",
        ["token.revoke"] = "Revoked an access token",
        ["device.connect"] = "Connected a device",
        ["device.disconnect"] = "Disconnected a device",
        ["signin"] = "Signed in",
        ["signin.failed"] = "Sign-in failed",
        ["signout"] = "Signed out",
        ["password.change"] = "Changed the password",
        ["settings.change"] = "Changed the settings",
        ["settings.logs"] = "Changed the settings of the log",
        ["logs.download"] = "Downloaded the log",
        ["mcp.tool"] = "Used an MCP tool",
        ["request"] = "Changed something",
    };

    public static string Describe(string action) => Words.TryGetValue(action, out var words) ? words : action;

    /// <summary>The kinds for the filter of the page: the part before the first dot.</summary>
    public static IReadOnlyList<(string Kind, string Name)> Kinds { get; } =
    [
        ("app", "Apps"),
        ("backup", "Backups"),
        ("volume", "Volumes"),
        ("network", "Networks"),
        ("node", "Nodes"),
        ("source", "App sources"),
        ("builder", "App Builder"),
        ("files", "Files"),
        ("job", "Other jobs"),
        ("update", "Updates"),
        ("host", "This computer"),
        ("person", "People"),
        ("group", "Groups"),
        ("user", "Accounts of MatOS"),
        ("token", "Access tokens"),
        ("device", "Devices"),
        ("signin", "Sign-ins"),
        ("settings", "Settings"),
        ("logs", "Logs"),
        ("mcp", "MCP"),
        ("request", "Other changes"),
    ];
}
