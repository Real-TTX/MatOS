using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Notifications;
using MatOS.Core.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace MatOS.Tests;

/// <summary>The notifications (docs/ARCHITECTURE.md "Notifications"): the rules, dedupe, who gets what, the notify tokens, the binding, Web Push and the mail settings.</summary>
public sealed class NotificationTests
{
    private static readonly DateTime Now = new(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

    // ------------------------------------------------------------------ the input

    [Theory]
    [InlineData(null, NotificationSeverity.Info)]
    [InlineData("", NotificationSeverity.Info)]
    [InlineData("info", NotificationSeverity.Info)]
    [InlineData("Success", NotificationSeverity.Success)]
    [InlineData("warn", NotificationSeverity.Warning)]
    [InlineData("WARNING", NotificationSeverity.Warning)]
    [InlineData("error", NotificationSeverity.Error)]
    [InlineData("danger", NotificationSeverity.Error)]
    public void A_severity_is_read_from_its_words(string? word, NotificationSeverity expected)
        => Assert.Equal(expected, NotificationRules.ParseSeverity(word));

    [Fact]
    public void An_unknown_severity_is_refused() => Assert.Null(NotificationRules.ParseSeverity("panic"));

    [Fact]
    public void The_input_of_an_app_is_checked()
    {
        Assert.Empty(NotificationRules.Validate("Invoice paid", "€ 12", "https://bill.example.com/i/1", "invoice:1"));
        Assert.Contains("title is required.", NotificationRules.Validate("  ", null, null, null));
        Assert.Single(NotificationRules.Validate(new string('x', 201), null, null, null));
        Assert.Single(NotificationRules.Validate("t", new string('x', 2001), null, null));
        Assert.Single(NotificationRules.Validate("t", null, "javascript:alert(1)", null));
        Assert.Single(NotificationRules.Validate("t", null, null, "a\nb"));
    }

    [Theory]
    [InlineData("/Backups", "/Backups")]
    [InlineData("https://drive.example.com/x?y=1", "https://drive.example.com/x?y=1")]
    [InlineData("http://matsplit:8080/", "http://matsplit:8080/")]
    [InlineData("//evil.example.com", null)]
    [InlineData("/\\evil.example.com", null)]
    [InlineData("javascript:alert(1)", null)]
    [InlineData("data:text/html,x", null)]
    [InlineData("https://user:pw@example.com/", null)]
    [InlineData("Backups", null)]
    public void Only_safe_links_are_kept(string link, string? expected) => Assert.Equal(expected, NotificationRules.SafeLink(link));

    [Fact]
    public void A_raise_without_a_key_gets_one_of_its_own()
    {
        Assert.Equal("app.down:matsplit", NotificationRules.KeyOf(" app.down:matsplit "));
        Assert.NotEqual(NotificationRules.KeyOf(null), NotificationRules.KeyOf(null));
    }

    // ------------------------------------------------------------------ dedupe

    [Fact]
    public void Dedupe_makes_a_new_one_only_when_there_is_none_open()
    {
        Assert.Equal(RaiseOutcome.New, NotificationRules.Decide(null, NotificationSeverity.Info, Now));
        Assert.Equal(RaiseOutcome.New, NotificationRules.Decide(Row(resolved: Now.AddMinutes(-1)), NotificationSeverity.Info, Now));
        Assert.Equal(RaiseOutcome.Merge, NotificationRules.Decide(Row(), NotificationSeverity.Warning, Now));
        // Read a moment ago: quietly into it; read a day ago, or it got worse: unread again, and out once more.
        Assert.Equal(RaiseOutcome.Merge, NotificationRules.Decide(Row(read: Now.AddHours(-1)), NotificationSeverity.Warning, Now));
        Assert.Equal(RaiseOutcome.MergeAgain, NotificationRules.Decide(Row(read: Now.AddHours(-25)), NotificationSeverity.Warning, Now));
        Assert.Equal(RaiseOutcome.MergeAgain, NotificationRules.Decide(Row(), NotificationSeverity.Error, Now));
    }

    [Fact]
    public void A_cleared_one_stays_quiet_a_day_unless_it_gets_worse()
    {
        Assert.Equal(RaiseOutcome.Suppress, NotificationRules.Decide(Row(cleared: Now.AddHours(-2)), NotificationSeverity.Warning, Now));
        Assert.Equal(RaiseOutcome.New, NotificationRules.Decide(Row(cleared: Now.AddHours(-2)), NotificationSeverity.Error, Now));
        Assert.Equal(RaiseOutcome.New, NotificationRules.Decide(Row(cleared: Now.AddHours(-25)), NotificationSeverity.Warning, Now));
    }

    private static Notification Row(DateTime? read = null, DateTime? cleared = null, DateTime? resolved = null)
        => new() { Severity = NotificationSeverity.Warning, ReadAt = read ?? cleared, ClearedAt = cleared, ResolvedAt = resolved, RaisedAt = Now.AddDays(-2), LastRaisedAt = Now.AddDays(-2) };

    // ------------------------------------------------------------------ who gets it

    [Fact]
    public void Admin_only_kinds_go_to_administrators_only()
    {
        Assert.True(NotificationRules.Reaches(UserRole.Admin, NotificationKinds.BackupFailed, NotificationAudience.Admins));
        Assert.False(NotificationRules.Reaches(UserRole.User, NotificationKinds.BackupFailed, NotificationAudience.Everyone));
        Assert.False(NotificationRules.Reaches(UserRole.User, "something.new", NotificationAudience.Everyone));
        Assert.False(NotificationRules.Reaches(UserRole.User, NotificationKinds.App, NotificationAudience.Admins));
        Assert.True(NotificationRules.Reaches(UserRole.User, NotificationKinds.App, NotificationAudience.Everyone));
        Assert.True(NotificationRules.Reaches(UserRole.User, NotificationKinds.Test, NotificationAudience.Person));
        Assert.False(NotificationRules.Reaches(UserRole.Anonymous, NotificationKinds.App, NotificationAudience.Everyone));
    }

    [Fact]
    public void The_audience_names_the_people()
    {
        var admin = new User { Username = "anna@example.com", Role = UserRole.Admin };
        var user = new User { Username = "ben@example.com", Role = UserRole.User };
        Assert.True(NotificationRules.InAudience(admin, NotificationAudience.Admins, null));
        Assert.False(NotificationRules.InAudience(user, NotificationAudience.Admins, null));
        Assert.True(NotificationRules.InAudience(user, NotificationAudience.Everyone, null));
        Assert.True(NotificationRules.InAudience(user, NotificationAudience.Person, " BEN@example.com "));
        Assert.False(NotificationRules.InAudience(admin, NotificationAudience.Person, "ben@example.com"));
        Assert.Equal(NotificationAudience.Admins, NotificationAudience.Normalize(null));
        Assert.Equal(NotificationAudience.Everyone, NotificationAudience.Normalize("All"));
        Assert.Null(NotificationAudience.Normalize("world"));
    }

    // ------------------------------------------------------------------ the channels and the quiet hours

    [Fact]
    public void By_default_everything_is_in_the_list_and_warnings_go_out()
    {
        var prefs = new NotificationPreferences();
        var noon = new TimeOnly(12, 0);
        Assert.Equal([NotificationChannels.Center], NotificationRules.Channels(prefs, NotificationKinds.UpdateAvailable, NotificationSeverity.Info, noon, true));
        Assert.Equal([NotificationChannels.Center, NotificationChannels.Mail, NotificationChannels.Push],
            NotificationRules.Channels(prefs, NotificationKinds.AppDown, NotificationSeverity.Warning, noon, true));
        // No address: no mail.
        Assert.Equal([NotificationChannels.Center, NotificationChannels.Push], NotificationRules.Channels(prefs, NotificationKinds.AppDown, NotificationSeverity.Error, noon, false));
    }

    [Fact]
    public void A_kind_the_list_does_not_take_reaches_nobody()
    {
        var prefs = new NotificationPreferences { Center = new ChannelRule { Kinds = [NotificationKinds.BackupFailed] } };
        Assert.Empty(NotificationRules.Channels(prefs, NotificationKinds.App, NotificationSeverity.Error, new TimeOnly(12, 0), true));
        Assert.NotEmpty(NotificationRules.Channels(prefs, NotificationKinds.BackupFailed, NotificationSeverity.Error, new TimeOnly(12, 0), true));
        // The test always comes.
        Assert.NotEmpty(NotificationRules.Channels(prefs, NotificationKinds.Test, NotificationSeverity.Info, new TimeOnly(12, 0), true));
    }

    [Fact]
    public void Quiet_hours_hold_mail_and_push_and_errors_break_through()
    {
        var prefs = new NotificationPreferences { Quiet = new QuietHours { Enabled = true, FromMinute = 22 * 60, ToMinute = 7 * 60 } };
        Assert.Equal([NotificationChannels.Center], NotificationRules.Channels(prefs, NotificationKinds.AppDown, NotificationSeverity.Warning, new TimeOnly(23, 30), true));
        Assert.Equal(3, NotificationRules.Channels(prefs, NotificationKinds.AppDown, NotificationSeverity.Error, new TimeOnly(3, 0), true).Count);
        Assert.Equal(3, NotificationRules.Channels(prefs, NotificationKinds.AppDown, NotificationSeverity.Warning, new TimeOnly(7, 0), true).Count);
        prefs.Quiet.ErrorsBreakThrough = false;
        Assert.Single(NotificationRules.Channels(prefs, NotificationKinds.AppDown, NotificationSeverity.Error, new TimeOnly(3, 0), true));
    }

    [Theory]
    [InlineData(22 * 60, 7 * 60, 23, 0, true)]
    [InlineData(22 * 60, 7 * 60, 6, 59, true)]
    [InlineData(22 * 60, 7 * 60, 7, 0, false)]
    [InlineData(22 * 60, 7 * 60, 12, 0, false)]
    [InlineData(13 * 60, 14 * 60, 13, 30, true)]
    [InlineData(13 * 60, 14 * 60, 14, 0, false)]
    [InlineData(0, 0, 9, 0, true)]
    public void Quiet_hours_may_span_midnight(int from, int to, int hour, int minute, bool quiet)
        => Assert.Equal(quiet, new QuietHours { Enabled = true, FromMinute = from, ToMinute = to }.Covers(new TimeOnly(hour, minute)));

    [Fact]
    public void The_rules_survive_their_json_and_broken_json_is_the_defaults()
    {
        var prefs = new NotificationPreferences { Email = "anna@example.com", Mail = new ChannelRule { Enabled = false, MinSeverity = NotificationSeverity.Error, Kinds = [NotificationKinds.NodeDown] } };
        var back = NotificationPreferences.Parse(prefs.Serialize());
        Assert.Equal("anna@example.com", back.Email);
        Assert.False(back.Mail.Enabled);
        Assert.Equal(NotificationSeverity.Error, back.Mail.MinSeverity);
        Assert.Equal([NotificationKinds.NodeDown], back.Mail.Kinds);
        Assert.Contains("\"error\"", prefs.Serialize());
        Assert.Equal(NotificationSeverity.Warning, NotificationPreferences.Parse("{not json").Mail.MinSeverity);
        Assert.Equal(NotificationSeverity.Warning, NotificationPreferences.Parse(null).Push.MinSeverity);
    }

    [Fact]
    public void A_rule_with_every_kind_ticked_takes_all_kinds()
    {
        var visible = NotificationKinds.All.Select(k => k.Id).ToList();
        Assert.Null(ChannelRule.From(true, "warning", visible, visible).Kinds);
        Assert.Equal([NotificationKinds.AppDown], ChannelRule.From(true, "warning", [NotificationKinds.AppDown, "made.up"], visible).Kinds);
        Assert.Equal(NotificationSeverity.Info, ChannelRule.From(true, "nonsense", [], visible).MinSeverity);
    }

    [Fact]
    public void The_address_of_the_mail_is_the_rules_then_the_first_start_then_the_user_name()
    {
        var config = new SystemConfig { AdminEmail = "owner@example.com" };
        var admin = new User { Username = "admin", Role = UserRole.Admin };
        var user = new User { Username = "ben@example.com", Role = UserRole.User };
        Assert.Equal("owner@example.com", NotificationHub.AddressOf(admin, new NotificationPreferences(), config));
        Assert.Equal("me@example.com", NotificationHub.AddressOf(admin, new NotificationPreferences { Email = "me@example.com" }, config));
        Assert.Equal("ben@example.com", NotificationHub.AddressOf(user, new NotificationPreferences(), config));
        Assert.Null(NotificationHub.AddressOf(new User { Username = "carl", Role = UserRole.User }, new NotificationPreferences(), config));
    }

    [Fact]
    public void An_app_may_hand_over_thirty_a_minute()
    {
        var limit = new NotifyRateLimit();
        Assert.True(Enumerable.Range(0, 30).All(_ => limit.Allow(7, Now)));
        Assert.False(limit.Allow(7, Now));
        Assert.True(limit.Allow(8, Now));
        Assert.True(limit.Allow(7, Now.AddMinutes(1)));
    }

    // ------------------------------------------------------------------ the tokens of notify

    [Fact]
    public void A_token_names_its_app_and_matches_only_the_binding_it_was_made_for()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var app = new InstalledApp { Id = 42, Lifecycle = AppLifecycle.Installed, NotifySince = Now };
        var token = NotifyTokens.Make(key, app.Id, Now);
        Assert.StartsWith("mon_42_", token);
        Assert.Equal(42, NotifyTokens.AppIdOf(token));
        Assert.True(NotifyTokens.Matches(key, app, token));

        Assert.False(NotifyTokens.Matches(RandomNumberGenerator.GetBytes(32), app, token));
        Assert.False(NotifyTokens.Matches(key, app, token[..^1] + (token[^1] == 'A' ? 'B' : 'A')));
        Assert.False(NotifyTokens.Matches(key, new InstalledApp { Id = 42, Lifecycle = AppLifecycle.Installed, NotifySince = Now.AddSeconds(1) }, token));
        Assert.False(NotifyTokens.Matches(key, new InstalledApp { Id = 42, Lifecycle = AppLifecycle.Installed }, token));
        Assert.False(NotifyTokens.Matches(key, new InstalledApp { Id = 42, Lifecycle = AppLifecycle.Removing, NotifySince = Now }, token));
        Assert.NotEqual(token, NotifyTokens.Make(key, 43, Now));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("mos_abcdefghijkl")]
    [InlineData("mon_x_abcdefghijkl")]
    [InlineData("mon_0_abcdefghijkl")]
    [InlineData("mon_-1_abcdefghijkl")]
    [InlineData("mon_12abcdefghijkl")]
    public void Something_that_is_no_token_names_no_app(string? token) => Assert.Null(NotifyTokens.AppIdOf(token));

