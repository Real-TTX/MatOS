namespace MatOS.Core.Notifications;

/// <summary>A kind of notification as the rules of a person show it: its id, its words, and whether only administrators get it.</summary>
public sealed record NotificationKind(string Id, string Label, string Description, bool AdminOnly);

/// <summary>
/// The kinds of notification (docs/ARCHITECTURE.md "Notifications"). MatOS raises the first ones itself; <see cref="App"/> is every notification an app hands to
/// MatOS through <c>notify</c>. The rules of a person choose by kind and severity which channel gets it.
/// </summary>
public static class NotificationKinds
{
    public const string BackupFailed = "backup.failed";
    public const string UpdateAvailable = "update.available";
    public const string UpdateInstalled = "update.installed";
    public const string AppDown = "app.down";
    public const string ReachFailed = "reach.failed";
    public const string Certificate = "certificate";
    public const string NodeDown = "node.down";
    public const string Dns = "dns";

    /// <summary>A notification of an app (through <c>notify</c>).</summary>
    public const string App = "app";

    /// <summary>The test a person sends themself from the rules.</summary>
    public const string Test = "test";

    public static readonly IReadOnlyList<NotificationKind> All =
    [
        new(BackupFailed, "Backups", "A backup failed.", true),
        new(UpdateAvailable, "Updates available", "A newer MatOS, updates of this computer, or of the apps.", true),
        new(UpdateInstalled, "Updates installed", "What the automatic updates did in the night.", true),
        new(AppDown, "Apps and engines down", "An app or an engine stopped running.", true),
        new(ReachFailed, "Reached from anywhere", "The apps cannot be reached from the internet.", true),
        new(Certificate, "Certificates", "A certificate is close to its end, or could not be made.", true),
        new(NodeDown, "Nodes", "A node cannot be reached.", true),
        new(Dns, "DNS records", "A record of your domain could not be updated, or its zone keeps addresses too long.", true),
        new(App, "From your apps", "What the apps tell you themselves.", false),
    ];

    /// <summary>The kind of the id, or null (the test is no kind of the rules: it always comes).</summary>
    public static NotificationKind? Find(string? id) => All.FirstOrDefault(k => string.Equals(k.Id, id, StringComparison.Ordinal));

    /// <summary>Whether only administrators get the kind; an unknown kind is treated as one.</summary>
    public static bool IsAdminOnly(string kind) => kind != Test && (Find(kind)?.AdminOnly ?? true);
}
