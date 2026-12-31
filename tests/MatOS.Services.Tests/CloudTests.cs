using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using MatOS.Services.Admin;
using MatOS.Services.Api;
using MatOS.Services.Cloud;
using MatOS.Services.Data;
using MatOS.Services.Instances;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatOS.Services.Tests;

/// <summary>
/// The Mattiverse Cloud (docs/SERVICES.md "Mattiverse accounts", "Linking a MatOS", "Several addresses per account", "The portal"): the pieces on their own
/// (TOTP, the codes) and the real service in-process: a sign-up confirmed by its mail, the sign-in of the portal, the device flow, the addresses of an
/// account, the claim of a name from before, the limits, the block and the deletion.
/// </summary>
public sealed partial class CloudTests
{
    private const string Password = "a long and good password";

    // ------------------------------------------------------------------ the pieces

    [Fact]
    public void Totp_follows_rfc_6238()
    {
        // RFC 6238, appendix B: the SHA-1 secret "12345678901234567890" (Base32 below) at 59 s is 94287082; six digits are its last six.
        const string secret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        Assert.Equal("287082", Totp.Code(secret, 59 / 30));
        Assert.Equal("081804", Totp.Code(secret, 1111111109 / 30));
        var now = DateTimeOffset.FromUnixTimeSeconds(1111111109);
        Assert.Equal(1111111109 / 30, Totp.Verify(secret, "081804", now));
        Assert.Equal(1111111109 / 30, Totp.Verify(secret, "081 804", now));
        // Used once: the same step is not taken again; a step too far is not taken at all.
        Assert.Null(Totp.Verify(secret, "081804", now, lastStep: 1111111109 / 30));
        Assert.Null(Totp.Verify(secret, Totp.Code(secret, (1111111109 / 30) + 3), now));
        Assert.Null(Totp.Verify(secret, "12345", now));
    }

    [Fact]
    public void A_new_secret_round_trips_and_the_recovery_codes_are_hashed_alike()
    {
        var secret = Totp.NewSecret();
        Assert.Equal(32, secret.Length);
        var now = DateTimeOffset.UtcNow;
        Assert.NotNull(Totp.Verify(secret, Totp.Code(secret, Totp.StepOf(now)), now));
        var codes = Totp.NewRecoveryCodes();
        Assert.Equal(Totp.RecoveryCodeCount, codes.Distinct().Count());
        Assert.Matches("^[a-z0-9]{4}-[a-z0-9]{4}-[a-z0-9]{4}$", codes[0]);
        Assert.Equal(Totp.HashRecoveryCode(codes[0]), Totp.HashRecoveryCode(codes[0].ToUpperInvariant().Replace("-", " ", StringComparison.Ordinal)));
        Assert.Contains("otpauth://totp/Mattiverse%20Cloud:anna%40example.com?secret=" + secret, Totp.Uri(secret, "anna@example.com"), StringComparison.Ordinal);
        var (path, size) = Totp.QrPath(Totp.Uri(secret, "anna@example.com"));
        Assert.True(size >= 21);
        Assert.StartsWith("M", path, StringComparison.Ordinal);
    }

    [Fact]
    public void User_codes_are_typed_loosely_and_networks_hide_the_address()
    {
        var code = CloudKeys.UserCode();
        Assert.Equal(CloudKeys.UserCodeLength, code.Length);
        Assert.Equal(code, CloudKeys.NormalizeUserCode(CloudKeys.FormatUserCode(code).ToLowerInvariant()));
        Assert.Equal("BCDFGHJK", CloudKeys.NormalizeUserCode(" bcdf - ghjk "));
        Assert.Null(CloudKeys.NormalizeUserCode("ABCD-EFGH"));
        Assert.Null(CloudKeys.NormalizeUserCode("BCDF"));
        Assert.Equal("BCDF-GHJK", CloudKeys.FormatUserCode("BCDFGHJK"));
        Assert.Equal("203.0.113.0/24", CloudKeys.NetworkOf(IPAddress.Parse("203.0.113.77")));
        Assert.Equal("2001:db8:1234::/48", CloudKeys.NetworkOf(IPAddress.Parse("2001:db8:1234:5678::1")));
        Assert.StartsWith("mvi_", CloudKeys.InstallationKey(), StringComparison.Ordinal);
        Assert.True(CloudKeys.LooksLikeToken(CloudKeys.Token()));
        Assert.False(CloudKeys.LooksLikeToken("../../etc/passwd"));
    }

    [Theory]
    [InlineData("/account/link?code=BCDF-GHJK", "/account/link?code=BCDF-GHJK")]
    [InlineData("/account", "/account")]
    [InlineData("https://evil.example/account", "/account")]
    [InlineData("//evil.example/account", "/account")]
    [InlineData("/admin", "/account")]
    [InlineData("/account\\..\\admin", "/account")]
    [InlineData(null, "/account")]
    public void The_portal_only_returns_to_itself(string? returnUrl, string expected) => Assert.Equal(expected, PortalReturn.Safe(returnUrl));

    // ------------------------------------------------------------------ the running service

