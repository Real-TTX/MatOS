using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Apps;
using MatOS.Core.Engines;
using MatOS.Core.Entities;
using MatOS.Core.Updates;

namespace MatOS.Tests;

/// <summary>
/// The updates of the apps (docs/ARCHITECTURE.md "The updates of the apps"): MatDock's overview read into the state of an app, its words made plain, the images a
/// newer catalog entry changes, what each app's choice means at night, the marks, and an update that does not work being put back.
/// </summary>
public class AppUpdateTests
{
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    // The shape of MatDock's GET /api/v1/updates (UpdateOverview.View), with the images of apiVersion 12.
    private const string Row = """
        {"environment":"local","environmentId":1,"stack":"mattiverse-matdrive","managed":true,"mode":"off","strategy":"tag","checkedAt":"2026-11-30T11:58:00Z",
         "error":null,
         "updates":[{"service":"web","current":"ghcr.io/real-ttx/matdrive:latest","target":"sha256:4f1c2a9e","kind":"digest"},
                    {"service":"cache","current":"redis:7.2","target":"redis:7.4","kind":"version"}],
         "newerVersions":[],"blocked":null,
         "images":[{"service":"db","image":"postgres:17","note":"Registry unreachable or requires credentials."},
                   {"service":"proxy","image":"nginx:1.27","note":"Pinned: updates skip it."}]}
        """;

    [Fact]
    public void MatDocks_row_becomes_the_state_of_an_app()
    {
        var state = AppUpdateRules.FromMatDock(JsonNode.Parse(Row)!.AsObject(), Now);

        Assert.Equal(new DateTime(2026, 11, 30, 11, 58, 0, DateTimeKind.Utc), state.CheckedAt);
        Assert.Equal("matdock", state.Source);
        Assert.Equal(2, state.Items.Count);
        Assert.Equal(new AppUpdateItem("web", "ghcr.io/real-ttx/matdrive:latest", "sha256:4f1c2a9e", AppUpdateKind.Image), state.Items[0]);
        Assert.Equal(AppUpdateKind.Version, state.Items[1].Kind);
        Assert.Equal("web: a newer image of ghcr.io/real-ttx/matdrive:latest", state.Items[0].Text);
        Assert.Equal("cache: redis:7.2 → redis:7.4", state.Items[1].Text);
        Assert.Equal("2 updates", state.Summary);

        // a pinned service is no problem; a registry that did not answer is
        var problem = Assert.Single(state.Problems);
        Assert.StartsWith("db: The registry did not answer, or the image is private", problem);
    }

    [Fact]
    public void A_row_without_updates_is_up_to_date_and_an_error_says_it_could_not_check()
    {
        var quiet = AppUpdateRules.FromMatDock(JsonNode.Parse("""{"stack":"a","checkedAt":null,"updates":null,"error":null}""")!.AsObject(), Now);
        Assert.Equal(Now, quiet.CheckedAt);
        Assert.Equal("Up to date", quiet.Summary);

        var failed = AppUpdateRules.FromMatDock(JsonNode.Parse("""{"stack":"a","updates":[],"error":"Docker did not answer"}""")!.AsObject(), Now);
        Assert.Equal("Could not check", failed.Summary);
        Assert.Equal("Not checked yet", new AppUpdateState().Summary);
    }

    [Theory]
    [InlineData("ghcr.io asks to wait: too many requests.", "The registry asks to wait")]
    [InlineData("toomanyrequests: You have reached your pull rate limit.", "The registry asks to wait")]
    [InlineData("Registry unreachable or requires credentials.", "The registry did not answer, or the image is private")]
    [InlineData("ghcr.io refused to show real-ttx/matx: the image may be private.", "The image is private")]
    [InlineData("ghcr.io does not know the tag 9 of real-ttx/matx.", "The registry does not know this image or tag")]
    [InlineData("Local digest unknown (pull once).", "The image was built on this machine")]
    [InlineData("The image was built on this machine: there is no registry to compare it with.", "The image was built on this machine")]
    [InlineData("registry-1.docker.io did not answer (No such host is known).", "The registry did not answer: no internet")]
    [InlineData("Something else", "Something else.")]
    public void The_words_of_MatDock_and_the_registries_are_made_plain(string message, string starts)
        => Assert.StartsWith(starts, AppUpdateRules.Plain(message));

    private const string CatalogEntry = """
        id: matdrive
        name: MatDrive
        description: Files.
        services:
          db:
            image: postgres:18
            environment:
              POSTGRES_DB: matdrive
          web:
            image: ghcr.io/real-ttx/matdrive:latest
          worker:
            build: ./worker
          tool:
            image: ${TOOL_IMAGE:-busybox}
        """;

