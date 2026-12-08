using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Integrations;
using MatOS.Core.Setup;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;

namespace MatOS.Tests;

/// <summary>
/// Matcad and the DNS challenge of an own domain (docs/ARCHITECTURE.md "Domain and DNS"): the waits each provider needs (Netcup publishes a record only after 10 to
/// 20 minutes) put into Matcad's settings, Caddy's refusal read from Matcad's answers, and the account tested through Matcad before the first start goes on or
/// Settings, General saves it.
/// </summary>
public class MatcadDnsTests
{
    private static readonly DnsProvider Netcup = DnsProviders.Find("netcup")!;
    private static readonly DnsProvider Cloudflare = DnsProviders.Find("cloudflare")!;

    private static readonly Dictionary<string, string> NetcupAccount = new() { ["customerNumber"] = "12345", ["apiKey"] = "the-key", ["apiPassword"] = "the-password" };

    // ------------------------------------------------------------------ the waits of each provider

    [Fact]
    public void Netcup_waits_ten_minutes_and_checks_for_fifteen_the_others_take_Caddys_default()
    {
        Assert.Equal(new DnsPropagation(600, 900), Netcup.Propagation);
        Assert.True(Cloudflare.Propagation.IsDefault);
        Assert.True(DnsProviders.Find("hetzner")!.Propagation.IsDefault);
        Assert.Contains("300 seconds", Netcup.Note);
        Assert.Contains("20 minutes", Netcup.Note);
        Assert.Null(Cloudflare.Note);
    }

    [Fact]
    public void The_waits_change_only_when_they_differ_and_never_cut_what_a_person_set()
    {
        Assert.Equal(new DnsPropagation(600, 900), DnsProviders.PropagationChange(DnsPropagation.Default, Netcup));
        Assert.Null(DnsProviders.PropagationChange(new DnsPropagation(600, 900), Netcup));
        Assert.Null(DnsProviders.PropagationChange(new DnsPropagation(1200, 1800), Netcup)); // longer, set by hand in Matcad
        Assert.Equal(new DnsPropagation(1200, 900), DnsProviders.PropagationChange(new DnsPropagation(1200, 300), Netcup));

        // Another provider: MatOS's Netcup waits go back to Caddy's default, a person's own waits stay.
        Assert.Equal(DnsPropagation.Default, DnsProviders.PropagationChange(new DnsPropagation(600, 900), Cloudflare));
        Assert.Equal(DnsPropagation.Default, DnsProviders.PropagationChange(new DnsPropagation(600, 900), null));
        Assert.Null(DnsProviders.PropagationChange(new DnsPropagation(60, 300), Cloudflare));
        Assert.Null(DnsProviders.PropagationChange(DnsPropagation.Default, Cloudflare));
    }

    [Fact]
    public async Task Configure_puts_Netcups_waits_into_Matcads_settings_and_keeps_the_rest()
    {
        var stub = new Stub().Answer("GET", "settings", """{"baseDomain":null,"acmeEmail":"me@example.com","portalMode":"inline","acmePropagationDelaySeconds":0,"acmePropagationTimeoutSeconds":0,"setupCompleted":false}""")
            .Answer("PUT", "settings", """{"ok":true,"error":null,"setupCompleted":true}""");

        var change = await Matcad(stub).ConfigureAsync("example.com", Netcup);

        Assert.True(change.Written);
        Assert.Equal(new DnsPropagation(600, 900), change.Propagation);
        Assert.Null(change.ApplyError);
        var body = stub.Body("PUT", "settings")!;
        Assert.Equal(600, body["acmePropagationDelaySeconds"]!.GetValue<int>());
        Assert.Equal(900, body["acmePropagationTimeoutSeconds"]!.GetValue<int>());
        Assert.Equal("example.com", body["baseDomain"]!.GetValue<string>());
        Assert.True(body["setupCompleted"]!.GetValue<bool>());
        Assert.Equal("me@example.com", body["acmeEmail"]!.GetValue<string>());
    }

    [Fact]
    public async Task Configure_writes_nothing_when_Matcad_has_it_all_already()
    {
        var stub = new Stub().Answer("GET", "settings", """{"baseDomain":"example.com","acmePropagationDelaySeconds":600,"acmePropagationTimeoutSeconds":900,"setupCompleted":true}""");

        var change = await Matcad(stub).ConfigureAsync("example.com", Netcup);

        Assert.False(change.Written);
        Assert.Null(stub.Body("PUT", "settings"));
    }

