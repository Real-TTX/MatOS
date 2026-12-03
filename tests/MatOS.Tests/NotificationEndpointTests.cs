using System.Security.Claims;
using System.Text.Json;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Notifications;
using MatOS.Web.Infrastructure;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>
/// The endpoints of the notification center (Infrastructure/NotificationEndpoints) called as ASP.NET calls them, with a DefaultHttpContext and a database of its
/// own: the body read once, the change tried again while SQLite is busy, the answer.
/// </summary>
public class NotificationEndpointTests
{
    [Fact]
    public async Task An_undo_in_time_comes_back_even_when_the_database_is_busy_at_the_first_try()
    {
        var busy = new BusyOnce();
        await using var database = await TestDatabase.CreateAsync(busy);
        var db = database.Db;
        var anna = new User { Username = "anna@example.com", DisplayName = "Anna", PasswordHash = "x", Role = UserRole.Admin };
        db.Users.Add(anna);
        await db.SaveChangesAsync();
        var hub = new NotificationHub(db, Config(), new NotificationQueue());
        for (var i = 0; i < 2; i++)
        {
            await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, NotificationSeverity.Info, "Invoice " + i, null, null, null, NotificationAudience.Everyone), "matbill", "MatBill");
        }

        var cleared = await hub.ClearAsync(anna.Id, null);
        Assert.Equal(2, cleared.Count);

        // the save of the undo meets another write once ("database is locked"): the change is tried again, with the body read before it
        busy.Armed = true;
        var http = Request(db, anna.Id, new { undo = cleared.Undo });
        var result = await NotificationEndpoints.RestoreAsync(http, new AcceptingAntiforgery(), hub, NullLogger<NotificationHub>.Instance, default);

        Assert.True(busy.Fired, "the first save was busy");
        var answer = Assert.IsType<JsonHttpResult<CenterAnswer>>(result).Value!;
        Assert.Equal(new CenterAnswer(2, 2), answer);
        Assert.Equal(2, (await hub.ListAsync(anna.Id)).Count);
    }

    [Fact]
    public async Task A_change_without_the_token_of_the_page_changes_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var db = database.Db;
        var anna = new User { Username = "anna@example.com", DisplayName = "Anna", PasswordHash = "x", Role = UserRole.Admin };
        db.Users.Add(anna);
        await db.SaveChangesAsync();
        var hub = new NotificationHub(db, Config(), new NotificationQueue());
        await hub.RaiseAsync(new NotificationInput(NotificationKinds.App, NotificationSeverity.Info, "Invoice", null, null, null, NotificationAudience.Everyone), "matbill", "MatBill");
        var cleared = await hub.ClearAsync(anna.Id, null);

        var result = await NotificationEndpoints.RestoreAsync(Request(db, anna.Id, new { undo = cleared.Undo }), new RefusingAntiforgery(), hub, NullLogger<NotificationHub>.Instance, default);
        Assert.IsType<BadRequest>(result);
        Assert.Empty(await hub.ListAsync(anna.Id));
    }

    private static SystemConfigService Config()
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        return new SystemConfigService(new JsonConfigStore(paths, NullLogger<JsonConfigStore>.Instance), new MatOS.Core.Security.DataProtectionSecretProtector(new Microsoft.AspNetCore.DataProtection.EphemeralDataProtectionProvider()));
    }

    /// <summary>A POST of the signed-in person with a JSON body, as the panel sends it (the body a stream that can be read once).</summary>
    private static DefaultHttpContext Request(DbContext db, long userId, object body)
    {
        var services = new ServiceCollection()
            .AddSingleton(db.GetType(), db)
            .AddSingleton<ILogger<NotificationHub>>(NullLogger<NotificationHub>.Instance)
            .BuildServiceProvider();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(body);
        var http = new DefaultHttpContext
        {
            RequestServices = services,
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, userId.ToString(System.Globalization.CultureInfo.InvariantCulture))], "test")),
        };
        http.Request.Method = "POST";
        http.Request.ContentType = "application/json";
        http.Request.ContentLength = bytes.Length;
        http.Request.Body = new OneReadStream(bytes);
        return http;
    }

    /// <summary>Fails the first save after it is armed, as SQLite does when another write holds the database.</summary>
    private sealed class BusyOnce : SaveChangesInterceptor
    {
        public bool Armed { get; set; }

        public bool Fired { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Armed && !Fired)
            {
                Fired = true;
                throw new DbUpdateException("busy", new SqliteException("database is locked", 5));
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    /// <summary>A request body as Kestrel has it: read to its end once, then empty (no rewind).</summary>
    private sealed class OneReadStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

    private sealed class AcceptingAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(true);
        public Task ValidateRequestAsync(HttpContext httpContext) => Task.CompletedTask;
        public void SetCookieTokenAndHeader(HttpContext httpContext) => throw new NotSupportedException();
    }

    private sealed class RefusingAntiforgery : IAntiforgery
    {
        public AntiforgeryTokenSet GetAndStoreTokens(HttpContext httpContext) => throw new NotSupportedException();
        public AntiforgeryTokenSet GetTokens(HttpContext httpContext) => throw new NotSupportedException();
        public Task<bool> IsRequestValidAsync(HttpContext httpContext) => Task.FromResult(false);
        public Task ValidateRequestAsync(HttpContext httpContext) => throw new AntiforgeryValidationException("no token");
        public void SetCookieTokenAndHeader(HttpContext httpContext) => throw new NotSupportedException();
    }
}
