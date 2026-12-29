using System.Reflection;
using MatOS.Core.Backups;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using MatOS.Core.Security;
using MatOS.Core.Tasks;
using MatOS.Web.Infrastructure;
using MatOS.Web.Pages.Store;
using MatOS.Web.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace MatOS.Tests;

/// <summary>The parts of MatOS in the interface for apps: what the home screen of a phone names, and the rules the pages and the interface share.</summary>
public class AppApiPartsTests
{
    [Fact]
    public void The_home_screen_names_every_part_and_only_the_settings_lead_to_the_browser()
    {
        var parts = AppApi.Parts(activeJobs: 2);

        Assert.Equal(["store", "backups", "settings", "activity", "tasks", "files", "builder", "people"], parts.Select(p => p.Id));
        Assert.Equal(["settings"], parts.Where(p => p.Page is not null).Select(p => p.Id));
        Assert.Equal(2, parts.Single(p => p.Id == "activity").Count);
        Assert.Null(AppApi.Parts(activeJobs: 0).Single(p => p.Id == "activity").Count);
    }

    [Theory]
    [InlineData(TaskActions.All, true, true, "stop,restart")]
    [InlineData(TaskActions.All, true, false, "start,stop,restart")]
    [InlineData(TaskActions.All, false, false, "start")]
    [InlineData(TaskActions.Restart, true, true, "restart")]
    [InlineData(TaskActions.None, true, true, "")]
    public void The_task_manager_offers_only_what_makes_sense_now(TaskActions actions, bool running, bool all, string offered)
    {
        Assert.Equal(offered, string.Join(',', TaskCommands.Offered(actions, running, all)));
        foreach (var verb in TaskCommands.Offered(actions, running, all))
        {
            Assert.True(TaskCommands.Allowed(actions, verb, running));
        }
    }

    [Fact]
    public void A_task_command_nobody_knows_is_refused()
    {
        Assert.False(TaskCommands.Allowed(TaskActions.All, "kill", true));
        Assert.False(TaskCommands.Allowed(TaskActions.Restart, "stop", true));
        Assert.False(TaskCommands.Allowed(TaskActions.All, "restart", false));
    }

    [Fact]
    public void A_backup_of_a_volume_has_one_part_and_one_of_an_app_its_volumes()
    {
        var app = Backup(volumes: [new BackupVolume("a1", "files_data", 10), new BackupVolume("a2", "files_db", 20)]);
        Assert.Equal(["a1", "a2"], BackupRestores.PartsOf(app).Select(p => p.Id));
        Assert.Empty(BackupRestores.PartsOf(Backup(volumes: null)));

        var volume = Assert.Single(BackupRestores.PartsOf(Backup(volumes: null, volume: "photos")));
        Assert.Equal(("photos", 30L), (volume.Name, volume.SizeBytes));
    }

    [Fact]
    public void An_install_from_a_phone_answers_only_the_questions_of_the_catalog()
    {
        var app = new CatalogApp
        {
            Id = "notes",
            Variables = [new CatalogVariable { Key = "LANGUAGE" }, new CatalogVariable { Key = "SECRET", Hidden = true }, new CatalogVariable { Key = "ADMIN" }],
            Home = new CatalogHome { Extras = [new CatalogHomeExtra { Id = "quick-note" }, new CatalogHomeExtra { Id = "archive", Default = false }] },
        };

        var values = AppApi.InstallValues(app, new Dictionary<string, string?> { ["LANGUAGE"] = "de", ["SECRET"] = "mine", [MatOS.Core.Networks.AppNetworks.Key] = "host", ["MATOS_HOME_ARCHIVE"] = "true" });

        Assert.Equal("de", values["LANGUAGE"]);
        Assert.Equal("true", values["MATOS_HOME_QUICK_NOTE"]);
        Assert.Equal("false", values["MATOS_HOME_ARCHIVE"]);
        Assert.Equal(3, values.Count);
        Assert.Equal(2, AppApi.InstallValues(app, null).Count);
    }