    [Fact]
    public async Task Without_an_account_no_new_name_and_no_port_check_of_the_api()
    {
        await using var cloud = await Cloud.StartAsync();
        using var client = cloud.Service.Client();
        var register = await client.PostAsJsonAsync("/api/v1/instances", new { name = "anna" });
        Assert.Equal(HttpStatusCode.Forbidden, register.StatusCode);
        Assert.Equal("account-required", (await register.Content.ReadFromJsonAsync<ApiError>())!.Error);
        var ports = await client.PostAsync("/api/v1/ports/check", null);
        Assert.Equal(HttpStatusCode.Unauthorized, ports.StatusCode);
        Assert.Equal("account-required", (await ports.Content.ReadFromJsonAsync<ApiError>())!.Error);

        // The name check stays open: the first start asks it while the person types.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/names/anna")).StatusCode);
    }

    [Fact]
    public async Task A_sign_up_is_confirmed_by_its_mail_and_then_signs_in()
    {
        await using var cloud = await Cloud.StartAsync();
        var browser = new Browser(cloud.Service);

        // Unconfirmed: the sign-in says so and lets nobody in.
        var signUp = await browser.PostFormAsync("/account/signup", "/account/signup",
            new() { ["Input.Email"] = "Anna@Example.com", ["Input.Password"] = Password, ["Input.ConfirmPassword"] = Password });
        Assert.Equal(HttpStatusCode.OK, signUp.StatusCode);
        Assert.Contains("Check your mail", await signUp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var mail = await cloud.Mailbox.WaitAsync("anna@example.com", "Confirm your Mattiverse account");
        Assert.False(await browser.SignInAsync("anna@example.com", Password));
        Assert.Contains("confirm your e-mail address first", browser.LastPage, StringComparison.Ordinal);

        // The link shows a button; the POST confirms; a second use is refused.
        var link = LinkOf(mail);
        Assert.Contains("Confirm my address", await browser.GetStringAsync(link), StringComparison.Ordinal);
        var confirm = await browser.PostFormAsync(link, link, new() { ["Token"] = TokenOf(link) });
        Assert.Contains("Your account is ready", await confirm.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("cannot be used any more", await browser.GetStringAsync(link), StringComparison.Ordinal);

        Assert.False(await browser.SignInAsync("anna@example.com", "wrong password"));
        Assert.True(await browser.SignInAsync("anna@example.com", Password));
        Assert.Contains("No MatOS linked yet", await browser.GetStringAsync("/account"), StringComparison.Ordinal);

        // A sign-up with the address again: the same answer on the page, a mail that says so, and the password stays.
        var again = new Browser(cloud.Service);
        var second = await again.PostFormAsync("/account/signup", "/account/signup",
            new() { ["Input.Email"] = "anna@example.com", ["Input.Password"] = "another good password", ["Input.ConfirmPassword"] = "another good password" });
        Assert.Contains("Check your mail", await second.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        await cloud.Mailbox.WaitAsync("anna@example.com", "Your Mattiverse account");
        Assert.False(await again.SignInAsync("anna@example.com", "another good password"));

        // The sign-out ends the session on the server: the cookie of before opens nothing.
        var signOut = await browser.PostFormAsync("/account/settings", "/account/signout", []);
        Assert.Equal(HttpStatusCode.Redirect, signOut.StatusCode);
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync("/account")).StatusCode);
    }

    [Fact]
    public async Task A_sign_up_takes_the_password_rules_and_the_limit_per_address()
    {
        await using var cloud = await Cloud.StartAsync("--Services:Accounts:SignUpsPerIpPerDay=2");
        await using var scope = cloud.Service.App.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<CloudAccounts>();
        var client = IPAddress.Parse("203.0.113.5");
        Assert.Equal(SignUpStatus.InvalidEmail, await accounts.SignUpAsync("not an address", Password, client, CancellationToken.None));
        Assert.Equal(SignUpStatus.WeakPassword, await accounts.SignUpAsync("bob@example.com", "password", client, CancellationToken.None));
        Assert.Equal(SignUpStatus.WeakPassword, await accounts.SignUpAsync("bob@example.com", "xxbob@example.comxx", client, CancellationToken.None));
        Assert.Equal(SignUpStatus.Sent, await accounts.SignUpAsync("bob@example.com", Password, client, CancellationToken.None));
        Assert.Equal(SignUpStatus.Sent, await accounts.SignUpAsync("carol@example.com", Password, client, CancellationToken.None));
        Assert.Equal(SignUpStatus.TooMany, await accounts.SignUpAsync("dave@example.com", Password, client, CancellationToken.None));
        Assert.Equal(SignUpStatus.Sent, await accounts.SignUpAsync("dave@example.com", Password, IPAddress.Parse("198.51.100.9"), CancellationToken.None));
    }

    [Fact]
    public async Task Without_a_way_to_send_mails_the_sign_up_is_closed()
    {
        await using var service = await RunningService.StartAsync("--Services:Accounts:Required=true", "--Services:PublicUrl=http://127.0.0.1");
        var browser = new Browser(service);
        Assert.Contains("The sign-up is not open yet", await browser.GetStringAsync("/account/signup"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_portal_answers_on_the_host_of_the_api_only_with_the_strict_headers()
    {
        await using var cloud = await Cloud.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = cloud.Service.BaseUri };

        var signIn = await client.GetAsync("/account/signin");
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.Contains("frame-ancestors 'none'", signIn.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
        Assert.Equal("no-referrer", signIn.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("noindex, nofollow", signIn.Headers.GetValues("X-Robots-Tag").Single());

        // Signed out, a page of the portal leads to the sign-in; /link to the page that approves a code (the code kept).
        var mine = await client.GetAsync("/account");
        Assert.Equal(HttpStatusCode.Redirect, mine.StatusCode);
        Assert.StartsWith("/account/signin", mine.Headers.Location!.OriginalString.Replace(cloud.Service.BaseUri.ToString().TrimEnd('/'), "", StringComparison.Ordinal), StringComparison.Ordinal);
        var link = await client.GetAsync("/link?code=bcdf-ghjk");
        Assert.Equal(HttpStatusCode.Redirect, link.StatusCode);
        Assert.Equal("/account/link?code=BCDF-GHJK", link.Headers.Location!.OriginalString);

        // Never on the zone or below it: those names belong to the installations.
        foreach (var host in new[] { RunningService.Zone, "anna." + RunningService.Zone })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/account/signin");
            request.Headers.Host = host;
            Assert.Equal(HttpStatusCode.NotFound, (await client.SendAsync(request)).StatusCode);
        }
    }

    [Fact]
    public async Task A_matos_links_through_the_device_flow_and_gets_its_addresses_through_its_key()
    {
        await using var cloud = await Cloud.StartAsync("--Services:Accounts:AddressesPerAccount=2");
        var browser = await cloud.AccountAsync("anna@example.com");
        using var matos = cloud.Service.Client();
        matos.DefaultRequestHeaders.UserAgent.ParseAdd("MatOS/1.2.3-20261129");

        // MatOS asks for a link: a device code (its secret), a user code (for the person), the page.
        var start = await (await matos.PostAsJsonAsync("/api/v1/link", new { label = "Home server" })).Content.ReadFromJsonAsync<LinkStartResponse>();
        Assert.NotNull(start);
        Assert.Matches("^[A-Z]{4}-[A-Z]{4}$", start!.UserCode);
        Assert.Equal("http://127.0.0.1/link", start.VerificationUri);
        Assert.Equal(start.VerificationUri + "?code=" + start.UserCode, start.VerificationUriComplete);
        Assert.Equal("authorization-pending", await PollErrorAsync(matos, start.DeviceCode));
        Assert.Equal("slow-down", await PollErrorAsync(matos, start.DeviceCode));

        // The person sees the code, the name and the version, and links it (renamed on the way).
        var page = await browser.GetStringAsync("/account/link?code=" + start.UserCode.ToLowerInvariant());
        Assert.Contains("A MatOS wants to link with your account", page, StringComparison.Ordinal);
        Assert.Contains("1.2.3-20261129", page, StringComparison.Ordinal);
        Assert.Contains("127.0.0.0/24", page, StringComparison.Ordinal);
        var approve = await browser.PostFormAsync("/account/link?code=" + start.UserCode, "/account/link?code=" + start.UserCode,
            new() { ["code"] = start.UserCode, ["Label"] = "Anna's server" });
        Assert.Contains("is linked to your account", await approve.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        await Task.Delay(TimeSpan.FromSeconds(DeviceLinks.Interval));
        var linked = await PollAsync(matos, start.DeviceCode);
        Assert.Equal("anna@example.com", linked.Email);
        Assert.Equal("Anna's server", linked.Installation.Label);
        Assert.StartsWith("mvi_", linked.Key, StringComparison.Ordinal);
        Assert.Equal("expired", await PollErrorAsync(matos, start.DeviceCode));

        // With its key: the installation, a new address (the key of the name comes once), the tunnel with that key.
        using var linkedClient = cloud.Service.Client(linked.Key);
        linkedClient.DefaultRequestHeaders.UserAgent.ParseAdd("MatOS/1.2.4-20261130");
        var view = await linkedClient.GetFromJsonAsync<InstallationView>("/api/v1/installation");
        Assert.Equal("Anna's server", view!.Label);
        Assert.Equal("1.2.4-20261130", view.Version);
        Assert.Empty(view.Addresses);
        Assert.Equal(2, view.AddressLimit);

        var created = await linkedClient.PostAsJsonAsync("/api/v1/installation/addresses", new { name = "anna" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var address = await created.Content.ReadFromJsonAsync<AddressResponse>();
        Assert.Equal("tunnel", address!.Mode);
        await using (var tunnel = await FakeTunnelClient.ConnectAsync(cloud.Service.BaseUri, address.Key, _ => new IPEndPoint(IPAddress.Loopback, 1)))
        {
            await cloud.Service.WaitForTunnelAsync("anna");
        }

        view = await linkedClient.GetFromJsonAsync<InstallationView>("/api/v1/installation");
        Assert.Equal("here", Assert.Single(view!.Addresses).Assigned);
        Assert.Equal("matos", view.Addresses[0].Kind);
        Assert.Equal(HttpStatusCode.Conflict, (await linkedClient.PostAsJsonAsync("/api/v1/installation/addresses", new { name = "anna" })).StatusCode);

        // The port check of the API takes the key of the installation (the address of a test is not a public one: 422, not 401).
        Assert.Equal((HttpStatusCode)422, (await linkedClient.PostAsync("/api/v1/ports/check", null)).StatusCode);

        // The portal shows it.
        var mine = await browser.GetStringAsync("/account");
        Assert.Contains("Anna&#x27;s server", mine, StringComparison.Ordinal);
        Assert.Contains("anna.my.mattiverse.de", mine, StringComparison.Ordinal);

        // The limit of the account: a second name, then no third.
        Assert.Equal(HttpStatusCode.Created, (await linkedClient.PostAsJsonAsync("/api/v1/installation/addresses", new { name = "anna-two" })).StatusCode);
        var third = await linkedClient.PostAsJsonAsync("/api/v1/installation/addresses", new { name = "anna-three" });
        Assert.Equal(HttpStatusCode.Conflict, third.StatusCode);
        Assert.Equal("address-limit", (await third.Content.ReadFromJsonAsync<ApiError>())!.Error);

        // MatOS unlinks itself: its key stops; the names stay with the account, assigned to none, with new keys (the tunnel key of before stops too).
        Assert.Equal(HttpStatusCode.NoContent, (await linkedClient.DeleteAsync("/api/v1/installation")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await linkedClient.GetAsync("/api/v1/installation")).StatusCode);
        using (var old = cloud.Service.Client(address.Key))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await old.GetAsync("/api/v1/instance")).StatusCode);
        }

        await using var check = cloud.Service.App.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<ServicesDbContext>();
        var anna = await db.Instances.SingleAsync(i => i.Name == "anna");
        Assert.NotNull(anna.AccountId);
        Assert.Null(anna.InstallationId);
    }

    [Fact]
    public async Task A_refused_link_gives_matos_nothing()
    {
        await using var cloud = await Cloud.StartAsync();
        var browser = await cloud.AccountAsync("anna@example.com");
        using var matos = cloud.Service.Client();
        var start = (await (await matos.PostAsJsonAsync("/api/v1/link", new { label = "Not mine" })).Content.ReadFromJsonAsync<LinkStartResponse>())!;
        var deny = await browser.PostFormAsync("/account/link?code=" + start.UserCode, "/account/link?handler=Deny&code=" + start.UserCode, new() { ["code"] = start.UserCode });
        Assert.Contains("The request was refused", await deny.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Equal("denied", await PollErrorAsync(matos, start.DeviceCode));
        Assert.Equal("invalid", await PollErrorAsync(matos, "not-a-device-code-at-all"));
        Assert.Contains("No MatOS waits for this code", await browser.GetStringAsync("/account/link?code=BCDF-GHJK"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_from_before_the_accounts_is_claimed_and_moved_with_new_keys()
    {
        await using var cloud = await Cloud.StartAsync();
        var anna = await cloud.LinkAsync("anna@example.com", "Home");
        var bob = await cloud.LinkAsync("bob@example.com", "Bob's");

        // A name registered before the accounts: it works with its key, and has no account.
        string legacyKey;
        await using (var scope = cloud.Service.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            var result = await scope.ServiceProvider.GetRequiredService<Registrar>()
                .RegisterAsync(db, "oldname", "1.0", IPAddress.Parse("203.0.113.1"), dynDnsOnly: false, CancellationToken.None);
            legacyKey = result.Key!;
        }

        using var annaClient = cloud.Service.Client(anna.Key);
        using var bobClient = cloud.Service.Client(bob.Key);
        Assert.Equal(HttpStatusCode.BadRequest, (await annaClient.PostAsJsonAsync("/api/v1/installation/claim", new { key = "mos_wrong" })).StatusCode);
        var claim = await annaClient.PostAsJsonAsync("/api/v1/installation/claim", new { key = legacyKey });
        Assert.Equal(HttpStatusCode.OK, claim.StatusCode);
        Assert.Equal("oldname", (await claim.Content.ReadFromJsonAsync<ClaimResponse>())!.Name);
        var claimedByOther = await bobClient.PostAsJsonAsync("/api/v1/installation/claim", new { key = legacyKey });
        Assert.Equal("claimed", (await claimedByOther.Content.ReadFromJsonAsync<ApiError>())!.Error);

        // The key stays the same through the claim: nothing changes for the tunnel.
        using (var legacy = cloud.Service.Client(legacyKey))
        {
            Assert.Equal(HttpStatusCode.OK, (await legacy.GetAsync("/api/v1/instance")).StatusCode);
        }

        // Another account cannot use it; the same account's other MatOS only once the portal moved it (a new key; the one of before stops).
        Assert.Equal(HttpStatusCode.NotFound, (await bobClient.PostAsync("/api/v1/installation/addresses/oldname/use", null)).StatusCode);
        var annaSecond = await cloud.LinkAsync("anna@example.com", "Laptop", signIn: false);
        using var secondClient = cloud.Service.Client(annaSecond.Key);
        var elsewhere = await secondClient.PostAsync("/api/v1/installation/addresses/oldname/use", null);
        Assert.Equal("assigned-elsewhere", (await elsewhere.Content.ReadFromJsonAsync<ApiError>())!.Error);

        await using (var scope = cloud.Service.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            var account = await db.Accounts.SingleAsync(a => a.Email == "anna@example.com");
            var moved = await scope.ServiceProvider.GetRequiredService<CloudAddresses>().AssignAsync(account, "oldname", null, CancellationToken.None);
            Assert.True(moved.Ok);
        }

        var used = await secondClient.PostAsync("/api/v1/installation/addresses/oldname/use", null);
        Assert.Equal(HttpStatusCode.OK, used.StatusCode);
        var newKey = (await used.Content.ReadFromJsonAsync<AddressResponse>())!.Key;
        using (var legacy = cloud.Service.Client(legacyKey))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await legacy.GetAsync("/api/v1/instance")).StatusCode);
        }

        using (var current = cloud.Service.Client(newKey))
        {
            Assert.Equal(HttpStatusCode.OK, (await current.GetAsync("/api/v1/instance")).StatusCode);
        }
    }

    [Fact]
    public async Task A_name_for_a_router_comes_from_the_portal_with_its_key_once()
    {
        await using var cloud = await Cloud.StartAsync();
        var browser = await cloud.AccountAsync("anna@example.com");
        var made = await browser.PostFormAsync("/account/address", "/account/address", new() { ["Name"] = "anna-box", ["Kind"] = "dyndns" });
        var html = await made.Content.ReadAsStringAsync();
        Assert.Contains("anna-box.my.mattiverse.de is ready", html, StringComparison.Ordinal);
        var key = KeyRegex().Match(html).Groups[1].Value;
        Assert.StartsWith("mos_", key, StringComparison.Ordinal);

        // DynDNS with that key (an address of the documentation is not a public one: dnserr, but the key is taken).
        using var router = cloud.Service.Client();
        router.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("anna-box:" + key)));
        Assert.DoesNotContain("badauth", await router.GetStringAsync("/nic/update?hostname=anna-box.my.mattiverse.de&myip=8.8.8.8"), StringComparison.Ordinal);

        // A new key: the old one stops.
        var renewed = await browser.PostFormAsync("/account/address?name=anna-box", "/account/address?handler=Key", new() { ["name"] = "anna-box" });
        var newKey = KeyRegex().Match(await renewed.Content.ReadAsStringAsync()).Groups[1].Value;
        Assert.NotEqual(key, newKey);
        Assert.Contains("badauth", await router.GetStringAsync("/nic/update?hostname=anna-box.my.mattiverse.de&myip=8.8.8.8"), StringComparison.Ordinal);

        // Give it back: the name is free again.
        var back = await browser.PostFormAsync("/account/address?name=anna-box", "/account/address?handler=Release", new() { ["name"] = "anna-box" });
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        var free = await (await router.GetAsync("/api/v1/names/anna-box")).Content.ReadFromJsonAsync<NameAvailability>();
        Assert.True(free!.Available);
    }

    [Fact]
    public async Task The_second_step_asks_for_a_code_and_takes_a_recovery_code_once()
    {
        await using var cloud = await Cloud.StartAsync();
        var browser = await cloud.AccountAsync("anna@example.com");
        List<string> codes;
        string secret;
        await using (var scope = cloud.Service.App.Services.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<CloudAccounts>();
            var account = await scope.ServiceProvider.GetRequiredService<ServicesDbContext>().Accounts.SingleAsync();
            (secret, _) = accounts.NewSecondStep();
            if (Totp.Verify(secret, "000000", DateTimeOffset.UtcNow) is null)
            {
                Assert.Null(await accounts.EnableSecondStepAsync(account, secret, "000000", CancellationToken.None));
            }

            codes = (await accounts.EnableSecondStepAsync(account, secret, Totp.Code(secret, Totp.StepOf(DateTimeOffset.UtcNow)), CancellationToken.None))!;
        }

        Assert.Equal(Totp.RecoveryCodeCount, codes.Count);
        var other = new Browser(cloud.Service);
        Assert.False(await other.SignInAsync("anna@example.com", Password));
        Assert.Contains("The second step", other.LastPage, StringComparison.Ordinal);
        var ticket = TicketRegex().Match(other.LastPage).Groups[1].Value;
        Assert.NotEmpty(ticket);

        var wrong = await other.PostFormAsync("/account/signin", "/account/signin?handler=Code", new() { ["ticket"] = WebUtility.HtmlDecode(ticket), ["code"] = "123456" });
        Assert.Contains("The code is not right", await wrong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var right = await other.PostFormAsync("/account/signin", "/account/signin?handler=Code", new() { ["ticket"] = WebUtility.HtmlDecode(ticket), ["code"] = codes[0] });
        Assert.Equal(HttpStatusCode.Redirect, right.StatusCode);

        // The recovery code is used up.
        var third = new Browser(cloud.Service);
        Assert.False(await third.SignInAsync("anna@example.com", Password));
        var again = await third.PostFormAsync("/account/signin", "/account/signin?handler=Code",
            new() { ["ticket"] = WebUtility.HtmlDecode(TicketRegex().Match(third.LastPage).Groups[1].Value), ["code"] = codes[0] });
        Assert.Contains("The code is not right", await again.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_blocked_account_blocks_its_names_and_its_keys_and_unblocking_gives_them_back()
    {
        await using var cloud = await Cloud.StartAsync();
        var linked = await cloud.LinkAsync("anna@example.com", "Home");
        using var matos = cloud.Service.Client(linked.Key);
        var address = (await (await matos.PostAsJsonAsync("/api/v1/installation/addresses", new { name = "anna" })).Content.ReadFromJsonAsync<AddressResponse>())!;

        await using (var scope = cloud.Service.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            var account = await db.Accounts.SingleAsync();
            await scope.ServiceProvider.GetRequiredService<AccountAdmin>().BlockAsync(account, "abuse", "admin@example.com", CancellationToken.None);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await matos.GetAsync("/api/v1/installation")).StatusCode);
        using (var name = cloud.Service.Client(address.Key))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await name.PutAsJsonAsync("/api/v1/instance", new { mode = "tunnel" })).StatusCode);
        }

        Assert.False(await new Browser(cloud.Service).SignInAsync("anna@example.com", Password));

        await using (var scope = cloud.Service.App.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            var account = await db.Accounts.SingleAsync();
            await scope.ServiceProvider.GetRequiredService<AccountAdmin>().UnblockAsync(account, "admin@example.com", CancellationToken.None);
            Assert.False((await db.Instances.AsNoTracking().SingleAsync(i => i.Name == "anna")).Blocked);
            Assert.Equal(2, await db.AdminActions.CountAsync(a => a.AccountId == account.Id));
        }

        Assert.Equal(HttpStatusCode.OK, (await matos.GetAsync("/api/v1/installation")).StatusCode);
    }

    [Fact]
    public async Task Deleting_an_account_gives_its_names_back_and_keeps_no_personal_data()
    {
        await using var cloud = await Cloud.StartAsync();
        var linked = await cloud.LinkAsync("anna@example.com", "Home");
        using var matos = cloud.Service.Client(linked.Key);
        await matos.PostAsJsonAsync("/api/v1/installation/addresses", new { name = "anna" });

        var browser = new Browser(cloud.Service);
        Assert.True(await browser.SignInAsync("anna@example.com", Password));
        var refused = await browser.PostFormAsync("/account/settings?tab=delete", "/account/settings?handler=Delete", new() { ["Current"] = Password });
        Assert.Contains("Please confirm", await refused.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        var deleted = await browser.PostFormAsync("/account/settings?tab=delete", "/account/settings?handler=Delete", new() { ["Current"] = Password, ["Sure"] = "true" });
        Assert.Equal(HttpStatusCode.Redirect, deleted.StatusCode);
        await cloud.Mailbox.WaitAsync("anna@example.com", "Your Mattiverse account was deleted");

        await using var scope = cloud.Service.App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
        Assert.False(await db.Instances.AnyAsync(i => i.Name == "anna"));
        Assert.False(await db.Installations.IgnoreQueryFilters().AnyAsync());
        Assert.False(await db.AccountSessions.IgnoreQueryFilters().AnyAsync());
        var row = await db.Accounts.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(UpdateState.Deleted, row.UpdateState);
        Assert.Equal($"deleted-{row.Id}", row.Email);
        Assert.Empty(row.PasswordHash);
        Assert.Equal(HttpStatusCode.Unauthorized, (await matos.GetAsync("/api/v1/installation")).StatusCode);

        // The address is free for a new account.
        Assert.Equal(SignUpStatus.Sent, await scope.ServiceProvider.GetRequiredService<CloudAccounts>()
            .SignUpAsync("anna@example.com", Password, IPAddress.Parse("203.0.113.9"), CancellationToken.None));
    }

    [Fact]
    public async Task The_cleanup_removes_accounts_that_were_never_confirmed()
    {
        await using var cloud = await Cloud.StartAsync();
        await using var scope = cloud.Service.App.Services.CreateAsyncScope();
        var accounts = scope.ServiceProvider.GetRequiredService<CloudAccounts>();
        var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
        await accounts.SignUpAsync("late@example.com", Password, IPAddress.Parse("203.0.113.4"), CancellationToken.None);
        await accounts.SignUpAsync("fresh@example.com", Password, IPAddress.Parse("203.0.113.4"), CancellationToken.None);
        await db.Accounts.Where(a => a.Email == "late@example.com").ExecuteUpdateAsync(s => s.SetProperty(a => a.CreateDate, DateTime.UtcNow.AddDays(-8)));

        await cloud.Service.App.Services.GetRequiredService<CloudCleanup>().RunAsync(CancellationToken.None);
        Assert.Equal(["fresh@example.com"], await db.Accounts.AsNoTracking().Select(a => a.Email).ToListAsync());
    }

    [Fact]
    public async Task The_admin_area_lists_the_accounts_and_sets_a_limit()
    {
        await using var cloud = await Cloud.StartAsync();
        await cloud.Service.WithAdminAsync("root@example.com", "Start12345");
        await cloud.AccountAsync("anna@example.com");
        var admin = new Browser(cloud.Service);
        var signIn = await admin.PostFormAsync("/admin/signin", "/admin/signin", new() { ["Input.Email"] = "root@example.com", ["Input.Password"] = "Start12345" });
        Assert.Equal(HttpStatusCode.Redirect, signIn.StatusCode);
        var list = await admin.GetStringAsync("/admin/accounts");
        Assert.Contains("anna@example.com", list, StringComparison.Ordinal);
        var id = Regex.Match(list, "/admin/accounts/details\\?id=(\\d+)", RegexOptions.IgnoreCase).Groups[1].Value;
        var limit = await admin.PostFormAsync($"/admin/accounts/details?id={id}", $"/admin/accounts/details?id={id}&handler=Limit", new() { ["Limit"] = "5" });
        Assert.Equal(HttpStatusCode.Redirect, limit.StatusCode);
        Assert.Contains("0 of 5", await admin.GetStringAsync($"/admin/accounts/details?id={id}"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_administrator_makes_an_account_without_a_mail_and_the_person_sets_the_password()
    {
        await using var service = await RunningService.StartAsync("--Services:Accounts:Required=true", "--Services:PublicUrl=http://127.0.0.1");
        await service.WithAdminAsync("root@example.com", "Start12345");
        var admin = new Browser(service);
        await admin.PostFormAsync("/admin/signin", "/admin/signin", new() { ["Input.Email"] = "root@example.com", ["Input.Password"] = "Start12345" });
        async Task<string> InviteAsync(string email) => WebUtility.HtmlDecode(
            await (await admin.PostFormAsync("/admin/accounts/new", "/admin/accounts/new", new() { ["Email"] = email })).Content.ReadAsStringAsync());

        Assert.Contains("/admin/accounts/new", await admin.GetStringAsync("/admin/accounts"), StringComparison.OrdinalIgnoreCase);
        var first = new Uri(LinkRegex().Match(await InviteAsync("carl@example.com")).Value).PathAndQuery;
        var second = new Uri(LinkRegex().Match(await InviteAsync(" Carl@Example.com")).Value).PathAndQuery;
        Assert.NotEqual(first, second);

        // Before the link nobody gets in, and only the newest link works.
        var person = new Browser(service);
        Assert.False(await person.SignInAsync("carl@example.com", ""));
        Assert.Contains("cannot be used any more", await person.GetStringAsync(first), StringComparison.Ordinal);
        var done = await person.PostFormAsync(second, "/account/reset", new() { ["Token"] = TokenOf(second), ["Input.Password"] = Password, ["Input.ConfirmPassword"] = Password });
        Assert.Contains("Your password is set", await done.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.True(await person.SignInAsync("carl@example.com", Password));
        Assert.Contains("cannot be used any more", await new Browser(service).GetStringAsync(second), StringComparison.Ordinal);

        // A confirmed account is the person's own: no link for it.
        var refused = await InviteAsync("carl@example.com");
        Assert.DoesNotMatch(LinkRegex(), refused);
        Assert.Contains("confirmed account already", refused, StringComparison.Ordinal);
        using var scope = service.App.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
        Assert.Equal(2, await db.AdminActions.CountAsync(a => a.Action == AdminActions.InviteAccount && a.UserEmail == "root@example.com"));

        // Not without the sign-in of the admin area.
        Assert.Equal(HttpStatusCode.Redirect, (await new Browser(service).Client.GetAsync("/admin/accounts/new")).StatusCode);
    }

    // ------------------------------------------------------------------ helpers

    private static async Task<string> PollErrorAsync(HttpClient matos, string deviceCode)
    {
        var answer = await matos.PostAsJsonAsync("/api/v1/link/token", new { deviceCode });
        Assert.Equal(HttpStatusCode.BadRequest, answer.StatusCode);
        return (await answer.Content.ReadFromJsonAsync<ApiError>())!.Error;
    }

    private static async Task<LinkTokenResponse> PollAsync(HttpClient matos, string deviceCode)
    {
        var answer = await matos.PostAsJsonAsync("/api/v1/link/token", new { deviceCode });
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        return (await answer.Content.ReadFromJsonAsync<LinkTokenResponse>())!;
    }

    private static string LinkOf(CloudMessage mail) => new Uri(LinkRegex().Match(mail.Text).Value).PathAndQuery;

    private static string TokenOf(string link) => link[(link.IndexOf("token=", StringComparison.Ordinal) + 6)..];

    [GeneratedRegex(@"http://\S+/account/\w+\?token=[A-Za-z0-9_-]+")]
    private static partial Regex LinkRegex();

    [GeneratedRegex("<pre id=\"key\"[^>]*>(mos_[A-Za-z0-9_-]+)</pre>")]
    private static partial Regex KeyRegex();

    [GeneratedRegex("name=\"ticket\" value=\"([^\"]+)\"")]
    private static partial Regex TicketRegex();

    [GeneratedRegex("name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"")]
    private static partial Regex TokenRegex();

    /// <summary>The mails of the service, kept for the test instead of sent.</summary>
    internal sealed class Mailbox : IMailSender
    {
        private readonly ConcurrentQueue<CloudMessage> _mails = new();

        public Task<bool> CanSendAsync(CancellationToken ct = default) => Task.FromResult(true);

        public Task SendAsync(CloudMessage message, CancellationToken ct)
        {
            _mails.Enqueue(message);
            return Task.CompletedTask;
        }

        public async Task<CloudMessage> WaitAsync(string to, string subject)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            while (true)
            {
                if (_mails.LastOrDefault(m => m.To == to && m.Subject == subject) is { } mail)
                {
                    return mail;
                }

                await Task.Delay(20, timeout.Token);
            }
        }
    }

    /// <summary>The service with the accounts required, its mails in a <see cref="Mailbox"/>, the API's host (127.0.0.1) as the portal's.</summary>
    internal sealed class Cloud : IAsyncDisposable
    {
        private Cloud(RunningService service, Mailbox mailbox)
        {
            Service = service;
            Mailbox = mailbox;
        }

        public RunningService Service { get; }

        public Mailbox Mailbox { get; }

        public ValueTask DisposeAsync() => Service.DisposeAsync();

        public static async Task<Cloud> StartAsync(params string[] extra)
        {
            var mailbox = new Mailbox();
            var service = await RunningService.StartWithAsync(
                s => s.AddSingleton<IMailSender>(mailbox),
                ["--Services:Accounts:Required=true", "--Services:PublicUrl=http://127.0.0.1", .. extra]);
            return new Cloud(service, mailbox);
        }

        /// <summary>A confirmed account, signed in in a browser of its own.</summary>
        public async Task<Browser> AccountAsync(string email)
        {
            await using (var scope = Service.App.Services.CreateAsyncScope())
            {
                var accounts = scope.ServiceProvider.GetRequiredService<CloudAccounts>();
                Assert.Equal(SignUpStatus.Sent, await accounts.SignUpAsync(email, Password, IPAddress.Parse("203.0.113.200"), CancellationToken.None));
                var mail = await Mailbox.WaitAsync(email, "Confirm your Mattiverse account");
                Assert.NotNull(await accounts.ConfirmAsync(TokenOf(LinkOf(mail)), CancellationToken.None));
            }

            var browser = new Browser(Service);
            Assert.True(await browser.SignInAsync(email, Password));
            return browser;
        }

        /// <summary>A linked installation of a (new, or with <paramref name="signIn"/> false an existing) account, through the device flow.</summary>
        public async Task<LinkTokenResponse> LinkAsync(string email, string label, bool signIn = true)
        {
            Browser browser;
            if (signIn)
            {
                browser = await AccountAsync(email);
            }
            else
            {
                browser = new Browser(Service);
                Assert.True(await browser.SignInAsync(email, Password));
            }

            using var matos = Service.Client();
            var start = (await (await matos.PostAsJsonAsync("/api/v1/link", new { label })).Content.ReadFromJsonAsync<LinkStartResponse>())!;
            await browser.PostFormAsync("/account/link?code=" + start.UserCode, "/account/link?code=" + start.UserCode, new() { ["code"] = start.UserCode, ["Label"] = label });
            return await PollAsync(matos, start.DeviceCode);
        }
    }

    /// <summary>A browser of the tests: keeps cookies, follows no redirect, and fills in the antiforgery token of the page it posts from.</summary>
    internal sealed class Browser
    {
        public Browser(RunningService service)
        {
            Client = new HttpClient(new HttpClientHandler { CookieContainer = Cookies, AllowAutoRedirect = false }) { BaseAddress = service.BaseUri };
        }

        public CookieContainer Cookies { get; } = new();

        public HttpClient Client { get; }

        public string LastPage { get; private set; } = "";

        public Task<HttpResponseMessage> GetAsync(string path) => Client.GetAsync(path);

        public Task<string> GetStringAsync(string path) => Client.GetStringAsync(path);

        /// <summary>True when the sign-in let the browser in (a redirect into the portal).</summary>
        public async Task<bool> SignInAsync(string email, string password)
        {
            var answer = await PostFormAsync("/account/signin", "/account/signin", new() { ["Input.Email"] = email, ["Input.Password"] = password });
            LastPage = await answer.Content.ReadAsStringAsync();
            return answer.StatusCode == HttpStatusCode.Redirect;
        }

        public async Task<HttpResponseMessage> PostFormAsync(string page, string action, Dictionary<string, string> fields)
        {
            var html = await Client.GetStringAsync(page);
            fields["__RequestVerificationToken"] = WebUtility.HtmlDecode(TokenRegex().Match(html).Groups[1].Value);
            return await Client.PostAsync(action, new FormUrlEncodedContent(fields));
        }
    }
}
