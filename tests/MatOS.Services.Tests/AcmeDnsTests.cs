using System.Net;
using System.Net.Http.Json;
using System.Text;
using MatOS.Services.Api;
using MatOS.Services.Data;
using MatOS.Services.Dns;
using MatOS.Services.Instances;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatOS.Services.Tests;

/// <summary>
/// The DNS challenge for one certificate of a free address (docs/SERVICES.md "One certificate for a free address"): the credential, the update of acme-dns,
/// the TXT record the zone answers, and everything that must be refused.
/// </summary>
public sealed class AcmeDnsTests
{
    private const string Challenge = "LoqXcYV8q5ONbJQxbmR7SCTNo3tiAXDfowyjxAjEuX0";
    private const string Second = "9ihDbjxoSsJXVFcRJm_aMBvMPaJAKS5Dg4kQZOM-5kY";

    // ------------------------------------------------------------------ the store of the values

    [Fact]
    public void The_store_keeps_the_last_two_values_the_newest_first_for_an_hour()
    {
        var time = new ManualTime();
        var store = new AcmeChallenges(time);
        Assert.Empty(store.Values("anna"));

        store.Set("anna", "one");
        store.Set("anna", "two");
        Assert.Equal(["two", "one"], store.Values("anna"));

        store.Set("anna", "two");
        Assert.Equal(["two", "one"], store.Values("anna"));

        store.Set("anna", "three");
        Assert.Equal(["three", "two"], store.Values("anna"));
        Assert.Empty(store.Values("bert"));

        time.Advance(AcmeChallenges.Lifetime - TimeSpan.FromSeconds(1));
        Assert.Equal(["three", "two"], store.Values("anna"));
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Empty(store.Values("anna"));

        store.Set("anna", "four");
        store.Clear("anna");
        Assert.Empty(store.Values("anna"));
    }

    [Theory]
    [InlineData(Challenge, true)]
    [InlineData(Second, true)]
    [InlineData("short", false)]
    [InlineData("LoqXcYV8q5ONbJQxbmR7SCTNo3tiAXDfowyjxAjEuX0=", false)]
    [InlineData("LoqXcYV8q5ONbJQxbmR7SCTNo3tiAXDfowyjxAjE X0", false)]
    [InlineData("LoqXcYV8q5ONbJQxbmR7SCTNo3tiAXDfowyjxAjE+X0", false)]
    [InlineData(null, false)]
    public void Only_a_challenge_value_gets_into_the_zone(string? txt, bool ok) => Assert.Equal(ok, AcmeCredentials.IsChallengeValue(txt));

    [Fact]
    public void A_credential_matches_only_its_own_password()
    {
        var password = AcmeCredentials.CreatePassword();
        Assert.StartsWith(AcmeCredentials.Prefix, password, StringComparison.Ordinal);
        var hash = AcmeCredentials.Hash(password);
        Assert.True(AcmeCredentials.Matches(password, hash));
        Assert.False(AcmeCredentials.Matches(AcmeCredentials.CreatePassword(), hash));
        Assert.False(AcmeCredentials.Matches(password, null));
        Assert.False(AcmeCredentials.Matches("", hash));
        Assert.True(AcmeCredentials.LooksLikeUser(AcmeCredentials.CreateUser()));
        Assert.False(AcmeCredentials.LooksLikeUser("anna"));
    }

    // ------------------------------------------------------------------ the zone

    [Fact]
    public async Task The_zone_answers_the_values_as_txt_at_the_challenge_name_only()
    {
        var instances = new Dictionary<string, InstanceAddress>
        {
            ["anna"] = new("anna", InstanceMode.Tunnel, null, null),
            ["bert"] = new("bert", InstanceMode.Tunnel, null, null, Blocked: true),
        };
        var store = new AcmeChallenges(TimeProvider.System);
        store.Set("anna", Challenge);
        store.Set("anna", Second);
        store.Set("bert", Challenge);
        var responder = new DnsResponder(
            new DnsZone(RunningService.Zone, ["services.mattiverse.de"], RunningService.EdgeIpv4, null, 60),
            (name, _) => ValueTask.FromResult(instances.GetValueOrDefault(name)), challenges: store.Values);

        async Task<DnsAnswer> Ask(string name, ushort type) =>
            DnsAnswer.Read((await responder.RespondAsync(DnsPackets.Query(name, type), DnsResponder.UdpLimit, CancellationToken.None))!);

        var answer = await Ask("_acme-challenge.anna.my.mattiverse.de", DnsType.Txt);
        Assert.Equal(DnsRcode.NoError, answer.Rcode);
        Assert.True(answer.Authoritative);
        Assert.Equal([Second, Challenge], answer.Answers.Select(Text));
        Assert.All(answer.Answers, r => Assert.Equal(AcmeChallenges.Ttl, r.Ttl));

        // Upper case is the same name (resolvers randomise the case of the question).
        Assert.Equal(2, (await Ask("_ACME-challenge.Anna.my.mattiverse.de", DnsType.Txt)).Answers.Count);

        // The name itself and every other has no TXT: no data, with the SOA.
        var plain = await Ask("anna.my.mattiverse.de", DnsType.Txt);
        Assert.Equal(DnsRcode.NoError, plain.Rcode);
        Assert.Empty(plain.Answers);
        Assert.Equal(1, plain.AuthorityCount);
        Assert.DoesNotContain((await Ask("_acme-challenge.anna.my.mattiverse.de", DnsType.A)).Answers, r => r.Type == DnsType.Txt);
        Assert.Equal(DnsRcode.NxDomain, (await Ask("_acme-challenge.app.anna.my.mattiverse.de", DnsType.Txt)).Rcode);

        // A blocked name answers nothing at all.
        Assert.Equal(DnsRcode.NxDomain, (await Ask("_acme-challenge.bert.my.mattiverse.de", DnsType.Txt)).Rcode);
    }

