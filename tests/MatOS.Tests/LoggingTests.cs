using System.Text.Json;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Logging;
using Microsoft.Extensions.Logging;

namespace MatOS.Tests;

/// <summary>
/// The log (docs/ARCHITECTURE.md "Logging"): the secrets taken out, the areas of the categories, the levels of the settings, the scope of a line, the file
/// of the log (filters, the audit log, the cleaning), the formats of the download, the line of a call and the rules of the audit log.
/// </summary>
[Collection(nameof(LoggingTests))]
public class LoggingTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "matos-log-tests-" + Guid.NewGuid().ToString("N"));

    public LoggingTests() => LogSecrets.Clear();

    public void Dispose()
    {
        LogSecrets.Clear();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // A file still open on Windows: the folder is in the temp folder anyway.
        }
    }

    // ------------------------------------------------------------------ the secrets

    [Theory]
    [InlineData("MATDOCK_API_KEY=abcdef1234567890", "MATDOCK_API_KEY=***")]
    [InlineData("password=hunter2!", "password=***")]
    [InlineData("the clientSecret: s3cr3t-value and more", "the clientSecret: *** and more")]
    [InlineData("{\"password\":\"p@ss w0rd\",\"user\":\"admin\"}", "{\"password\":\"***\",\"user\":\"admin\"}")]
    [InlineData("{ \"access_token\" : \"abc.def\" }", "{ \"access_token\" : \"***\" }")]
    [InlineData("GET /api?token=abc123&page=2", "GET /api?token=***&page=2")]
    [InlineData("X-Api-Key: 0123456789abcdef", "X-Api-Key: ***")]
    [InlineData("Authorization: Bearer eyJhbGciOi.abc.def", "Authorization: *** ***")]
    [InlineData("sent Bearer abcdefghijkl to it", "sent Bearer *** to it")]
    [InlineData("smtp://relay:topsecret@mail.local:587", "smtp://relay:***@mail.local:587")]
    [InlineData("DB_PASSWORD='quoted value'", "DB_PASSWORD='***'")]
    public void Secrets_by_their_name_and_form_are_masked(string text, string expected)
    {
        Assert.Equal(expected, LogRedactor.Redact(text, []));
    }

    [Fact]
    public void A_quoted_env_value_keeps_its_quote_but_not_its_value_in_a_plain_pair()
    {
        // .env lines are written single-quoted (CLAUDE.md): the value inside is what must go.
        var text = LogRedactor.Redact("SMTP_PASSWORD=plainvalue next", []);
        Assert.Equal("SMTP_PASSWORD=*** next", text);
    }

    [Fact]
    public void Ordinary_words_stay()
    {
        var text = "Installed wiki on port 8080: the token of the page was made, 3 keys checked, Bearer of news.";
        Assert.Equal(text, LogRedactor.Redact(text, []));
    }

    [Fact]
    public void A_json_web_token_and_a_private_key_are_masked_anywhere()
    {
        var jwt = "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.SflKxwRJSMeKKF2QT4fwpMeJf36POk6yJV_adQssw5c";
        Assert.Equal("id *** end", LogRedactor.Redact($"id {jwt} end", []));

        var key = "-----BEGIN OPENSSH PRIVATE KEY-----\nAAAAB3NzaC1yc2E\n-----END OPENSSH PRIVATE KEY-----";
        Assert.DoesNotContain("AAAAB3NzaC1yc2E", LogRedactor.Redact("key: " + key, []));
    }

    [Fact]
    public void A_value_MatOS_unprotected_is_masked_wherever_it_shows_up()
    {
        LogSecrets.Remember("correct-horse-battery");
        LogSecrets.Remember("short");
        var text = LogRedactor.Redact("docker run -e X=correct-horse-battery image; short stays");
        Assert.Equal("docker run -e X=*** image; short stays", text);
    }

    [Fact]
    public void The_longer_secret_is_masked_whole_when_one_contains_another()
    {
        var text = LogRedactor.Redact("value abcdefgh12345678 here", ["abcdefgh", "abcdefgh12345678"]);
        Assert.Equal("value *** here", text);
    }

    [Fact]
    public void The_path_of_an_address_leaves_its_query_out()
    {
        Assert.Equal("/api/v1/stacks/wiki", LogRedactor.PathOf(new Uri("http://matdock:4455/api/v1/stacks/wiki?managedBy=matos&token=x")));
        Assert.Equal("/relative", LogRedactor.PathOf(new Uri("/relative?token=x", UriKind.Relative)));
        Assert.Equal(string.Empty, LogRedactor.PathOf(null));
    }

    [Fact]
    public void A_job_line_is_written_without_its_secrets()
    {
        var store = new JobLogStore();
        store.Start(7);
        store.Append(7, "ADMIN_TOKEN=supersecretvalue\r\n");
        Assert.Equal("ADMIN_TOKEN=***\n", store.Snapshot(7));
    }

    // ------------------------------------------------------------------ the redaction stays fast and does not swallow a secret

    [Theory]
    [InlineData("a.")]
    [InlineData("a:\"")]
    [InlineData("a=")]
    [InlineData("x://a:")]
    [InlineData("password")]
    [InlineData("eyJaaaaaaaaa.")]
    [InlineData("-----BEGIN PRIVATE KEY-----")]
    public void A_long_hostile_text_is_checked_in_time(string piece)
    {
        // An anonymous request can send a path of 8 KB: what the patterns do with it must stay linear.
        var text = "/" + string.Concat(Enumerable.Repeat(piece, 8_000 / piece.Length));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var redacted = LogRedactor.Redact(text, []);
        watch.Stop();
        Assert.True(watch.ElapsedMilliseconds < 250, $"{piece}: {watch.ElapsedMilliseconds} ms");
        Assert.NotEqual(LogRedactor.LeftOut, redacted);
    }

    [Fact]
    public void A_text_longer_than_the_most_checked_is_cut()
    {
        var redacted = LogRedactor.Redact(new string('x', LogRedactor.MaxInput + 100), []);
        Assert.Equal(LogRedactor.MaxInput + 4, redacted.Length);
    }

    [Theory]
    [InlineData("url=http://host/?token=abc123&x=1", "url=http://host/?token=***&x=1")]
    [InlineData("GET /s/0f8fad5b-d9cb-469f-a165-70867728950e answered 200", "GET /s/*** answered 200")]
    [InlineData("user=bob password=hunter22 next", "user=bob password=*** next")]
    [InlineData("{\"user\":\"bob\",\"password\":\"p\"}", "{\"user\":\"bob\",\"password\":\"***\"}")]
    public void A_harmless_pair_does_not_hide_a_secret_beside_or_inside_it(string text, string expected)
    {
        Assert.Equal(expected, LogRedactor.Redact(text, []));
    }

    [Theory]
    [InlineData("DB_PASSWORD", true)]
    [InlineData("X-Api-Key", true)]
    [InlineData("clientSecret", true)]
    [InlineData("Set-Cookie", true)]
    [InlineData("username", false)]
    [InlineData("port", false)]
    public void A_name_is_secret_by_its_words(string name, bool secret)
    {
        Assert.Equal(secret, LogRedactor.IsSecretName(name));
    }

    // ------------------------------------------------------------------ failed sign-ins

    [Fact]
    public void Failed_sign_ins_of_one_name_and_address_are_a_few_a_minute_and_the_next_entry_counts_the_rest()
    {
        var throttle = new FailedSignInThrottle();
        var now = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        var recorded = Enumerable.Range(0, 10).Select(i => throttle.Next("Admin@example.com", "10.0.0.9", now.AddSeconds(i)).Record).ToList();
        Assert.Equal(FailedSignInThrottle.PerKey, recorded.Count(r => r));
        Assert.True(recorded.Take(FailedSignInThrottle.PerKey).All(r => r));

        // Another address is counted on its own.
        Assert.True(throttle.Next("admin@example.com", "10.0.0.10", now.AddSeconds(11)).Record);

        // A minute later: recorded again, with what was left out.
        var next = throttle.Next("admin@example.com", "10.0.0.9", now.AddSeconds(70));
        Assert.True(next.Record);
        Assert.Equal(10 - FailedSignInThrottle.PerKey, next.LeftOut);
    }

    [Fact]
    public void A_flood_of_many_names_is_held_to_the_most_a_minute()
    {
        var throttle = new FailedSignInThrottle();
        var now = new DateTime(2026, 12, 2, 10, 0, 0, DateTimeKind.Utc);
        var recorded = Enumerable.Range(0, 5_000).Count(i => throttle.Next("user" + i, "10.0." + (i % 250) + ".1", now.AddMilliseconds(i)).Record);
        Assert.Equal(FailedSignInThrottle.PerMinute, recorded);
    }

    [Fact]
    public void A_new_level_applies_to_a_category_asked_before()
    {
        var levels = new LogLevels();
        Assert.False(levels.IsEnabled("MatOS.Core.Docker.DockerCli", LogLevel.Debug));
        levels.Apply(new LogSettings { Areas = new() { [LogAreas.Docker] = "Debug" } });
        Assert.True(levels.IsEnabled("MatOS.Core.Docker.DockerCli", LogLevel.Debug));
        levels.Apply(new LogSettings());
        Assert.False(levels.IsEnabled("MatOS.Core.Docker.DockerCli", LogLevel.Debug));
    }

    [Fact]
    public void The_size_is_the_database_file_and_cleaning_keeps_its_write_ahead_log_small()
    {
        var store = NewStore();
        store.Add(Enumerable.Range(0, 2_000).Select(i => new LogRecord { Time = DateTime.UtcNow, Area = "apps", Category = "A", Message = new string('x', 500) + i }).ToList());
        store.Clean(new LogSettings(), DateTime.UtcNow);
        Assert.Equal(new FileInfo(store.FilePath).Length, store.SizeBytes);
        var wal = new FileInfo(store.FilePath + "-wal");
        Assert.True(!wal.Exists || wal.Length <= LogStore.JournalSizeLimit, "the WAL after a checkpoint: " + (wal.Exists ? wal.Length : 0));
        Assert.Equal(2_000, store.Query(new LogQuery()).Total);
    }

    // ------------------------------------------------------------------ the areas and the levels

    [Theory]
    [InlineData("MatOS.Core.Apps.AppService", LogAreas.Apps)]
    [InlineData("MatOS.Core.Integrations.TunnelClient", LogAreas.Cloud)]
    [InlineData("MatOS.Core.Integrations.MatcadClient", LogAreas.Network)]
    [InlineData("MatOS.Core.Integrations.MatIdentityPeople", LogAreas.People)]
    [InlineData("MatOS.Core.Integrations.BindingBroker", LogAreas.Bindings)]
    [InlineData("MatOS.Http", LogAreas.Http)]
    [InlineData("MatOS.Audit", LogAreas.Audit)]
    [InlineData("MatOS.Web.Requests", LogAreas.Web)]
    [InlineData("MatOS.Web.Pages.Setup.ChooseModel", LogAreas.Setup)]
    [InlineData("Microsoft.EntityFrameworkCore.Database.Command", LogAreas.Database)]
    [InlineData("Microsoft.AspNetCore.Hosting.Diagnostics", LogAreas.Web)]
    [InlineData("Something.Else", LogAreas.System)]
    [InlineData(null, LogAreas.System)]
    public void A_category_belongs_to_an_area(string? category, string area)
    {
        Assert.Equal(area, LogAreas.Of(category));
        Assert.True(LogAreas.IsKnown(area));
    }

    [Fact]
    public void Every_area_has_a_name_and_is_listed_once()
    {
        Assert.Equal(LogAreas.All.Count, LogAreas.All.Select(a => a.Id).Distinct().Count());
        Assert.All(LogAreas.All, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
    }

    [Fact]
    public void The_general_level_counts_unless_an_area_has_its_own_and_the_framework_stays_at_warnings()
    {
        var settings = new LogSettings { Level = "Debug", Areas = new() { [LogAreas.Docker] = "Error" } };
        Assert.Equal(LogLevel.Debug, settings.MinimumFor("MatOS.Core.Apps.AppService"));
        Assert.Equal(LogLevel.Error, settings.MinimumFor("MatOS.Core.Docker.DockerCli"));
        Assert.Equal(LogLevel.Warning, settings.MinimumFor("Microsoft.AspNetCore.Routing.EndpointMiddleware"));
        Assert.Equal(LogLevel.Warning, settings.MinimumFor("ModelContextProtocol.Server.McpServer"));

        settings.Areas[LogAreas.Web] = "Information";
        Assert.Equal(LogLevel.Information, settings.MinimumFor("Microsoft.AspNetCore.Routing.EndpointMiddleware"));
        // A general level above Warning holds for the framework too.
        Assert.Equal(LogLevel.Error, new LogSettings { Level = "Error" }.MinimumFor("Microsoft.EntityFrameworkCore.Update"));
    }

    [Fact]
    public void Settings_are_normalized_within_their_bounds()
    {
        var settings = new LogSettings
        {
            Level = "loud",
            Areas = new() { ["nope"] = "Debug", [LogAreas.Apps] = "Warning", [LogAreas.Jobs] = "None" },
            KeepDays = 0,
            AuditKeepDays = 99_999,
            JobKeepDays = 1,
            MaxMegabytes = 1,
        }.Normalized();

        Assert.Equal("Information", settings.Level);
        Assert.Equal(new Dictionary<string, string> { [LogAreas.Apps] = "Warning" }, settings.Areas);
        Assert.Equal(1, settings.KeepDays);
        Assert.Equal(3650, settings.AuditKeepDays);
        Assert.Equal(7, settings.JobKeepDays);
        Assert.Equal(10, settings.MaxMegabytes);
    }

    [Fact]
    public void The_levels_follow_the_settings_applied()
    {
        var levels = new LogLevels();
        Assert.False(levels.IsEnabled("MatOS.Core.Apps.AppService", LogLevel.Debug));
        Assert.True(levels.IsEnabled("MatOS.Core.Apps.AppService", LogLevel.Information));

        levels.Apply(new LogSettings { Level = "Debug" });
        Assert.True(levels.IsEnabled("MatOS.Core.Apps.AppService", LogLevel.Debug));
        Assert.False(levels.IsEnabled("MatOS.Core.Apps.AppService", LogLevel.None));
    }

    // ------------------------------------------------------------------ the logger and its scope

    [Fact]
    public void The_logger_writes_the_line_without_secrets_with_its_scope()
    {
        var sink = new LogSink();
        var factory = LoggerFactory.Create(b => b.AddProvider(new MatOSLoggerProvider(sink, new LogLevels())));
        var logger = factory.CreateLogger("MatOS.Core.Apps.AppService");

        using (logger.BeginScope(new Dictionary<string, object?> { ["RequestId"] = "0HN1", [LogScope.UserKey] = "admin@example.com" }))
        using (logger.BeginScope(new Dictionary<string, object?> { [LogScope.JobIdKey] = 42L }))
        {
            logger.LogInformation("Installed {App} with password={Password}", "wiki", "letmein123");
        }

        logger.LogDebug("not kept at Information");
        Assert.True(sink.Reader.TryRead(out var line));
        Assert.False(sink.Reader.TryRead(out _));
        Assert.Equal(LogLevel.Information, line!.Level);
        Assert.Equal(LogAreas.Apps, line.Area);
        Assert.Equal("Installed wiki with password=***", line.Message);
        Assert.Equal("wiki", line.App);
        Assert.Equal(42, line.JobId);
        Assert.Equal("0HN1", line.RequestId);
        Assert.Equal("admin@example.com", line.User);
    }

    [Fact]
    public void The_logger_of_the_log_itself_is_not_written_into_it()
    {
        var sink = new LogSink();
        var factory = LoggerFactory.Create(b => b.AddProvider(new MatOSLoggerProvider(sink, new LogLevels())));
        factory.CreateLogger("MatOS.Core.Logging.LogWriter").LogError("could not write");
        Assert.False(sink.Reader.TryRead(out _));
    }

    [Fact]
    public void An_error_keeps_its_exception_without_secrets()
    {
        var sink = new LogSink();
        var factory = LoggerFactory.Create(b => b.AddProvider(new MatOSLoggerProvider(sink, new LogLevels())));
        factory.CreateLogger("MatOS.Core.Jobs.JobRunnerService").LogError(new InvalidOperationException("token=abc123456 refused"), "Job failed");
        Assert.True(sink.Reader.TryRead(out var line));
        Assert.Contains("token=***", line!.Exception);
        Assert.DoesNotContain("abc123456", line.Exception);
    }

    [Fact]
    public void A_full_sink_drops_new_lines_and_counts_them()
    {
        var sink = new LogSink();
        for (var i = 0; i < LogSink.Capacity + 3; i++)
        {
            sink.Write(new LogRecord { Message = "x" });
        }

        Assert.Equal(3, sink.Dropped);
    }

    // ------------------------------------------------------------------ the file of the log

    private LogStore NewStore() => new(Path.Combine(_folder, LogStore.FileName));

    [Fact]
    public void Lines_are_kept_and_found_by_their_filters()
    {
        var store = NewStore();
        var now = DateTime.UtcNow;
        store.Add(
        [
            new LogRecord { Time = now.AddHours(-30), Level = LogLevel.Information, Area = LogAreas.Apps, Category = "A", Message = "old install of wiki", App = "wiki" },
            new LogRecord { Time = now.AddMinutes(-5), Level = LogLevel.Warning, Area = LogAreas.Http, Category = "MatOS.Http", Message = "MatDock POST /api/v1/stacks answered 500", Target = "MatDock" },
            new LogRecord { Time = now.AddMinutes(-1), Level = LogLevel.Debug, Area = LogAreas.Web, Category = "W", Message = "GET / answered 200", RequestId = "R1" },
            new LogRecord { Time = now, Level = LogLevel.Error, Area = LogAreas.Jobs, Category = "J", Message = "Job 3 failed: 100% of 50_items", JobId = 3, App = "wiki", Exception = "boom" },
        ]);

        var all = store.Query(new LogQuery());
        Assert.Equal(4, all.Total);
        Assert.Equal(4, all.Matching);
        Assert.Equal("Job 3 failed: 100% of 50_items", all.Items[0].Message);
        Assert.Equal("boom", all.Items[0].Exception);

        Assert.Equal(2, store.Query(new LogQuery { Level = LogLevel.Warning }).Matching);
        Assert.Single(store.Query(new LogQuery { Area = LogAreas.Http }).Items);
        Assert.Equal(2, store.Query(new LogQuery { App = "wiki" }).Matching);
        Assert.Single(store.Query(new LogQuery { JobId = 3 }).Items);
        Assert.Single(store.Query(new LogQuery { RequestId = "R1" }).Items);
        Assert.Equal(3, store.Query(new LogQuery { From = now.AddHours(-1) }).Matching);
        Assert.Single(store.Query(new LogQuery { Search = "matdock" }).Items);
        // The wildcards of LIKE are taken as they are.
        Assert.Single(store.Query(new LogQuery { Search = "100%" }).Items);
        Assert.Single(store.Query(new LogQuery { Search = "50_items" }).Items);
        Assert.DoesNotContain(store.Query(new LogQuery { Search = "%" }).Items, l => !l.Message.Contains('%'));

        var oldestFirst = store.Query(new LogQuery { Descending = false, Take = 1, Skip = 1 });
        Assert.Equal("MatDock POST /api/v1/stacks answered 500", oldestFirst.Items[0].Message);
        Assert.Equal("MatDock", store.Get(oldestFirst.Items[0].Id)!.Target);
        Assert.Null(store.Get(9999));
    }

    [Fact]
    public void Audit_entries_are_kept_and_found_by_kind_outcome_and_search()
    {
        var store = NewStore();
        var id = store.AddAudit(new AuditRecord { Time = DateTime.UtcNow, Actor = "admin@example.com", UserId = 1, Ip = "10.0.0.2", Via = AuditVia.Web, Action = "app.install", Target = "Wiki", App = "wiki", Detail = "Queued as job 4" });
        store.AddAudit(new AuditRecord { Time = DateTime.UtcNow, Actor = "intruder", Via = AuditVia.Web, Action = "signin.failed", Outcome = AuditOutcome.Failed });
        store.AddAudit(new AuditRecord { Time = DateTime.UtcNow, Actor = "MatOS", Via = AuditVia.System, Action = "signin", Target = "admin@example.com" });

        Assert.Equal(3, store.QueryAudit(new AuditQuery()).Total);
        Assert.Single(store.QueryAudit(new AuditQuery { Kind = "app" }).Items);
        // A kind is the part before the dot: "signin" finds signin and signin.failed, never "sign".
        Assert.Equal(2, store.QueryAudit(new AuditQuery { Kind = "signin" }).Matching);
        Assert.Empty(store.QueryAudit(new AuditQuery { Kind = "sign" }).Items);
        Assert.Single(store.QueryAudit(new AuditQuery { Outcome = AuditOutcome.Failed }).Items);
        Assert.Single(store.QueryAudit(new AuditQuery { Search = "10.0.0" }).Items);
        Assert.Single(store.QueryAudit(new AuditQuery { App = "wiki" }).Items);

        var entry = store.GetAudit(id)!;
        Assert.Equal("Queued as job 4", entry.Detail);
        Assert.Equal(1, entry.UserId);
    }

    [Fact]
    public void Cleaning_removes_what_is_older_than_the_settings_keep()
    {
        var store = NewStore();
        var now = DateTime.UtcNow;
        store.Add(
        [
            new LogRecord { Time = now.AddDays(-20), Area = "apps", Category = "A", Message = "old" },
            new LogRecord { Time = now.AddDays(-1), Area = "apps", Category = "A", Message = "new" },
        ]);
        store.AddAudit(new AuditRecord { Time = now.AddDays(-400), Actor = "a", Action = "x" });
        store.AddAudit(new AuditRecord { Time = now.AddDays(-20), Actor = "a", Action = "y" });

        var (lines, entries) = store.Clean(new LogSettings(), now);
        Assert.Equal(1, lines);
        Assert.Equal(1, entries);
        Assert.Equal("new", Assert.Single(store.Query(new LogQuery()).Items).Message);
        Assert.Equal("y", Assert.Single(store.QueryAudit(new AuditQuery()).Items).Action);
    }

    // ------------------------------------------------------------------ the formats

    [Fact]
    public void A_line_as_text_has_time_level_area_scope_and_the_error_indented()
    {
        var line = LogFormat.Line(new LogRecord
        {
            Time = new DateTime(2026, 12, 2, 9, 30, 0, 125, DateTimeKind.Utc),
            Level = LogLevel.Warning,
            Area = LogAreas.Jobs,
            Message = "Job 3 failed",
            App = "wiki",
            JobId = 3,
            User = "admin@example.com",
            Exception = "System.Exception: boom\n   at X",
        });
        Assert.Equal("2026-12-02 09:30:00.125Z WARN  jobs [app=wiki job=3 user=admin@example.com] Job 3 failed\n    System.Exception: boom\n       at X", line);
    }

    [Fact]
    public void Json_lines_are_one_object_per_line_with_the_level_by_name()
    {
        var text = LogFormat.JsonLines([new LogRecord { Time = DateTime.UtcNow, Level = LogLevel.Error, Area = "apps", Category = "A", Message = "a \"quoted\" line" }, new LogRecord { Message = "b" }]);
        var lines = text.TrimEnd('\n').Split('\n');
        Assert.Equal(2, lines.Length);
        using var first = JsonDocument.Parse(lines[0]);
        Assert.Equal("Error", first.RootElement.GetProperty("level").GetString());
        Assert.Equal("a \"quoted\" line", first.RootElement.GetProperty("message").GetString());
        Assert.False(first.RootElement.TryGetProperty("exception", out _));
    }

    [Fact]
    public void The_audit_log_as_text_names_who_how_and_what()
    {
        var text = LogFormat.AuditText([new AuditRecord { Time = new DateTime(2026, 12, 2, 9, 0, 0, DateTimeKind.Utc), Actor = "admin@example.com", Via = AuditVia.Mcp, Ip = "10.0.0.2", Action = "app.uninstall", Target = "Wiki", Detail = "Queued as job 9", Outcome = AuditOutcome.Denied }]);
        Assert.Equal("2026-12-02 09:00:00Z DENIED admin@example.com (mcp, 10.0.0.2) app.uninstall Wiki: Queued as job 9\n", text);
    }

    // ------------------------------------------------------------------ the calls and the requests

    [Theory]
    [InlineData("GET", 200, 100, LogLevel.Debug)]
    [InlineData("GET", 200, 6000, LogLevel.Information)]
    [InlineData("POST", 201, 100, LogLevel.Information)]
    [InlineData("DELETE", 204, 100, LogLevel.Information)]
    [InlineData("GET", 404, 100, LogLevel.Information)]
    [InlineData("DELETE", 404, 100, LogLevel.Warning)]
    [InlineData("GET", 500, 100, LogLevel.Warning)]
    public void A_call_is_logged_at_the_level_of_what_it_did_and_how_it_ended(string method, int status, int milliseconds, LogLevel level)
    {
        Assert.Equal(level, OutboundLogHandler.LevelOf(new HttpMethod(method), status, TimeSpan.FromMilliseconds(milliseconds)));
    }

    [Fact]
    public void The_target_of_a_call_is_its_name_or_its_host()
    {
        var named = new HttpRequestMessage(HttpMethod.Get, "http://matos-matdock:4455/api/v1/status");
        named.Options.Set(OutboundLogHandler.TargetOption, "MatDock");
        Assert.Equal("MatDock", OutboundLogHandler.TargetOf(named));
        Assert.Equal("matos-matdock:4455", OutboundLogHandler.TargetOf(new HttpRequestMessage(HttpMethod.Get, "http://matos-matdock:4455/x")));
        Assert.Equal("registry-1.docker.io", OutboundLogHandler.TargetOf(new HttpRequestMessage(HttpMethod.Get, "https://registry-1.docker.io/v2/")));
    }

    [Fact]
    public async Task A_call_through_the_handler_writes_a_line_without_the_query()
    {
        var sink = new LogSink();
        var factory = LoggerFactory.Create(b => b.AddProvider(new MatOSLoggerProvider(sink, new LogLevels())));
        var handler = new OutboundLogHandler(factory.CreateLogger(LogAreas.HttpCategory)) { InnerHandler = new Answer(System.Net.HttpStatusCode.Created) };
        using var client = new HttpClient(handler);
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://matcad:8080/api/v1/routes?managedBy=matos&token=abc");
        request.Options.Set(OutboundLogHandler.TargetOption, "Matcad");
        await client.SendAsync(request);

        Assert.True(sink.Reader.TryRead(out var line));
        Assert.StartsWith("Matcad POST /api/v1/routes answered 201 in ", line!.Message);
        Assert.Equal("Matcad", line.Target);
        Assert.Equal(LogAreas.Http, line.Area);
    }

    private sealed class Answer(System.Net.HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(status));
    }

    [Theory]
    [InlineData("POST", "/Settings/System", true, true)]
    [InlineData("GET", "/Settings/System", true, false)]
    [InlineData("POST", "/Settings/System", false, false)]
    [InlineData("POST", "/Setup/Index", false, true)]
    [InlineData("POST", "/api/theme", true, false)]
    [InlineData("PUT", "/api/home", true, false)]
    [InlineData("POST", "/api/push/subscribe", true, false)]
    [InlineData("POST", "/mcp", true, false)]
    [InlineData("POST", "/Account/Login", false, false)]
    [InlineData("POST", "/Notifications", true, false)]
    [InlineData("POST", "/api/apps/v1/notifications/read", true, false)]
    [InlineData("POST", "/api/apps/v1/apps/3/stop", true, true)]
    [InlineData("DELETE", "/api/files/delete", true, true)]
    [InlineData("POST", "/api/themes", true, true)]
    public void A_general_entry_is_written_for_a_change_by_a_person(string method, string path, bool signedIn, bool recorded)
    {
        Assert.Equal(recorded, AuditRules.ShouldRecord(method, path, signedIn));
    }

    [Theory]
    [InlineData("/api/files/upload")]
    [InlineData("/api/apps/v1/files/upload")]
    public void An_upload_in_parts_is_recorded_by_its_first_part(string path)
    {
        Assert.True(AuditRules.ShouldRecord("PUT", path, true, new Dictionary<string, string?> { ["offset"] = "0" }));
        Assert.True(AuditRules.ShouldRecord("PUT", path, true, new Dictionary<string, string?>()));
        Assert.False(AuditRules.ShouldRecord("PUT", path, true, new Dictionary<string, string?> { ["offset"] = "1048576" }));
    }

    [Fact]
    public void A_general_entry_names_the_page_its_handler_and_the_values_that_say_what()
    {
        Assert.Equal("/Settings/System: Save", AuditRules.TargetOf("POST", "/Settings/System", "Save"));
        Assert.Equal("DELETE /api/home", AuditRules.TargetOf("DELETE", "/api/home", null));
        Assert.Equal("id=3 volume=data", AuditRules.DetailOf(new Dictionary<string, string?> { ["id"] = "3", ["volume"] = "data", ["password"] = "x", ["handler"] = "Save" }));
        Assert.Null(AuditRules.DetailOf(new Dictionary<string, string?> { ["password"] = "x" }));
    }

    [Theory]
    [InlineData(200, AuditOutcome.Succeeded)]
    [InlineData(302, AuditOutcome.Succeeded)]
    [InlineData(400, AuditOutcome.Failed)]
    [InlineData(401, AuditOutcome.Denied)]
    [InlineData(403, AuditOutcome.Denied)]
    [InlineData(500, AuditOutcome.Failed)]
    public void The_outcome_of_a_request_follows_its_status(int status, AuditOutcome outcome)
    {
        Assert.Equal(outcome, AuditRules.OutcomeOf(status));
    }

    [Fact]
    public void The_way_a_request_came_is_read_from_its_path()
    {
        Assert.Equal(AuditVia.Mcp, AuditRules.ViaOf("/mcp"));
        Assert.Equal(AuditVia.Api, AuditRules.ViaOf("/api/files/delete"));
        Assert.Equal(AuditVia.Web, AuditRules.ViaOf("/Apps/Details"));
    }

    [Fact]
    public void Every_job_kind_is_an_action_of_the_audit_log_with_words()
    {
        foreach (var kind in Enum.GetValues<JobKind>())
        {
            var action = JobService.AuditActionOf(kind);
            Assert.Contains('.', action);
            if (!action.StartsWith("job.", StringComparison.Ordinal))
            {
                Assert.NotEqual(action, AuditActions.Describe(action));
            }
        }
    }

    [Fact]
    public void An_action_is_described_in_words_and_an_unknown_one_as_it_is()
    {
        Assert.Equal("Installed an app", AuditActions.Describe("app.install"));
        Assert.Equal("something.new", AuditActions.Describe("something.new"));
    }

    [Fact]
    public void An_audit_entry_is_written_and_marks_the_request()
    {
        var store = NewStore();
        var context = new RecordingContext();
        var audit = new AuditLog(store, context, LoggerFactory.Create(_ => { }));
        audit.Record("app.install", "Wiki password=hunter22", "Queued as job 1", app: "wiki");
        Assert.True(context.Marked);
        var entry = Assert.Single(store.QueryAudit(new AuditQuery()).Items);
        Assert.Equal("tester", entry.Actor);
        Assert.Equal("Wiki password=***", entry.Target);
        Assert.Equal("wiki", entry.App);
    }

    private sealed class RecordingContext : IAuditContext
    {
        public bool Marked { get; private set; }

        public AuditActor Actor => new("tester", 5, "127.0.0.1", AuditVia.Web, "R9");

        public void MarkRecorded() => Marked = true;
    }
}

/// <summary>The tests of the log share <see cref="LogSecrets"/> (static): they do not run beside each other.</summary>
[CollectionDefinition(nameof(LoggingTests), DisableParallelization = true)]
public sealed class LoggingTestsCollection;