    [Fact]
    public async Task Configure_puts_the_waits_back_when_the_account_is_not_Netcup_any_more()
    {
        var stub = new Stub().Answer("GET", "settings", """{"baseDomain":"example.com","acmePropagationDelaySeconds":600,"acmePropagationTimeoutSeconds":900,"setupCompleted":true}""");

        var change = await Matcad(stub).ConfigureAsync("example.com", Cloudflare);

        Assert.Equal(DnsPropagation.Default, change.Propagation);
        Assert.Equal(0, stub.Body("PUT", "settings")!["acmePropagationDelaySeconds"]!.GetValue<int>());
    }

    // ------------------------------------------------------------------ Caddy's refusal in Matcad's answers

    [Fact]
    public async Task Caddys_refusal_of_the_settings_is_read_from_ok_and_error()
    {
        var stub = new Stub().Answer("GET", "settings", """{"baseDomain":"old.example.com","setupCompleted":true}""")
            .Answer("PUT", "settings", """{"ok":false,"error":"loading config: dns provider netcup: unknown module"}""");

        var change = await Matcad(stub).ConfigureAsync("example.com", Netcup);

        Assert.Equal("loading config: dns provider netcup: unknown module", change.ApplyError);
    }

    [Fact]
    public async Task Caddys_refusal_of_a_route_is_read_from_applied()
    {
        var refused = new Stub().Answer("GET", "routes/manual", "[]")
            .Answer("POST", "routes", """{"route":{"id":3,"host":"files.example.com"},"applied":{"ok":false,"error":"adapting config: bad upstream"}}""");
        var fine = new Stub().Answer("GET", "routes/manual", "[]")
            .Answer("POST", "routes", """{"route":{"id":3,"host":"files.example.com"},"applied":{"ok":true,"error":null}}""");

        Assert.Equal("adapting config: bad upstream", await Matcad(refused).UpsertRouteAsync("files.example.com", "http://files:80", "Files"));
        Assert.Null(await Matcad(fine).UpsertRouteAsync("files.example.com", "http://files:80", "Files"));
        Assert.Equal("adapting config: bad upstream", await Matcad(refused).UpsertWildcardRouteAsync("example.com", 1, "https://matos.example.com", "MatOS wildcard"));
    }

    [Theory]
    [InlineData("""{"ok":true}""", null)]
    [InlineData("""{"id":4,"name":"x"}""", null)]
    [InlineData("""{"applied":{"ok":false}}""", "Caddy did not take the configuration.")]
    [InlineData("""{"ok":false,"error":"  boom  "}""", "boom")]
    public void ApplyErrorOf_reads_both_shapes(string json, string? expected)
        => Assert.Equal(expected, MatcadClient.ApplyErrorOf(JsonNode.Parse(json)));

    // ------------------------------------------------------------------ the account tested

    [Fact]
    public async Task The_account_is_tested_through_Matcad_with_its_field_names()
    {
        var stub = new Stub().Answer("GET", "status", """{"version":"0.15.0","apiVersion":1}""")
            .Answer("POST", "providers/test", """{"ok":false,"message":"Netcup login failed: The api password is wrong."}""");
        var check = Check(stub);

        var result = await check.CheckAsync(Netcup, NetcupAccount);

        Assert.Equal(DnsAccountResult.Refused, result!.State);
        Assert.Equal("Netcup login failed: The api password is wrong.", result.Message);
        var body = stub.Body("POST", "providers/test")!;
        Assert.Equal("netcup", body["type"]!.GetValue<string>());
        Assert.Equal("12345", body["credentials"]!["customer_number"]!.GetValue<string>());
        Assert.Equal("the-password", body["credentials"]!["api_password"]!.GetValue<string>());

        // The same account again within two minutes (the test of the first start runs after every change): Matcad is not asked twice.
        await check.CheckAsync(Netcup, NetcupAccount);
        Assert.Equal(1, stub.Count("POST", "providers/test"));
    }

    [Fact]
    public async Task Without_Matcad_or_with_an_empty_field_nothing_is_tested()
    {
        var stub = new Stub();
        Assert.Null(await Check(stub, installed: false).CheckAsync(Netcup, NetcupAccount));
        Assert.Null(await Check(stub).CheckAsync(Netcup, new Dictionary<string, string> { ["customerNumber"] = "1", ["apiKey"] = "k" }));
        Assert.Equal(0, stub.Count("POST", "providers/test"));

        // A Matcad that does not answer its status is not asked either.
        Assert.Null(await Check(new Stub().Fail("GET", "status")).CheckAsync(Netcup, NetcupAccount));
    }

