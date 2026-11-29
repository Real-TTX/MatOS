using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MatOS.Services.Cloud;
using MatOS.Services.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace MatOS.Services.Tests;

/// <summary>
/// The System mail (docs/SERVICES.md "The System mail") against a fake SMTP server: the three TLS modes, a refused sign-in, a mode that does not fit the
/// port, the password protected at rest, the mails of the accounts going through it, the page of the admin area, and the warnings while none is set.
/// </summary>
public sealed partial class SystemMailTests
{
    private const string User = "cloud@example.com";
    private const string Secret = "the password of the mailbox";

    [Theory]
    [InlineData(FakeSmtpTls.StartTls, MailSecurity.StartTls, true)]
    [InlineData(FakeSmtpTls.Implicit, MailSecurity.Tls, true)]
    [InlineData(FakeSmtpTls.None, MailSecurity.None, false)]
    public async Task Each_tls_mode_checks_saves_and_sends(FakeSmtpTls serverTls, MailSecurity security, bool overTls)
    {
        await using var smtp = new FakeSmtpServer(serverTls, User, Secret);
        await using var service = await StartAsync();
        var mail = service.App.Services.GetRequiredService<SystemMail>();

        Assert.Null(await mail.SaveAsync(Input(smtp.Port, security), CancellationToken.None));
        Assert.True(await mail.IsConfiguredAsync());
        await mail.SendAsync(new CloudMessage("anna@example.com", "Hello", "A line with a link https://services.example/account/confirm?token=" + new string('x', 60)), CancellationToken.None);

        var sent = Assert.Single(smtp.Mails);
        Assert.Equal(overTls, sent.OverTls);
        Assert.Equal(User, sent.SignedIn);
        Assert.Equal("cloud@mattiverse.de", sent.From);
        Assert.Equal(["anna@example.com"], sent.To);
        Assert.Contains("Subject: Hello", sent.Data, StringComparison.Ordinal);
        Assert.Contains("Mattiverse Cloud <cloud@mattiverse.de>", sent.Data, StringComparison.Ordinal);
        Assert.Contains("token=" + new string('x', 60), Unfold(sent.Data), StringComparison.Ordinal);
        Assert.NotNull((await mail.GetAsync())!.LastSentAt);
    }

    [Fact]
    public async Task A_refused_sign_in_is_said_plainly_and_nothing_is_saved()
    {
        await using var smtp = new FakeSmtpServer(FakeSmtpTls.StartTls, User, Secret);
        await using var service = await StartAsync();
        var mail = service.App.Services.GetRequiredService<SystemMail>();
        var problem = await mail.SaveAsync(Input(smtp.Port, MailSecurity.StartTls) with { Password = "wrong" }, CancellationToken.None);
        Assert.Equal("The mail server refused the user name or the password.", problem);
        Assert.False(await mail.IsConfiguredAsync());
        Assert.Empty(smtp.Mails);
    }

    [Fact]
    public async Task A_mode_that_does_not_fit_the_port_and_a_closed_port_are_said_plainly()
    {
        await using var service = await StartAsync();
        var mail = service.App.Services.GetRequiredService<SystemMail>();

        await using (var plain = new FakeSmtpServer(FakeSmtpTls.None, User, Secret))
        {
            Assert.Contains("TLS", await mail.SaveAsync(Input(plain.Port, MailSecurity.Tls), CancellationToken.None), StringComparison.Ordinal);
            Assert.Contains("does not offer STARTTLS", await mail.SaveAsync(Input(plain.Port, MailSecurity.StartTls), CancellationToken.None), StringComparison.Ordinal);
        }

        var closed = FreePort();
        Assert.Contains("cannot be reached", await mail.SaveAsync(Input(closed, MailSecurity.StartTls), CancellationToken.None), StringComparison.Ordinal);
        Assert.Contains("sender address", await mail.SaveAsync(Input(closed, MailSecurity.StartTls) with { FromAddress = "nobody" }, CancellationToken.None), StringComparison.Ordinal);
        Assert.False(await mail.IsConfiguredAsync());
    }

    [Fact]
    public async Task The_password_is_protected_at_rest_kept_when_left_empty_and_removed_on_request()
    {
        await using var smtp = new FakeSmtpServer(FakeSmtpTls.StartTls, User, Secret);
        await using var service = await StartAsync();
        var mail = service.App.Services.GetRequiredService<SystemMail>();
        Assert.Null(await mail.SaveAsync(Input(smtp.Port, MailSecurity.StartTls), CancellationToken.None));

        await using (var scope = service.App.Services.CreateAsyncScope())
        {
            var row = await scope.ServiceProvider.GetRequiredService<ServicesDbContext>().MailSettings.SingleAsync();
            Assert.NotNull(row.ProtectedPassword);
            Assert.DoesNotContain(Secret, row.ProtectedPassword, StringComparison.Ordinal);
            Assert.DoesNotContain("mailbox", row.ProtectedPassword, StringComparison.Ordinal);
        }

        // Saved again without a password: the one that is set stays (the check signs in with it).
        Assert.Null(await mail.SaveAsync(Input(smtp.Port, MailSecurity.StartTls) with { Password = null, FromName = "Cloud" }, CancellationToken.None));
        Assert.Equal(Secret, (await mail.ServerAsync())!.Password);
        Assert.Equal("Cloud", (await mail.ServerAsync())!.FromName);

        // Removed on request: the server then refuses the mail without a sign-in, so nothing is saved.
        Assert.NotNull(await mail.SaveAsync(Input(smtp.Port, MailSecurity.StartTls) with { Password = null, ForgetPassword = true }, CancellationToken.None));

        await mail.RemoveAsync(CancellationToken.None);
        await using (var scope = service.App.Services.CreateAsyncScope())
        {
            Assert.False(await scope.ServiceProvider.GetRequiredService<ServicesDbContext>().MailSettings.IgnoreQueryFilters().AnyAsync());
        }
    }