    [Fact]
    public async Task The_store_says_what_an_app_gets_and_where_it_will_be()
    {
        await using var database = await TestDatabase.CreateAsync();
        database.Db.InstalledApps.Add(new InstalledApp { Slug = "notes", Name = "Notes", CatalogId = "notes" });
        await database.Db.SaveChangesAsync();
        var config = new SystemConfigService(new JsonConfigStore(new AppPaths(Path.Combine(Path.GetTempPath(), "matos-tests-" + Guid.NewGuid().ToString("N"))), NullLogger<JsonConfigStore>.Instance),
            new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
        await config.UpdateAsync(c => c.BaseDomain = "home.example.com");
        var app = new CatalogApp { Id = "notes", Name = "Notes", Ui = new CatalogUi { Service = "web", Port = 80 } };

        var gets = await new StoreApps(database.Db, config).ConnectionsAsync(app, default);

        Assert.Equal(["Its own sign-in", "On your home screen", "Its own address", "Backups"], gets.Select(g => g.Title));
        // the name of the first copy is taken
        Assert.Contains("notes-2", gets.Single(g => g.Title == "Its own address").Text);
    }

    [Fact]
    public void A_grant_keeps_only_what_the_app_has_and_the_role_does_not_bring()
    {
        var app = App("roles");
        var grant = PeopleCommands.GrantOf(app, "editor", ["export", "write", "fly"], new Dictionary<string, long?> { ["space"] = 5, ["wings"] = 2 });
        Assert.Equal("editor", grant.Role);
        // "write" comes with the role, "fly" and "wings" are not of this app
        Assert.Equal(["export"], grant.Permissions);
        Assert.Equal(["space"], grant.Quotas.Keys);

        // without a role the last one counts: it brings nothing
        Assert.Equal((null, 2), (PeopleCommands.GrantOf(app, "boss", ["export", "write"], new Dictionary<string, long?>()).Role, PeopleCommands.GrantOf(app, null, ["export", "write"], new Dictionary<string, long?>()).Permissions.Count));

        var own = PeopleCommands.GrantOf(App("app"), "editor", ["export"], new Dictionary<string, long?> { ["space"] = 5 });
        Assert.True(own is { Role: null, Permissions.Count: 0, Quotas.Count: 0 });
    }

    [Fact]
    public void A_grant_of_one_app_leaves_the_others_as_they_are()
    {
        var app = App("roles");
        IdentityGrant drive = new("drive", "user", [], new Dictionary<string, long?>()), old = new("notes", "reader", [], new Dictionary<string, long?>());

        Assert.Equal([drive], PeopleCommands.With([drive, old], app, null));
        var given = PeopleCommands.With([old, drive], app, new IdentityGrant("notes", "editor", [], new Dictionary<string, long?>()));
        Assert.Equal(["drive:user", "notes:editor"], given.Select(g => $"{g.App}:{g.Role}"));
    }

    [Theory]
    [InlineData("Anna", "anna", "anna@example.com", true, null)]
    [InlineData("Anna", "anna", "", true, "Give an e-mail address for the invitation.")]
    [InlineData("Anna", "anna", "", false, null)]
    [InlineData("Anna", "anna", "nobody", false, "This is not an e-mail address.")]
    [InlineData("", "anna", "anna@example.com", true, "Please enter a name.")]
    [InlineData("Anna", "", "anna@example.com", true, "Please enter a user name.")]
    public void The_form_of_a_person_says_what_is_missing(string name, string username, string email, bool isNew, string? problem)
        => Assert.Equal(problem, AppApi.PersonProblem(new IdentityPersonInput(username, name, email, true, false, null), isNew));

    private static BackupItem Backup(IReadOnlyList<BackupVolume>? volumes, string? volume = null)
        => new("matdock:7", "matdock", "files", "Files", "files", BackupKind.Manual, BackupStatus.Succeeded, DateTime.UtcNow, 30, 2, true, null, null, Volume: volume, Volumes: volumes);

    private static IdentityApp App(string mode) => new("notes", "Notes", true, mode, false,
        [new IdentityRole("editor", "Editor"), new IdentityRole("reader", "Reader")],
        [new IdentityPermission("write", "Write", null, ["editor"]), new IdentityPermission("export", "Export", null, [])],
        [new IdentityQuota("space", "Space", "bytes", null, null, null, null)]);

    /// <summary>A type with a method BindAsync is taken for one that reads itself from the request, unless [FromServices] says otherwise: MatOS would not start.</summary>
    [Fact]
    public void No_endpoint_takes_a_service_for_a_binder()
    {
        var handlers = typeof(AppApi).Assembly.GetTypes().Where(t => t.IsNestedPrivate && t.Name.StartsWith("<>c", StringComparison.Ordinal))
            .SelectMany(t => t.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(m => m.GetParameters().Any(p => p.ParameterType == typeof(CancellationToken) || p.ParameterType == typeof(HttpContext)));

        var wrong = handlers.SelectMany(m => m.GetParameters().Where(p => p.ParameterType.GetMethod("BindAsync") is { IsStatic: false } && p.GetCustomAttribute<FromServicesAttribute>() is null).Select(p => $"{m.DeclaringType}.{m.Name}({p.ParameterType.Name} {p.Name})"));

        Assert.Empty(wrong);
    }
}