    [Fact]
    public void The_images_of_a_compose_file_are_read_per_service()
    {
        var images = AppUpdateRules.ImagesOf(CatalogEntry);
        Assert.Equal(3, images.Count);
        Assert.Equal("postgres:18", images["db"]);
        Assert.False(images.ContainsKey("worker"));
        Assert.Empty(AppUpdateRules.ImagesOf("services: [unclosed"));
        Assert.Empty(AppUpdateRules.ImagesOf(null));
        Assert.Empty(AppUpdateRules.ImagesOf("name: no services"));
    }

    [Fact]
    public void A_newer_image_downloaded_but_not_started_is_an_update()
    {
        Assert.True(AppUpdateRules.Downloaded("sha256:4c3003f7", "sha256:d3991074"));
        Assert.False(AppUpdateRules.Downloaded("sha256:4c3003f7", "SHA256:4C3003F7"));
        Assert.False(AppUpdateRules.Downloaded("sha256:4c3003f7", null));
        Assert.Equal("web: a newer image of ghcr.io/real-ttx/matdrive:latest is downloaded and waits to be started",
            new AppUpdateItem("web", "ghcr.io/real-ttx/matdrive:latest", AppUpdateRules.DownloadedTarget, AppUpdateKind.Image).Text);
    }

    [Fact]
    public void A_newer_catalog_entry_that_names_another_image_is_an_update()
    {
        var deployed = AppUpdateRules.ImagesOf("""
            services:
              db:
                image: postgres:17
              web:
                image: ghcr.io/real-ttx/matdrive
              tool:
                image: busybox:1.36
            """);
        var change = Assert.Single(AppUpdateRules.DefinitionChanges(AppUpdateRules.ImagesOf(CatalogEntry), deployed));
        Assert.Equal(new AppUpdateItem("db", "postgres:17", "postgres:18", AppUpdateKind.Definition), change);
        Assert.Equal("db: postgres:17 → postgres:18", change.Text);
    }

    [Theory]
    [InlineData("postgres", "postgres:latest")]
    [InlineData("docker.io/library/postgres:17", "postgres:17")]
    [InlineData("localhost:5000/team/app", "localhost:5000/team/app:latest")]
    [InlineData("ghcr.io/x/y@sha256:abc", "ghcr.io/x/y@sha256:abc")]
    public void An_image_is_compared_as_Docker_reads_it(string image, string normal)
        => Assert.Equal(normal, AppUpdateRules.Normalize(image));

    // ------------------------------------------------------------------ the choice of each app

    private static UpdateSettings Settings(string mode, params (long Id, string Policy)[] policies)
    {
        var settings = new UpdateSettings { Mode = mode };
        foreach (var (id, policy) in policies)
        {
            settings.AppPolicies[AppUpdatePolicy.Key(id)] = policy;
        }

        return settings;
    }

    [Fact]
    public void Without_a_choice_an_app_follows_the_automatic_updates()
    {
        Assert.Equal(AppUpdatePolicy.Auto, AppUpdatePolicy.Effective(Settings(UpdateMode.Apps), 1));
        Assert.Equal(AppUpdatePolicy.Auto, AppUpdatePolicy.Effective(Settings(UpdateMode.All), 1));
        Assert.Equal(AppUpdatePolicy.Notify, AppUpdatePolicy.Effective(Settings(UpdateMode.Off), 1));
        Assert.Equal(AppUpdatePolicy.Off, AppUpdatePolicy.Effective(Settings(UpdateMode.Apps, (1, "off")), 1));
        Assert.Equal(AppUpdatePolicy.Auto, AppUpdatePolicy.Effective(Settings(UpdateMode.Off, (1, "AUTO")), 1));
        Assert.Equal(AppUpdatePolicy.Default, AppUpdatePolicy.Normalize("nonsense"));
    }

    [Fact]
    public void The_night_installs_what_is_new_or_unsure_of_the_apps_that_install_by_themselves()
    {
        var settings = Settings(UpdateMode.Apps, (3, AppUpdatePolicy.Notify), (4, AppUpdatePolicy.Off));
        var found = new Dictionary<long, AppUpdateState>
        {
            [1] = new() { CheckedAt = Now, Items = [new AppUpdateItem("web", "a", "b", AppUpdateKind.Image)] },
            [2] = new() { CheckedAt = Now },
            [3] = new() { CheckedAt = Now, Items = [new AppUpdateItem("web", "a", "b", AppUpdateKind.Image)] },
            [5] = new() { CheckedAt = Now, Problems = ["web: The registry did not answer."] },
        };

        Assert.Equal([1L, 5, 6], AppUpdateRules.NightApps([1, 2, 3, 4, 5, 6], found, settings));
        Assert.Equal(1, AppUpdateRules.Told([1, 2, 3, 4, 5, 6], found, settings));
    }