    [Fact]
    public async Task The_key_of_the_tokens_is_made_once()
    {
        var config = Config();
        var tokens = new NotifyTokens(config);
        var first = await tokens.KeyAsync(default);
        Assert.Equal(32, first.Length);
        Assert.Equal(first, await new NotifyTokens(config).KeyAsync(default));
        var app = new InstalledApp { Id = 3, Lifecycle = AppLifecycle.Installed, NotifySince = Now };
        Assert.Equal(NotifyTokens.Make(first, 3, Now), await tokens.TokenOfAsync(app, default));
        Assert.Null(await tokens.TokenOfAsync(new InstalledApp { Id = 3 }, default));
    }

    // ------------------------------------------------------------------ the binding

    [Fact]
    public void An_app_that_consumes_notify_wants_it_and_the_broker_marks_it_to_the_second()
    {
        var catalog = new CatalogApp { Id = "matbill", Name = "MatBill", Consumes = [new CatalogConsumes { Capability = Capabilities.Notify, Version = 1 }] };
        var app = new InstalledApp { Id = 5, CatalogId = "matbill", Lifecycle = AppLifecycle.Installed };
        Assert.Contains(BindingBroker.Wanted(catalog, app, null, new SystemConfig()), c => c.Capability == Capabilities.Notify);

        var at = new DateTime(2026, 11, 29, 12, 0, 0, 123, DateTimeKind.Utc);
        Assert.True(NotifyLink.Mark(app, true, at));
        Assert.Equal(new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc), app.NotifySince);
        Assert.False(NotifyLink.Mark(app, true, at.AddHours(1)));
        Assert.True(NotifyLink.Mark(app, false, at));
        Assert.Null(app.NotifySince);
        Assert.False(NotifyLink.Mark(app, false, at));
    }

    [Fact]
    public void MatOS_is_reached_by_its_container_on_the_shared_network()
    {
        Assert.Equal("http://matos:8030/api/notify", NotifyLink.InternalUrl("matos", 8030));
        Assert.Null(NotifyLink.InternalUrl(null, 8030));
    }

    [Fact]
    public async Task The_broker_lists_notify_as_given_by_MatOS()
    {
        await using var database = await TestDatabase.CreateAsync();
        var app = new InstalledApp { Slug = "matbill", Name = "MatBill", CatalogId = "matbill", Lifecycle = AppLifecycle.Installed, ProjectName = "p", NotifySince = Now };
        database.Db.InstalledApps.Add(app);
        await database.Db.SaveChangesAsync();
        var broker = new BindingBroker(database.Db, null!, null!, null!, new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()), null!, null!, null!, null!, null!);
        Assert.Equal([(Capabilities.Notify, "MatOS")], await broker.ListAsync(app, default));
        Assert.True(await broker.HasBindingAsync(app, Capabilities.Notify, default));
        Assert.False(await broker.HasBindingAsync(new InstalledApp { Id = app.Id }, Capabilities.Notify, default));
    }

    [Fact]
    public async Task An_app_that_is_not_bound_gets_no_notify_variables()
    {
        var link = new NotifyLink(new NotifyTokens(Config()), null!, null!, null!);
        Assert.Empty(await link.VariablesAsync(new InstalledApp { Id = 9, Lifecycle = AppLifecycle.Installed }, default));
    }

    // ------------------------------------------------------------------ the hub

    [Fact]
    public async Task The_hub_merges_a_raise_of_the_same_key_and_respects_roles_clear_and_resolve()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Db;
        var admin = new User { Username = "anna@example.com", DisplayName = "Anna", PasswordHash = "x", Role = UserRole.Admin };
        var user = new User { Username = "ben@example.com", DisplayName = "Ben", PasswordHash = "x", Role = UserRole.User };
        db.Users.AddRange(admin, user);
        await db.SaveChangesAsync();
        var queue = new NotificationQueue();
        var hub = new NotificationHub(db, Config(), queue);

        var down = new NotificationInput(NotificationKinds.AppDown, NotificationSeverity.Warning, "MatSplit is down", "No containers.", "/Apps", "app.down:matsplit");
        var first = await hub.RaiseAsync(down);
        Assert.Equal((1, 1, 0), (first.People, first.New, first.Merged));
        Assert.Equal(1, await hub.UnreadCountAsync(admin.Id));
        Assert.Equal(0, await hub.UnreadCountAsync(user.Id));
        Assert.True(queue.Reader.TryRead(out var work));
        Assert.True(work.Mail && work.Push);

        // The same thing again: one notification, counted twice, nothing sent again.
        var again = await hub.RaiseAsync(down);
        Assert.Equal((0, 1), (again.New, again.Merged));
        var rows = await hub.ListAsync(admin.Id);
        Assert.Single(rows);
        Assert.Equal(2, rows[0].Count);
        Assert.False(queue.Reader.TryRead(out _));

        // Cleared: a raise stays quiet; resolved: the next one is new.
        Assert.Single((await hub.ClearAsync(admin.Id, null)).Ids);
        Assert.Equal(0, (await hub.RaiseAsync(down)).People);
        Assert.Empty(await hub.ListAsync(admin.Id));
        Assert.Equal(1, await hub.ResolveAsync(NotificationHub.Self, "app.down:matsplit"));
        Assert.Equal(1, (await hub.RaiseAsync(down)).New);
        Assert.Single(await hub.ListAsync(admin.Id));

        // An app's notification for everyone reaches the user too; one for a person only them; read and clear are per person.
        var app = await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, NotificationSeverity.Info, "New invoice", null, "https://bill.example.com/1", null, NotificationAudience.Everyone), "matbill", "MatBill");
        Assert.Equal(2, app.People);
        Assert.Equal(1, (await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, NotificationSeverity.Info, "For Ben", null, null, null, NotificationAudience.Person, "ben@example.com"), "matbill", "MatBill")).People);
        Assert.Equal(2, await hub.UnreadCountAsync(user.Id));
        Assert.Equal(2, await hub.MarkReadAsync(user.Id, null));
        Assert.Equal(0, await hub.UnreadCountAsync(user.Id));
        Assert.Equal(2, await hub.UnreadCountAsync(admin.Id));
        Assert.Equal("MatBill", (await hub.ListAsync(user.Id))[0].SourceName);

        // A person who keeps everything from the list gets nothing; bad input is refused.
        user.NotificationSettings = new NotificationPreferences { Center = new ChannelRule { Enabled = false } }.Serialize();
        await db.SaveChangesAsync();
        Assert.Equal(1, (await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, NotificationSeverity.Error, "Again", null, null, null, NotificationAudience.Everyone), "matbill", "MatBill")).People);
        Assert.False((await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, NotificationSeverity.Info, "", null, null, null, "world"), "matbill", "MatBill")).Ok);
    }

    [Fact]
    public async Task The_center_reads_unreads_and_clears_by_group_and_an_undo_brings_them_back_as_they_were()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Db;
        var anna = new User { Username = "anna@example.com", DisplayName = "Anna", PasswordHash = "x", Role = UserRole.Admin };
        var ben = new User { Username = "ben@example.com", DisplayName = "Ben", PasswordHash = "x", Role = UserRole.Admin };
        db.Users.AddRange(anna, ben);
        await db.SaveChangesAsync();
        var hub = new NotificationHub(db, Config(), new NotificationQueue());
        Task<RaiseResult> Raise(string title, string source) => hub.RaiseAsync(
            new NotificationInput(NotificationKinds.App, NotificationSeverity.Info, title, null, null, null, NotificationAudience.Everyone), source, source);
        await Raise("Invoice 1", "matbill");
        await Raise("Invoice 2", "matbill");
        await Raise("A new file", "matdrive");
        Assert.Equal(3, await hub.UnreadCountAsync(anna.Id));
        async Task<Notification> Row(long id) => await db.Notifications.IgnoreQueryFilters().AsNoTracking().SingleAsync(n => n.Id == id);

        // A group read: the other app and the other person keep theirs.
        Assert.Equal(2, await hub.MarkReadAsync(anna.Id, null, source: "matbill"));
        Assert.Equal(1, await hub.UnreadCountAsync(anna.Id));
        Assert.Equal(3, await hub.UnreadCountAsync(ben.Id));

        // Unread again (a swipe to the right), and only by its person: Ben's call comes while Anna's row is read, so only the person decides.
        var invoice = (await hub.ListAsync(anna.Id)).First(n => n.Title == "Invoice 1");
        Assert.False(await hub.MarkUnreadAsync(ben.Id, invoice.Id));
        Assert.NotNull((await Row(invoice.Id)).ReadAt);
        Assert.True(await hub.MarkUnreadAsync(anna.Id, invoice.Id));
        Assert.Null((await Row(invoice.Id)).ReadAt);
        Assert.False(await hub.MarkUnreadAsync(anna.Id, invoice.Id));
        Assert.Equal(2, await hub.UnreadCountAsync(anna.Id));

        // Read and clear of the rows a page shows: only those named, only the person's own.
        var drive = (await hub.ListAsync(anna.Id)).Single(n => n.Source == "matdrive");
        var bensDrive = (await hub.ListAsync(ben.Id)).Single(n => n.Source == "matdrive");
        Assert.Equal(1, await hub.MarkReadAsync(anna.Id, null, ids: [drive.Id, bensDrive.Id]));
        Assert.Null((await Row(bensDrive.Id)).ReadAt);

        // A group cleared names its rows and a token; the token brings them back read or unread as they were.
        var cleared = await hub.ClearAsync(anna.Id, null, source: "matbill");
        Assert.Equal(2, cleared.Count);
        Assert.NotNull(cleared.Undo);
        Assert.Single(await hub.ListAsync(anna.Id));
        Assert.Equal(0, await hub.UnreadCountAsync(anna.Id));
        Assert.Equal(2, await hub.RestoreAsync(anna.Id, cleared.Undo));
        Assert.Equal(3, (await hub.ListAsync(anna.Id)).Count);
        Assert.Equal(1, await hub.UnreadCountAsync(anna.Id));
        Assert.Equal(0, await hub.RestoreAsync(anna.Id, cleared.Undo));
        Assert.Equal(0, await hub.RestoreAsync(anna.Id, "not a token"));
        Assert.Equal(new ClearResult([], null), await hub.ClearAsync(anna.Id, -1));

        // Never another person's: Ben's rows cleared, Anna holding the token of Ben's clear brings back nothing, Ben's stay cleared, and Ben gets them back.
        var bens = await hub.ClearAsync(ben.Id, null);
        Assert.Equal(3, bens.Count);
        Assert.Equal(0, await hub.RestoreAsync(anna.Id, bens.Undo));
        Assert.Empty(await hub.ListAsync(ben.Id));
        Assert.All(bens.Ids, id => Assert.Equal(UpdateState.Deleted, Row(id).Result.UpdateState));
        Assert.Equal(3, await hub.RestoreAsync(ben.Id, bens.Undo));

        // Clear all, then too late: an undo after the window leaves them cleared.
        var all = await hub.ClearAsync(anna.Id, null);
        Assert.Equal(3, all.Count);
        Assert.Empty(await hub.ListAsync(anna.Id));
        var late = NotificationRules.UndoTime(all.Undo)!.Value - NotificationRules.UndoWithin - TimeSpan.FromMinutes(1);
        foreach (var row in db.Notifications.IgnoreQueryFilters().Where(n => all.Ids.Contains(n.Id)))
        {
            row.ClearedAt = late;
        }

        await db.SaveChangesAsync();
        Assert.Equal(0, await hub.RestoreAsync(anna.Id, NotificationRules.UndoToken(late)));
        Assert.Equal(3, (await hub.ListAsync(ben.Id)).Count);
    }

    [Fact]
    public async Task The_undo_of_a_large_clear_all_brings_every_row_back()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Db;
        var anna = new User { Username = "anna@example.com", DisplayName = "Anna", PasswordHash = "x", Role = UserRole.Admin };
        db.Users.Add(anna);
        await db.SaveChangesAsync();
        var now = DateTime.UtcNow;
        for (var i = 0; i < 1500; i++)
        {
            db.Notifications.Add(new Notification { UserId = anna.Id, Kind = NotificationKinds.App, Title = "n" + i, Source = "matbill", SourceName = "MatBill", DedupeKey = "k" + i, RaisedAt = now, LastRaisedAt = now });
        }

        await db.SaveChangesAsync();
        var hub = new NotificationHub(db, Config(), new NotificationQueue());
        var all = await hub.ClearAsync(anna.Id, null);
        Assert.Equal(1500, all.Count);
        Assert.True(all.Undo!.Length < 24, "the token is small, whatever was cleared");
        Assert.Equal(0, await hub.UnreadCountAsync(anna.Id));
        Assert.Equal(1500, await hub.RestoreAsync(anna.Id, all.Undo));
        Assert.Equal(1500, await hub.UnreadCountAsync(anna.Id));
    }

    [Fact]
    public void The_token_of_an_undo_is_the_time_of_the_clear()
    {
        var at = new DateTime(2026, 12, 3, 8, 15, 30, DateTimeKind.Utc).AddTicks(1234567);
        Assert.Equal(at, NotificationRules.UndoTime(NotificationRules.UndoToken(at)));
        Assert.Null(NotificationRules.UndoTime(null));
        Assert.Null(NotificationRules.UndoTime("-5"));
        Assert.Null(NotificationRules.UndoTime("1,5"));
        Assert.Null(NotificationRules.UndoTime("99999999999999999999"));
    }

    [Fact]
    public async Task A_change_is_tried_again_while_the_database_is_busy_and_only_then()
    {
        await using var database = await TestDatabase.CreateAsync();
        var busy = new DbUpdateException("x", new Microsoft.Data.Sqlite.SqliteException("database is locked", 5));
        var calls = 0;
        var done = await DbBusy.RetryAsync(database.Db, () => ++calls < 3 ? throw busy : Task.FromResult(calls), pause: TimeSpan.Zero);
        Assert.Equal(3, done);

        // never more than the tries, and never for another failure
        calls = 0;
        await Assert.ThrowsAsync<DbUpdateException>(() => DbBusy.RetryAsync<int>(database.Db, () => { calls++; throw busy; }, pause: TimeSpan.Zero));
        Assert.Equal(DbBusy.Tries, calls);
        calls = 0;
        await Assert.ThrowsAsync<InvalidOperationException>(() => DbBusy.RetryAsync<int>(database.Db, () => { calls++; throw new InvalidOperationException(); }, pause: TimeSpan.Zero));
        Assert.Equal(1, calls);
        Assert.True(DbBusy.IsBusy(new Microsoft.Data.Sqlite.SqliteException("locked", 6)));
        Assert.False(DbBusy.IsBusy(new DbUpdateException("x", new Microsoft.Data.Sqlite.SqliteException("constraint", 19))));
    }

    [Fact]
    public async Task The_center_finds_the_icon_of_each_source()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Db;
        db.InstalledApps.Add(new InstalledApp { Slug = "films", Name = "Jellyfin", CatalogId = "jellyfin", ProjectName = "films" });
        db.InstalledApps.Add(new InstalledApp { Slug = "odd", Name = "Odd", CatalogId = "no-such-entry", ProjectName = "odd" });
        await db.SaveChangesAsync();
        var hub = new NotificationHub(db, Config(), new NotificationQueue());
        var catalog = new CatalogService(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), Microsoft.Extensions.Logging.Abstractions.NullLogger<CatalogService>.Instance);
        var icons = await hub.IconsAsync(catalog, [new Notification { Source = "matos" }, new Notification { Source = "films" }, new Notification { Source = "odd" }, new Notification { Source = "gone" }]);
        Assert.Equal("/img/logo.svg", icons["matos"]);
        Assert.Equal("/img/apps/" + catalog.IconOf("jellyfin"), icons["films"]);
        Assert.False(icons.ContainsKey("odd"));
        Assert.False(icons.ContainsKey("gone"));
    }

    [Fact]
    public void The_answer_of_a_change_has_the_unread_count_and_the_undo()
    {
        var json = JsonSerializer.Serialize(new CenterAnswer(2, 7, "638"), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal("""{"changed":2,"unread":7,"undo":"638"}""", json);
    }

    [Fact]
    public void The_page_says_when_in_words()
    {
        // built from the local clock, so the days are the same in every time zone
        var noon = DateTime.Today.AddHours(12).ToUniversalTime();
        Assert.Equal("now", NotificationRules.Ago(noon.AddSeconds(-30), noon));
        Assert.Equal("5 min", NotificationRules.Ago(noon.AddMinutes(-5), noon));
        Assert.Equal("3 h", NotificationRules.Ago(noon.AddHours(-3), noon));
        Assert.Equal("Yesterday", NotificationRules.Ago(DateTime.Today.AddDays(-1).AddHours(23).ToUniversalTime(), noon));
        Assert.Equal("Yesterday", NotificationRules.Ago(DateTime.Today.AddDays(-1).ToUniversalTime(), noon));
        var sixDays = DateTime.Today.AddDays(-6).AddHours(9);
        Assert.Equal(sixDays.ToString("dddd", System.Globalization.CultureInfo.InvariantCulture), NotificationRules.Ago(sixDays.ToUniversalTime(), noon));
        var week = DateTime.Today.AddDays(-7).AddHours(9);
        Assert.Equal(week.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), NotificationRules.Ago(week.ToUniversalTime(), noon));
        // just after midnight, an hour before is yesterday
        var early = DateTime.Today.AddMinutes(30).ToUniversalTime();
        Assert.Equal("Yesterday", NotificationRules.Ago(early.AddHours(-1), early));
    }

    [Fact]
    public void The_page_groups_by_the_app_with_the_newest_group_first()
    {
        var rows = new[]
        {
            new Notification { Id = 3, Source = "matbill", Title = "c" },
            new Notification { Id = 2, Source = "matos", Title = "b" },
            new Notification { Id = 1, Source = "matbill", Title = "a" },
        };
        var groups = NotificationRules.ByGroup(rows);
        Assert.Equal(["matbill", "matos"], groups.Select(g => g.Key));
        Assert.Equal([3L, 1L], groups[0].Select(n => n.Id));
        Assert.Equal("/img/apps/matbill.svg", NotificationRules.IconUrl("matbill.svg"));
        Assert.Equal("/builder/icon/x", NotificationRules.IconUrl("/builder/icon/x"));
        Assert.Null(NotificationRules.IconUrl(" "));
        Assert.Null(NotificationRules.GroupOf(""));
        Assert.Equal("matbill", NotificationRules.GroupOf(" matbill "));
    }

    // ------------------------------------------------------------------ MatOS's own signals

    [Fact]
    public void An_app_is_down_when_it_has_no_containers_or_a_broken_one_but_not_when_stopped()
    {
        Assert.True(SystemSignals.IsDown(RuntimeState.Missing));
        Assert.True(SystemSignals.IsDown(RuntimeState.Unhealthy));
        Assert.False(SystemSignals.IsDown(RuntimeState.Stopped));
        Assert.False(SystemSignals.IsDown(RuntimeState.Running));
    }

    [Fact]
    public void Two_bad_looks_in_a_row_count_and_a_good_one_starts_again()
    {
        var memory = new SignalMemory();
        Assert.Equal(1, memory.Strike("a", true));
        Assert.Equal(2, memory.Strike("a", true));
        Assert.Equal(0, memory.Strike("a", false));
        Assert.Equal(1, memory.Strike("a", true));
    }

    [Fact]
    public void Matcads_state_tells_about_its_certificates()
    {
        var state = new Dictionary<string, PlatformValue>
        {
            ["certificateExpiry"] = new(JsonDocument.Parse("\"2026-12-05T10:00:00+00:00\"").RootElement, "warn", null),
            ["certificateErrors"] = new(JsonDocument.Parse("2").RootElement, "error", null),
            ["routes"] = new(JsonDocument.Parse("7").RootElement, null, null),
        };
        var signals = SystemSignals.CertificateSignals(state);
        Assert.Equal(["expiry", "errors"], signals.Select(s => s.Signal.Key).ToArray());
        Assert.Equal("warn", signals[0].Signal.Level);
        Assert.Contains("2026-12-05", signals[0].Signal.Text);
        Assert.Equal("2 certificates could not be made.", signals[1].Signal.Text);
        Assert.Empty(SystemSignals.CertificateSignals(new Dictionary<string, PlatformValue>()));
    }

    [Fact]
    public void A_link_of_MatOS_in_a_mail_carries_its_address_and_the_mail_says_who_raised_it()
    {
        Assert.Equal("https://matos.example.com/Backups", NotificationDelivery.AbsoluteLink("/Backups", new SystemConfig { BaseDomain = "example.com" }));
        Assert.Null(NotificationDelivery.AbsoluteLink("/Backups", new SystemConfig()));
        Assert.Equal("https://bill.example.com/1", NotificationDelivery.AbsoluteLink("https://bill.example.com/1", new SystemConfig()));
        var text = NotificationDelivery.MailText(new Notification { Text = "No containers.", SourceName = "MatOS" }, "https://matos.example.com/Apps", new SystemConfig());
        Assert.Equal("No containers.\n\nhttps://matos.example.com/Apps\n\n-- MatOS, through MatOS. What reaches you by mail: Account, Notifications.", text);
    }

    // ------------------------------------------------------------------ the mail of MatOS

    [Fact]
    public void The_values_of_the_mail_binding_are_read_by_variable_or_by_key()
    {
        var byVariable = MatOSMail.Settings.Of(new Dictionary<string, string>
        {
            [ManagedVariables.MailHost] = "matos-matsmtp-matsmtp", [ManagedVariables.MailPort] = "2025", [ManagedVariables.MailUsername] = "matos",
            [ManagedVariables.MailPassword] = "pw", [ManagedVariables.MailFrom] = "matos@example.com", [ManagedVariables.MailTls] = "STARTTLS",
        });
        Assert.Equal(new MatOSMail.Settings("matos-matsmtp-matsmtp", 2025, "matos", "pw", "matos@example.com", "starttls"), byVariable);

        var byKey = MatOSMail.Settings.Of(new Dictionary<string, string> { ["host"] = "h", ["username"] = "u", ["password"] = "p", ["from"] = "a@x.de, b@x.de", ["port"] = "nope" });
        Assert.Equal(new MatOSMail.Settings("h", MatSmtpClient.DefaultSmtpPort, "u", "p", "a@x.de", "none"), byKey);
        Assert.Null(MatOSMail.Settings.Of(new Dictionary<string, string> { ["host"] = "h" }));
    }

    [Theory]
    [InlineData("anna@example.com", true)]
    [InlineData(" anna@example.com ", true)]
    [InlineData("anna", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("a@b.de\r\nBcc: x@y.de", false)]
    public void Only_an_address_is_written_to(string? address, bool ok) => Assert.Equal(ok, MatOSMail.AccountLike(address));

    // ------------------------------------------------------------------ Web Push

    [Fact]
    public void A_push_message_is_encrypted_so_that_the_browser_can_read_it()
    {
        using var browser = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var uaPublic = WebPush.PublicPoint(browser.ExportParameters(false));
        var auth = RandomNumberGenerator.GetBytes(16);
        using var server = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        var salt = RandomNumberGenerator.GetBytes(16);
        var payload = Encoding.UTF8.GetBytes("{\"title\":\"MatSplit is down\"}");

        var body = WebPush.Encrypt(payload, uaPublic, auth, server, salt);
        Assert.Equal(salt, body[..16]);
        Assert.Equal(4096u, BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(16, 4)));
        Assert.Equal(65, body[20]);
        Assert.Equal(WebPush.PublicPoint(server.ExportParameters(false)), body[21..86]);
        Assert.Equal(payload, Decrypt(body, browser, uaPublic, auth));
    }

    [Fact]
    public void The_encryption_gives_the_example_of_rfc_8291()
    {
        // RFC 8291, Appendix A.
        var plaintext = Encoding.ASCII.GetBytes("When I grow up, I want to be a watermelon");
        var asPrivate = B64("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw");
        var asPublic = B64("BP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A8");
        var uaPublic = B64("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4");
        var salt = B64("DGv6ra1nlYgDCS1FRnbzlw");
        var auth = B64("BTBZMqHH6r4Tts7J_aSIgg");
        using var server = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = asPrivate,
            Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] },
        });
        var body = WebPush.Encrypt(plaintext, uaPublic, auth, server, salt);
        Assert.Equal(
            "DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN",
            NotifyTokens.Base64Url(body));
    }

    [Fact]
    public void The_vapid_header_is_a_jwt_signed_by_the_key_of_MatOS()
    {
        var (privateKey, publicKey) = WebPush.NewVapidKeys();
        Assert.Equal(publicKey, WebPush.PublicKeyOf(privateKey));
        var header = WebPush.VapidHeader("https://fcm.googleapis.com/fcm/send/abc", privateKey, "mailto:anna@example.com", new DateTimeOffset(Now));
        Assert.StartsWith("vapid t=", header);
        Assert.EndsWith(", k=" + publicKey, header);

        var jwt = header["vapid t=".Length..header.IndexOf(", k=", StringComparison.Ordinal)];
        var parts = jwt.Split('.');
        var claims = JsonDocument.Parse(B64(parts[1])).RootElement;
        Assert.Equal("https://fcm.googleapis.com", claims.GetProperty("aud").GetString());
        Assert.Equal("mailto:anna@example.com", claims.GetProperty("sub").GetString());
        Assert.Equal(new DateTimeOffset(Now).AddHours(12).ToUnixTimeSeconds(), claims.GetProperty("exp").GetInt64());

        var point = B64(publicKey);
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = point[1..33], Y = point[33..65] } });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), B64(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Theory]
    [InlineData("https://fcm.googleapis.com/fcm/send/abc", true)]
    [InlineData("https://updates.push.services.mozilla.com/wpush/v2/x", true)]
    [InlineData("http://fcm.googleapis.com/fcm/send/abc", false)]
    [InlineData("https://127.0.0.1/x", false)]
    [InlineData("https://localhost/x", false)]
    [InlineData("https://matos.local/x", false)]
    [InlineData("https://intranet/x", false)]
    [InlineData("https://u:p@fcm.googleapis.com/x", false)]
    [InlineData("", false)]
    public void Only_a_push_service_on_the_internet_is_called(string endpoint, bool ok) => Assert.Equal(ok, WebPush.UsableEndpoint(endpoint));

    /// <summary>What the browser does (RFC 8291 from its side): the key from its private key and the sender's public key in the header, then AES-GCM.</summary>
    private static byte[] Decrypt(byte[] body, ECDiffieHellman browser, byte[] uaPublic, byte[] auth)
    {
        var salt = body[..16];
        var asPublic = body[21..86];
        using var sender = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = asPublic[1..33], Y = asPublic[33..65] } });
        var secret = browser.DeriveRawSecretAgreement(sender.PublicKey);
        var prkKey = HMACSHA256.HashData(auth, secret);
        var ikm = HMACSHA256.HashData(prkKey, (byte[])[.. Encoding.ASCII.GetBytes("WebPush: info\0"), .. uaPublic, .. asPublic, 1]);
        var prk = HMACSHA256.HashData(salt, ikm);
        var cek = HMACSHA256.HashData(prk, (byte[])[.. Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0"), 1])[..16];
        var nonce = HMACSHA256.HashData(prk, (byte[])[.. Encoding.ASCII.GetBytes("Content-Encoding: nonce\0"), 1])[..12];
        var cipher = body[86..^16];
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(cek, 16))
        {
            aes.Decrypt(nonce, cipher, body[^16..], plain);
        }

        Assert.Equal(2, plain[^1]);
        return plain[..^1];
    }

    private static byte[] B64(string text) => WebPush.FromBase64Url(text) ?? throw new FormatException(text);

    private static SystemConfigService Config()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        return new SystemConfigService(new JsonConfigStore(paths, Microsoft.Extensions.Logging.Abstractions.NullLogger<JsonConfigStore>.Instance),
            new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
    }
}