    [Fact]
    public void Matcads_answer_in_MatOSs_words()
    {
        Assert.Equal(new DnsAccountResult(DnsAccountResult.Ok, "Netcup accepted the account."), DnsAccountCheck.Read(Netcup, true, "Login OK"));
        Assert.Equal(DnsAccountResult.Untested, DnsAccountCheck.Read(DnsProviders.Find("hetzner")!, null, "No credential test available").State);
        Assert.Equal("Netcup did not accept the account.", DnsAccountCheck.Read(Netcup, false, " ").Message);
    }

    [Fact]
    public void Settings_General_refuses_only_an_account_the_provider_refused()
    {
        Assert.Equal("Netcup did not accept the account: wrong password. Check the fields and save again.",
            DnsAccountCheck.Refusal(Netcup, new DnsAccountResult(DnsAccountResult.Refused, "wrong password.")));
        Assert.Null(DnsAccountCheck.Refusal(Netcup, new DnsAccountResult(DnsAccountResult.Ok, "fine")));
        Assert.Null(DnsAccountCheck.Refusal(Netcup, new DnsAccountResult(DnsAccountResult.Untested, "no test")));
        Assert.Null(DnsAccountCheck.Refusal(Netcup, null));
    }

    [Fact]
    public void The_first_start_has_a_row_for_the_account_that_keeps_the_person_when_it_is_refused()
    {
        Assert.Equal(SetupTest.Account, SetupTest.All[SetupTest.All.ToList().IndexOf(SetupTest.Domain) + 1]);
        Assert.False(SetupTest.IsAdvisory(SetupTest.Account));

        var refused = SetupTest.AccountRow(Netcup, true, new DnsAccountResult(DnsAccountResult.Refused, "Netcup login failed."));
        Assert.Equal(SetupTest.Failed, refused.State);
        Assert.Equal("Your DNS account works", refused.Label);
        Assert.Equal("Netcup did not accept the account: Netcup login failed.", refused.Text);
        Assert.False(SetupTest.CanContinue([refused]));

        Assert.Equal(SetupTest.Done, SetupTest.AccountRow(Netcup, true, new DnsAccountResult(DnsAccountResult.Ok, "Netcup accepted the account.")).State);
        Assert.Equal(SetupTest.Skip, SetupTest.AccountRow(Netcup, true, null).State); // Matcad is not there yet
        Assert.Contains("every field", SetupTest.AccountRow(Netcup, false, null).Text);
        Assert.True(SetupTest.CanContinue([SetupTest.AccountRow(Netcup, true, null)]));
    }

    // ------------------------------------------------------------------ stubs

    private static MatcadClient Matcad(Stub stub, bool installed = true) => new(new StubLocator(installed), new StubFactory(stub));

    private static DnsAccountCheck Check(Stub stub, bool installed = true)
        => new(Matcad(stub, installed), new MemoryCache(new MemoryCacheOptions()), NullLogger<DnsAccountCheck>.Instance);

    private sealed class Stub : HttpMessageHandler
    {
        private readonly Dictionary<string, string> _answers = new();
        private readonly HashSet<string> _failing = new();
        private readonly List<(string Key, JsonNode? Body)> _seen = new();

        public Stub Answer(string method, string path, string json)
        {
            _answers[$"{method} {path}"] = json;
            return this;
        }

        public Stub Fail(string method, string path)
        {
            _failing.Add($"{method} {path}");
            return this;
        }

        public JsonNode? Body(string method, string path) => _seen.LastOrDefault(s => s.Key == $"{method} {path}").Body;

        public int Count(string method, string path) => _seen.Count(s => s.Key == $"{method} {path}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var key = $"{request.Method} {request.RequestUri!.AbsolutePath.Replace("/api/v1/", string.Empty)}";
            var text = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            _seen.Add((key, string.IsNullOrEmpty(text) ? null : JsonNode.Parse(text)));
            if (_failing.Contains(key))
            {
                throw new HttpRequestException("Connection refused");
            }

            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(_answers.GetValueOrDefault(key, "{}"), Encoding.UTF8, "application/json") };
        }
    }

    private sealed class StubFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class StubLocator(bool installed) : EngineLocator(null!, null!, null!, null!, null!)
    {
        public override Task<EngineEndpoint?> FindAsync(string catalogId, string keyVariable, CancellationToken ct = default)
            => Task.FromResult(installed ? new EngineEndpoint(null!, "http://matcad.test", "key") : null);
    }
}