    [Fact]
    public void The_night_runs_when_an_app_installs_by_itself_although_the_rest_is_off()
    {
        Assert.False(AppUpdateRules.NightRuns(Settings(UpdateMode.Off)));
        Assert.True(AppUpdateRules.NightRuns(Settings(UpdateMode.Off, (7, AppUpdatePolicy.Auto))));
        var window = Settings(UpdateMode.Off, (7, AppUpdatePolicy.Auto));
        Assert.True(UpdateWindow.IsDue(window, DateTime.Today.AddHours(3).AddMinutes(10)));
        Assert.False(UpdateWindow.IsDue(Settings(UpdateMode.Off, (7, AppUpdatePolicy.Notify)), DateTime.Today.AddHours(3).AddMinutes(10)));
    }

    [Fact]
    public void The_mark_counts_the_apps_with_something_new_that_are_looked_for()
    {
        var settings = Settings(UpdateMode.Apps, (2, AppUpdatePolicy.Off));
        settings.Apps["1"] = new AppUpdateState { CheckedAt = Now, Items = [new AppUpdateItem("web", "a", "b", AppUpdateKind.Image)] };
        settings.Apps["2"] = new AppUpdateState { CheckedAt = Now, Items = [new AppUpdateItem("web", "a", "b", AppUpdateKind.Image)] };
        settings.Apps["3"] = new AppUpdateState { CheckedAt = Now };
        Assert.Equal(1, settings.AppsWaiting);
        Assert.Equal("an update of an app", settings.Notice);
        Assert.Equal([1L], AppUpdateRules.Waiting(settings, [1, 2, 3]));

        settings.Apps["3"].Items.Add(new AppUpdateItem("db", "postgres:17", "postgres:18", AppUpdateKind.Definition));
        Assert.Equal("updates of 2 apps", settings.Notice);

        // a newer MatOS and the computer come first
        settings.Check = new SelfUpdateCheck { Available = true };
        Assert.Equal("new version of MatOS", settings.Notice);
    }

    [Fact]
    public void The_notification_is_raised_again_only_when_what_waits_changes()
    {
        var settings = Settings(UpdateMode.Apps);
        settings.Apps["1"] = new AppUpdateState { Items = [new AppUpdateItem("web", "a", "sha256:1", AppUpdateKind.Image)] };
        var first = AppUpdateRules.WaitingKey(settings, [1]);
        Assert.Equal(first, AppUpdateRules.WaitingKey(settings, [1]));
        settings.Apps["1"].Items[0] = new AppUpdateItem("web", "a", "sha256:2", AppUpdateKind.Image);
        Assert.NotEqual(first, AppUpdateRules.WaitingKey(settings, [1]));
        Assert.Equal(16, first.Length);
    }

    [Fact]
    public void A_look_keeps_how_the_last_update_ended()
    {
        var kept = new AppUpdateState { UpdatedAt = Now.AddDays(-1), UpdateOk = false, UpdateMessage = "It failed.", Items = [new AppUpdateItem("x", "a", "b", AppUpdateKind.Image)] };
        var merged = AppUpdateRules.Merge(kept, new AppUpdateState { CheckedAt = Now });
        Assert.Empty(merged.Items);
        Assert.False(merged.UpdateOk);
        Assert.Equal("It failed.", merged.UpdateMessage);
    }

    [Fact]
    public void The_progress_of_an_update_of_several_apps_is_read_from_its_log()
    {
        Assert.Equal((0, 0, (string?)null), AppUpdateRules.Progress("▶ Update apps\n"));
        Assert.Equal((0, 3, "MatDock"), AppUpdateRules.Progress("▶ Update apps\nApps to update: 3.\n--- MatDock\nPulling ...\n"));
        Assert.Equal((2, 3, "MatDrive"), AppUpdateRules.Progress("Apps to update: 3.\n--- MatDock\nok\n--- Matcad\nok\n--- MatDrive\n"));
        Assert.Equal((1, 2, "Matcad"), AppUpdateRules.Progress("--- MatDock\n--- Matcad\n"));
    }