    // ------------------------------------------------------------------ the API, end to end

    [Fact]
    public async Task An_installation_gets_a_credential_that_sets_only_its_own_challenge_and_the_zone_answers_it()
    {
        await using var service = await RunningService.StartAsync();
        var anna = await service.RegisterAsync("anna");
        var bert = await service.RegisterAsync("bert");

        using var anonymous = service.Client();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/v1/instance/acme", null)).StatusCode);

        var credential = await IssueAsync(service, anna);
        Assert.Equal("anna", credential.Subdomain);
        Assert.Equal("_acme-challenge.anna.my.mattiverse.de", credential.Fulldomain);
        Assert.EndsWith("/acme-dns", credential.ServerUrl, StringComparison.Ordinal);
        Assert.DoesNotContain(anna, credential.Password, StringComparison.Ordinal);

        // What Caddy's acmedns module sends: POST <server_url>/update, the credential in two headers, the subdomain and the value.
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(service, credential, "anna", Challenge)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(service, credential, "anna", Second)).StatusCode);
        var txt = await DynDnsPageTests.AskAsync(service.Dns, "_acme-challenge.anna.my.mattiverse.de", DnsType.Txt);
        Assert.Equal([Second, Challenge], txt.Answers.Select(Text));

        // A wrong password, another name, a value that is no challenge, no credential at all.
        Assert.Equal(HttpStatusCode.Unauthorized, (await UpdateAsync(service, credential with { Password = AcmeCredentials.CreatePassword() }, "anna", Challenge)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UpdateAsync(service, credential, "bert", Challenge)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await UpdateAsync(service, credential, "anna", "v=spf1 include:example.com ~all")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UpdateAsync(service, credential with { Username = "anna" }, "anna", Challenge)).StatusCode);
        Assert.Empty((await DynDnsPageTests.AskAsync(service.Dns, "_acme-challenge.bert.my.mattiverse.de", DnsType.Txt)).Answers);

        // Bert's credential cannot write Anna's record.
        var forBert = await IssueAsync(service, bert);
        Assert.Equal(HttpStatusCode.BadRequest, (await UpdateAsync(service, forBert, "anna", Challenge)).StatusCode);

        // A new credential ends the one before.
        var again = await IssueAsync(service, anna);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UpdateAsync(service, credential, "anna", Challenge)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await UpdateAsync(service, again, "anna", Challenge)).StatusCode);

        // A new key of the name (it moved to another MatOS) ends it too.
        await using (var scope = service.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            var row = await db.Instances.SingleAsync(i => i.Name == "bert");
            row.KeyHash = InstanceKeys.Hash(InstanceKeys.Create());
            await db.SaveChangesAsync();
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await UpdateAsync(service, forBert, "bert", Challenge)).StatusCode);

        // Removed: the update is refused and the values leave the zone.
        using var client = service.Client(anna);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync("/api/v1/instance/acme")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UpdateAsync(service, again, "anna", Challenge)).StatusCode);
        Assert.Empty((await DynDnsPageTests.AskAsync(service.Dns, "_acme-challenge.anna.my.mattiverse.de", DnsType.Txt)).Answers);
    }

    [Fact]
    public async Task A_blocked_name_gets_no_credential_and_its_credential_stops()
    {
        await using var service = await RunningService.StartAsync();
        var key = await service.RegisterAsync("carl");
        var credential = await IssueAsync(service, key);
        await using (var scope = service.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            await db.Instances.Where(i => i.Name == "carl").ExecuteUpdateAsync(s => s.SetProperty(i => i.Blocked, true));
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await UpdateAsync(service, credential, "carl", Challenge)).StatusCode);
        using var client = service.Client(key);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/v1/instance/acme", null)).StatusCode);
    }

    private static async Task<AcmeCredential> IssueAsync(RunningService service, string key)
    {
        using var client = service.Client(key);
        var response = await client.PostAsync("/api/v1/instance/acme", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<AcmeCredential>())!;
    }

    private static async Task<HttpResponseMessage> UpdateAsync(RunningService service, AcmeCredential credential, string subdomain, string txt)
    {
        using var client = service.Client();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(credential.ServerUrl).AbsolutePath + "/update")
        {
            Content = JsonContent.Create(new { subdomain, txt }),
        };
        request.Headers.Add("X-Api-User", credential.Username);
        request.Headers.Add("X-Api-Key", credential.Password);
        return await client.SendAsync(request);
    }

    /// <summary>The text of a TXT record of one character-string.</summary>
    private static string Text(DnsRecord record) => Encoding.ASCII.GetString(record.Data, 1, record.Data[0]);

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
