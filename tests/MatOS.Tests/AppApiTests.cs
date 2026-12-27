using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Logging;
using MatOS.Core.Users;
using MatOS.Web.Infrastructure;
using MatOS.Web.Support;
using MatPlatform;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>The interface for apps (docs/ARCHITECTURE.md "The interface for apps"): who a device acts as, when it stops working, the order of the icons, what is refused.</summary>
public class AppApiTests
{
    private static readonly MatDeviceSignInOptions Options = new() { AppName = "MatOS" };

    [Fact]
    public async Task A_device_that_the_person_allows_gets_a_key_once_and_acts_with_the_role_of_now()
    {
        await using var database = await TestDatabase.CreateAsync();
        var anna = await PersonAsync(database, UserRole.Admin);
        var requests = new MatDeviceRequests(Options, TimeProvider.System);
        var store = Store(database);
        var devices = new MatDeviceSignIn(requests, store, Options, TimeProvider.System, NullLogger<MatDeviceSignIn>.Instance);

        var start = devices.Start("matos-ios", "iPhone of Anna", "https://os.example.com", "10.0.0.5")!;
        Assert.Equal($"https://os.example.com/Account/Devices?code={start.UserCode}", start.VerificationUrl);
        Assert.Equal(MatDevicePollState.Pending, (await devices.PollAsync(start.DeviceCode, null)).State);

        var id = anna.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(MatDeviceDecision.Allowed, await devices.DecideAsync(id, start.UserCode, allow: true, devices.Mark(id)));
        var done = await devices.PollAsync(start.DeviceCode, "10.0.0.5");
        Assert.Equal(MatDevicePollState.Done, done.State);
        Assert.StartsWith("mdk_", done.Token);
        Assert.Equal(MatDevicePollState.Expired, (await devices.PollAsync(start.DeviceCode, null)).State);

        // the table has the hash, never the key
        var row = Assert.Single(database.Db.UserDevices.ToList());
        Assert.Equal(MatDeviceSignIn.Hash(done.Token!), row.KeyHash);
        Assert.Equal(row.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), (await store.FindAsync(row.KeyHash, default))!.Id);
        Assert.True((await store.AccountAsync(id, default))!.Principal.IsAdmin());