    [Fact]
    public void The_row_of_an_app_is_its_managed_stack_in_its_environment()
    {
        var rows = new[]
        {
            JsonNode.Parse("""{"stack":"mattiverse-matdo","managed":false,"environmentId":1}""")!.AsObject(),
            JsonNode.Parse("""{"stack":"mattiverse-matdo","managed":true,"environmentId":2}""")!.AsObject(),
            JsonNode.Parse("""{"stack":"mattiverse-matdo","managed":true,"environmentId":1}""")!.AsObject(),
        };
        var here = new InstalledApp { ProjectName = "mattiverse-matdo" };
        var node = new InstalledApp { ProjectName = "mattiverse-matdo", NodeId = 2 };
        Assert.Same(rows[2], AppUpdateService.Row(rows, here, 1));
        Assert.Same(rows[1], AppUpdateService.Row(rows, node, 1));
        Assert.Null(AppUpdateService.Row(rows, new InstalledApp { ProjectName = "other" }, 1));
    }

    // ------------------------------------------------------------------ an update that does not work is put back

    [Fact]
    public async Task A_new_definition_that_does_not_come_up_is_put_back_in_MatDock()
    {
        var matdock = new ScriptedMatDock()
            .On("GET stacks/mattiverse-matdrive", """{"composeYaml":"services:\n  db:\n    image: postgres:17\n","envContent":"A=1"}""")
            .On("POST stacks/mattiverse-matdrive/actions/update", """{"operationId":"u1"}""")
            .On("GET operations/u1", """{"finished":true,"status":"failed","error":"The containers did not come up healthy; the old images were put back."}""")
            .On("PUT stacks/mattiverse-matdrive", """{"operationId":"d1"}""")
            .On("GET operations/d1", """{"finished":true,"status":"succeeded"}""");
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var engine = new MatDockEngine(new MatDockClient(new Locator(), new Factory(matdock)), cache);
        var app = new InstalledApp { Slug = "matdrive", ProjectName = "mattiverse-matdrive" };
        var spec = new StackSpec("mattiverse-matdrive", "matdrive", "services:\n  db:\n    image: postgres:18\n", "A=1");
        var log = new List<string>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => engine.UpdateAsync(app, spec, log.Add));

        Assert.StartsWith("The update did not work and was put back", ex.Message);
        var puts = matdock.Seen.Where(s => s.StartsWith("PUT ", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, puts.Count);
        Assert.Contains("postgres:18", puts[0]);
        Assert.Contains("\"deploy\":false", puts[0]);
        Assert.Contains("postgres:17", puts[1]);
        Assert.Contains("\"deploy\":true", puts[1]);
        Assert.Contains(log, l => l == "The app runs as before the update.");
        // MatDock's update (with its health check) brought the new definition, no bare redeploy
        Assert.DoesNotContain(matdock.Seen, s => s.Contains("actions/redeploy", StringComparison.Ordinal) || s.Contains("actions/pull", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_update_without_a_new_definition_is_MatDocks_update_alone()
    {
        var matdock = new ScriptedMatDock()
            .On("GET stacks/mattiverse-matdrive", """{"composeYaml":"services:\n  db:\n    image: postgres:17\n","envContent":"A=1"}""")
            .On("POST stacks/mattiverse-matdrive/actions/update", """{"operationId":"u1"}""")
            .On("GET operations/u1", """{"finished":true,"status":"succeeded","result":{"changed":false,"rolledBack":false}}""");
        using var cache = new Microsoft.Extensions.Caching.Memory.MemoryCache(new Microsoft.Extensions.Caching.Memory.MemoryCacheOptions());
        var engine = new MatDockEngine(new MatDockClient(new Locator(), new Factory(matdock)), cache);
        var app = new InstalledApp { Slug = "matdrive", ProjectName = "mattiverse-matdrive" };
        var same = new StackSpec("mattiverse-matdrive", "matdrive", "services:\n  db:\n    image: postgres:17\n", "A=1");

        Assert.False(await engine.UpdateAsync(app, same, _ => { }));
        Assert.DoesNotContain(matdock.Seen, s => s.StartsWith("PUT ", StringComparison.Ordinal));
    }

    private sealed class ScriptedMatDock : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _answers = new(StringComparer.Ordinal);

        public List<string> Seen { get; } = [];

        public ScriptedMatDock On(string request, string json)
        {
            _answers[request] = json;
            return this;
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath.Replace("/api/v1/", string.Empty, StringComparison.Ordinal);
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add($"{request.Method} {path} {body}");
            return _answers.TryGetValue($"{request.Method} {path}", out var json)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") }
                : new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        }
    }

    private sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class Locator : EngineLocator
    {
        public Locator() : base(null!, null!, null!, null!, null!)
        {
        }

        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default)
            => Task.FromResult<EngineEndpoint?>(new EngineEndpoint(null!, "http://matdock.test", "key"));
    }
}