    [Fact]
    public async Task A_mail_that_fails_is_kept_for_the_admin_area()
    {
        var smtp = new FakeSmtpServer(FakeSmtpTls.StartTls, User, Secret);
        await using var service = await StartAsync();
        var mail = service.App.Services.GetRequiredService<SystemMail>();
        Assert.Null(await mail.SaveAsync(Input(smtp.Port, MailSecurity.StartTls), CancellationToken.None));
        await smtp.DisposeAsync();

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => mail.SendAsync(new CloudMessage("anna@example.com", "Hello", "Hi"), CancellationToken.None));
        Assert.Contains("cannot be reached", failure.Message, StringComparison.Ordinal);
        var row = await mail.GetAsync();
        Assert.Equal(failure.Message, row!.LastError);
        Assert.NotNull(row.LastErrorAt);
    }

    [Fact]
    public async Task Without_a_system_mail_the_sign_up_and_the_admin_area_say_so_and_with_one_the_confirmation_goes_out()
    {
        await using var smtp = new FakeSmtpServer(FakeSmtpTls.StartTls, User, Secret);
        await using var service = await StartAsync("--Services:AdminEmail=root@example.com", "--Services:AdminPassword=Start12345");
        var visitor = new CloudTests.Browser(service);
        Assert.Contains("the mail of the Mattiverse Cloud is not set up", await visitor.GetStringAsync("/account/signup"), StringComparison.Ordinal);
        Assert.Contains("mail of the Mattiverse Cloud is not set up yet", await visitor.GetStringAsync("/account/forgot"), StringComparison.Ordinal);

        var admin = new CloudTests.Browser(service);
        Assert.Equal(HttpStatusCode.Redirect, (await admin.PostFormAsync("/admin/signin", "/admin/signin",
            new() { ["Input.Email"] = "root@example.com", ["Input.Password"] = "Start12345" })).StatusCode);
        Assert.Contains("No System mail is set up", await admin.GetStringAsync("/admin"), StringComparison.Ordinal);

        // The page refuses what does not work, with the reason, and saves what does.
        var refused = await admin.PostFormAsync("/admin/mail", "/admin/mail", Form(smtp.Port, "wrong"));
        Assert.Contains("Not saved: The mail server refused the user name or the password.", WebUtility.HtmlDecode(await refused.Content.ReadAsStringAsync()), StringComparison.Ordinal);
        var saved = await admin.PostFormAsync("/admin/mail", "/admin/mail", Form(smtp.Port, Secret));
        Assert.Equal(HttpStatusCode.Redirect, saved.StatusCode);
        var page = await admin.GetStringAsync("/admin/mail");
        Assert.Contains("A password is set. Leave this empty to keep it.", page, StringComparison.Ordinal);
        Assert.DoesNotContain(Secret, page, StringComparison.Ordinal);
        Assert.DoesNotContain("No System mail is set up", await admin.GetStringAsync("/admin"), StringComparison.Ordinal);

        var test = await admin.PostFormAsync("/admin/mail", "/admin/mail?handler=Test", new() { ["TestTo"] = "root@example.com" });
        Assert.Equal(HttpStatusCode.Redirect, test.StatusCode);
        Assert.Contains(smtp.Mails, m => m.To.Contains("root@example.com") && m.Data.Contains("A test mail of the Mattiverse Cloud", StringComparison.Ordinal));

        // The sign-up is open now, and its confirmation goes through the System mail.
        var signUp = await visitor.PostFormAsync("/account/signup", "/account/signup",
            new() { ["Input.Email"] = "anna@example.com", ["Input.Password"] = "a long and good password", ["Input.ConfirmPassword"] = "a long and good password" });
        Assert.Contains("Check your mail", await signUp.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!smtp.Mails.Any(m => m.To.Contains("anna@example.com")))
        {
            await Task.Delay(50, timeout.Token);
        }

        var confirm = smtp.Mails.Single(m => m.To.Contains("anna@example.com"));
        Assert.True(confirm.OverTls);
        Assert.Matches(ConfirmLink(), Unfold(confirm.Data));
    }

    private static Dictionary<string, string> Form(int port, string password) => new()
    {
        ["Input.Host"] = "127.0.0.1", ["Input.Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture), ["Input.Security"] = "StartTls",
        ["Input.Username"] = User, ["Input.Password"] = password, ["Input.FromAddress"] = "cloud@mattiverse.de", ["Input.FromName"] = "Mattiverse Cloud",
    };

    private static MailServerInput Input(int port, MailSecurity security) =>
        new("127.0.0.1", port, security, User, Secret, false, "cloud@mattiverse.de", "Mattiverse Cloud");

    /// <summary>The service with the accounts on, no pickup folder, and the certificate of the fake server accepted.</summary>
    private static Task<RunningService> StartAsync(params string[] extra) => RunningService.StartWithAsync(
        s => s.AddSingleton(new MailTls((_, _, _, _) => true)),
        ["--Services:Accounts:Required=true", "--Services:PublicUrl=http://127.0.0.1", .. extra]);

    /// <summary>The text of a quoted-printable body without its soft line breaks.</summary>
    private static string Unfold(string data) => data.Replace("=\r\n", "", StringComparison.Ordinal).Replace("=3D", "=", StringComparison.Ordinal);

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [GeneratedRegex(@"http://127\.0\.0\.1/account/confirm\?token=[A-Za-z0-9_-]{40,}")]
    private static partial Regex ConfirmLink();
}