        anna.Role = UserRole.User;
        await database.Db.SaveChangesAsync();
        Assert.False((await store.AccountAsync(id, default))!.Principal.IsAdmin());
    }

    [Theory]
    [InlineData(false, false, UserRole.User)]
    [InlineData(true, true, UserRole.User)]
    [InlineData(true, false, UserRole.Anonymous)]
    public async Task Who_may_not_sign_in_has_no_device_that_works(bool active, bool mustChange, UserRole role)
    {
        await using var database = await TestDatabase.CreateAsync();
        var anna = await PersonAsync(database, role);
        anna.IsActive = active;
        anna.MustChangePassword = mustChange;
        await database.Db.SaveChangesAsync();
        Assert.Null(await Store(database).AccountAsync(anna.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), default));
    }

    [Fact]
    public async Task A_new_password_ends_every_device_of_the_person_and_nobody_elses()
    {
        await using var database = await TestDatabase.CreateAsync();
        var anna = await PersonAsync(database, UserRole.User);
        var ben = await PersonAsync(database, UserRole.User, "ben");
        var requests = new MatDeviceRequests(Options, TimeProvider.System);
        var store = Store(database);
        var devices = new MatDeviceSignIn(requests, store, Options, TimeProvider.System, NullLogger<MatDeviceSignIn>.Instance);
        var (annaId, benId) = (anna.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), ben.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));
        await store.AddAsync(new MatDevice(string.Empty, annaId, "matos-ios", "iPhone", DateTimeOffset.UtcNow), "a", default);
        await store.AddAsync(new MatDevice(string.Empty, benId, "matos-ios", "iPad", DateTimeOffset.UtcNow), "b", default);

        // one was allowed just now and has not fetched its key
        var start = devices.Start("matos-ios", "iPad of Anna", "https://os.example.com", null)!;
        await devices.DecideAsync(annaId, start.UserCode, allow: true, devices.Mark(annaId));

        await new DeviceRevocation(database.Db, requests).EndAllAsync(anna.Id);

        Assert.Null(await store.FindAsync("a", default));
        Assert.NotNull(await store.FindAsync("b", default));
        Assert.Equal(MatDevicePollState.Expired, (await devices.PollAsync(start.DeviceCode, null)).State);
    }

    [Fact]
    public async Task A_person_disconnects_only_their_own_device()
    {
        await using var database = await TestDatabase.CreateAsync();
        var anna = await PersonAsync(database, UserRole.User);
        var ben = await PersonAsync(database, UserRole.Admin, "ben");
        var store = Store(database);
        var annaId = anna.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        await store.AddAsync(new MatDevice(string.Empty, annaId, "matos-ios", "iPhone", DateTimeOffset.UtcNow), "a", default);
        var device = (await store.ListAsync(annaId, default)).Single();

        Assert.False(await store.RemoveAsync(ben.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), device.Id, default));
        Assert.NotNull(await store.FindAsync("a", default));
        Assert.True(await store.RemoveAsync(annaId, device.Id, default));
        Assert.Null(await store.FindAsync("a", default));
    }

    [Fact]
    public void The_icons_come_in_the_order_of_the_home_screen_and_the_rest_after_them()
    {
        AppHomeItem[] items = [Item("a:one"), Item("a:two"), Item("a:three"), Item("a:matdock"), Item("a:new"), Item("a:gone")];
        var layout = HomeLayout.Parse("""{"pages": [["w:today", "a:three", "f:work"], ["a:one"]], "hidden": ["a:gone"], "folders": [{"key": "f:work", "name": "Work", "items": ["a:two"]}]}""");

        var ordered = AppHome.Order(items, layout, ["a:matdock"]);

        // a new app joins the end of the first page, as on the page itself
        Assert.Equal(["a:three", "a:two", "a:new", "a:one"], ordered.Where(i => i.OnHome).Select(i => i.Key));
        Assert.Equal(["a:gone", "a:matdock"], ordered.Where(i => !i.OnHome).Select(i => i.Key).Order());
        Assert.Equal(items.Length, ordered.Count);
    }

    [Fact]
    public void A_command_is_refused_while_the_app_is_busy_and_an_engine_is_not_stopped()
    {
        var app = new InstalledApp { Name = "MatBill", Lifecycle = AppLifecycle.Installed };
        Assert.Null(AppApi.Refusal(app, "stop", null));
        Assert.NotNull(AppApi.Refusal(app, "update", new Job { Title = "Back up MatBill" }));
        Assert.NotNull(AppApi.Refusal(new InstalledApp { Name = "MatBill", Lifecycle = AppLifecycle.Installing }, "start", null));

        var engine = new InstalledApp { Name = "MatDock", Lifecycle = AppLifecycle.Installed, IsCore = true };
        Assert.NotNull(AppApi.Refusal(engine, "stop", null));
        Assert.Null(AppApi.Refusal(engine, "restart", null));
    }

    private static AppHomeItem Item(string key) => new(key, 1, key[2..], key, key, null, "online", "Running", null, true, false, null, false);

    private static async Task<User> PersonAsync(TestDatabase database, UserRole role, string name = "anna")
    {
        var person = new User { Username = name + "@example.com", DisplayName = name, PasswordHash = "x", Role = role };
        database.Db.Users.Add(person);
        await database.Db.SaveChangesAsync();
        return person;
    }

    private static UserDeviceStore Store(TestDatabase database)
    {
        var paths = new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N")));
        paths.EnsureCreated();
        return new UserDeviceStore(database.Db, new AuditLog(new LogStore(paths), new Nobody(), NullLoggerFactory.Instance));
    }

    private sealed class Nobody : IAuditContext
    {
        public AuditActor Actor => AuditActor.System;

        public void MarkRecorded()
        {
        }
    }
}
