using System.Globalization;
using System.Net;
using System.Net.Mail;
using System.Text.Json;
using MatOS.Core.Apps;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Docker;
using MatOS.Core.Entities;
using MatOS.Core.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Notifications;

/// <summary>What a mail of MatOS came to: handed to MatSMTP (it delivers it), or why not.</summary>
public sealed record MailOutcome(bool Ok, string Message);

/// <summary>
/// MatOS's own mail (docs/ARCHITECTURE.md "MatSMTP, the mail relay"): MatOS consumes <c>mail.smtp</c> like every app. MatSMTP gives it a relay user through the same
/// binding (<c>PUT /api/bindings/mail.smtp/matos</c>, <c>managedBy: matos</c>, sender <c>matos@&lt;domain&gt;</c>), whose values MatOS keeps protected in
/// <c>system.json</c>; the mail is handed to MatSMTP on the shared network and MatSMTP delivers it through its account. MatSMTP is the only way MatOS sends mail.
/// </summary>
public sealed class MatOSMail
{
    /// <summary>The consumer id of MatOS at MatSMTP, and the part of its sender before the <c>@</c>.</summary>
    public const string Consumer = "matos";

    public const string SecretKey = "mail.smtp";

    private readonly MatOSDbContext _db;
    private readonly PlatformClient _platform;
    private readonly AppAddresses _addresses;
    private readonly SystemConfigService _config;
    private readonly DockerService _docker;
    private readonly ILogger<MatOSMail> _logger;

    public MatOSMail(MatOSDbContext db, PlatformClient platform, AppAddresses addresses, SystemConfigService config, DockerService docker, ILogger<MatOSMail> logger)
    {
        _logger = logger;
        _db = db;
        _platform = platform;
        _addresses = addresses;
        _config = config;
        _docker = docker;
    }

    /// <summary>Whether MatSMTP is installed (mail can go out once its account is set).</summary>
    public async Task<bool> AvailableAsync(CancellationToken ct) => await ProviderAsync(ct) is not null;

    /// <summary>
    /// The relay user of MatOS at MatSMTP: asked again (and kept) after MatSMTP's install and before a mail when none is kept; <paramref name="renew"/> asks for a new
    /// password. False when MatSMTP is not there or refused.
    /// </summary>
    public async Task<bool> ConnectAsync(Action<string> log, bool renew, CancellationToken ct)
    {
        var provider = await ProviderAsync(ct);
        if (provider is null)
        {
            return false;
        }

        var stored = renew ? new Dictionary<string, string>() : await StoredAsync(ct);
        var answer = await _platform.BindAsync(provider, Capabilities.MailSmtp, Consumer, await BodyAsync(provider, renew, ct), ct);
        var variables = answer.Ok ? BindingBroker.Merge(answer.Variables, stored) : null;
        if (answer.Ok && variables is null)
        {
            answer = await _platform.BindAsync(provider, Capabilities.MailSmtp, Consumer, await BodyAsync(provider, true, ct), ct);
            variables = answer.Ok ? BindingBroker.Merge(answer.Variables, new Dictionary<string, string>()) : null;
        }

        if (!answer.Ok || variables is null)
        {
            log($"Warning: MatSMTP did not give MatOS its relay user: {answer.Error ?? "a secret is missing"}.");
            return false;
        }

        await _config.SetSecretAsync(SecretKey, JsonSerializer.Serialize(variables), ct);
        log($"MatOS sends its notifications through MatSMTP{(Settings.Of(variables)?.From is { Length: > 0 } from ? $" as {from}" : string.Empty)}.");
        return true;
    }

    /// <summary>Hands one mail to MatSMTP. A refused sign-in (the password was renewed in MatSMTP) asks for a new relay user once.</summary>
    public async Task<MailOutcome> SendAsync(string to, string subject, string text, CancellationToken ct)
    {
        if (!AccountLike(to))
        {
            return new MailOutcome(false, "There is no e-mail address to write to.");
        }

        if (await ProviderAsync(ct) is null)
        {
            return new MailOutcome(false, "MatSMTP is not installed: MatOS sends its mail only through MatSMTP.");
        }

        if (Settings.Of(await StoredAsync(ct)) is null && !await ConnectAsync(_ => { }, renew: false, ct))
        {
            return new MailOutcome(false, "MatSMTP did not give MatOS its relay user. Look at MatSMTP, then try again.");
        }

        var first = await TrySendAsync(to, subject, text, ct);
        if (first.Ok || !first.SignIn)
        {
            return first.Outcome;
        }

        return await ConnectAsync(_ => { }, renew: true, ct) ? (await TrySendAsync(to, subject, text, ct)).Outcome : first.Outcome;
    }

    /// <summary>The kept values of the binding (variable name → value); empty when there are none.</summary>
    private async Task<Dictionary<string, string>> StoredAsync(CancellationToken ct)
    {
        try
        {
            return await _config.GetSecretAsync(SecretKey, ct) is { } json
                ? JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new Dictionary<string, string>()
                : new Dictionary<string, string>();
        }
        catch (JsonException ex)
        {
            _logger.LogWarning(ex, "The kept relay user of MatOS at MatSMTP could not be read: it is asked for again");
            return new Dictionary<string, string>();
        }
    }

    private async Task<(bool Ok, bool SignIn, MailOutcome Outcome)> TrySendAsync(string to, string subject, string text, CancellationToken ct)
    {
        if (Settings.Of(await StoredAsync(ct)) is not { } smtp)
        {
            return (false, false, new MailOutcome(false, "MatOS has no relay user at MatSMTP yet."));
        }

        if (smtp.Tls == "tls")
        {
            return (false, false, new MailOutcome(false, "MatSMTP takes mail inside Docker only with TLS from the start, which MatOS cannot speak yet; set it to STARTTLS or none."));
        }

        try
        {
            using var message = new MailMessage(smtp.From, to.Trim(), subject, text) { BodyEncoding = System.Text.Encoding.UTF8, SubjectEncoding = System.Text.Encoding.UTF8 };
            using var client = new SmtpClient(smtp.Host, smtp.Port)
            {
                EnableSsl = smtp.Tls == "starttls",
                Credentials = new NetworkCredential(smtp.Username, smtp.Password),
                DeliveryMethod = SmtpDeliveryMethod.Network,
                Timeout = 15000,
            };
            await client.SendMailAsync(message, ct);
            return (true, false, new MailOutcome(true, $"MatSMTP accepted the mail to {to.Trim()}."));
        }
        catch (SmtpException ex)
        {
            var signIn = ex.StatusCode is SmtpStatusCode.ClientNotPermitted or (SmtpStatusCode)535 or (SmtpStatusCode)530;
            _logger.LogWarning(ex, "MatSMTP did not take a mail of MatOS ({Status}, sign-in refused: {SignIn})", ex.StatusCode, signIn);
            return (false, signIn, new MailOutcome(false, "MatSMTP did not take the mail: " + ex.Message));
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or IOException)
        {
            _logger.LogWarning(ex, "MatSMTP could not be reached to send a mail of MatOS");
            return (false, false, new MailOutcome(false, "MatSMTP could not be reached: " + ex.Message));
        }
    }

    /// <summary>Whether <paramref name="address"/> looks like an e-mail address.</summary>
    public static bool AccountLike(string? address)
        => !string.IsNullOrWhiteSpace(address) && MailAddress.TryCreate(address.Trim(), out var parsed) && parsed.Address.Contains('@', StringComparison.Ordinal)
           && !address.Contains('\n', StringComparison.Ordinal) && !address.Contains('\r', StringComparison.Ordinal);

    private Task<InstalledApp?> ProviderAsync(CancellationToken ct)
        => _db.InstalledApps.AsNoTracking().FirstOrDefaultAsync(a => a.CatalogId == MatSmtpClient.CatalogIdValue && a.Lifecycle == AppLifecycle.Installed, ct);

    private async Task<object> BodyAsync(InstalledApp provider, bool renew, CancellationToken ct)
    {
        var self = await _docker.GetSelfContainerNameAsync(ct);
        return new
        {
            version = 1,
            managedBy = Owner.Name,
            consumer = new
            {
                id = Consumer,
                name = "MatOS",
                internalUrl = string.IsNullOrEmpty(self) ? null : $"http://{self}:{ProxyPublisher.SelfPort()}",
            },
            provider = new { id = provider.Slug, name = provider.Name, url = await _addresses.PublicUrlAsync(provider, ct), internalUrl = _addresses.InternalUrl(provider) },
            @params = new Dictionary<string, string> { ["sender"] = Consumer },
            renew,
        };
    }

    /// <summary>The values of the binding as MatOS uses them: the variable names of the contract (<c>MATSMTP_HOST</c>) or the plain keys (<c>host</c>).</summary>
    public sealed record Settings(string Host, int Port, string Username, string Password, string From, string Tls)
    {
        public static Settings? Of(IReadOnlyDictionary<string, string> values)
        {
            string? Get(string variable, string key) => values.TryGetValue(variable, out var v) && v.Length > 0 ? v : values.TryGetValue(key, out var w) && w.Length > 0 ? w : null;
            var host = Get(ManagedVariables.MailHost, "host");
            var user = Get(ManagedVariables.MailUsername, "username");
            var password = Get(ManagedVariables.MailPassword, "password");
            var from = Get(ManagedVariables.MailFrom, "from");
            if (host is null || user is null || password is null || from is null)
            {
                return null;
            }

            var port = int.TryParse(Get(ManagedVariables.MailPort, "port"), NumberStyles.None, CultureInfo.InvariantCulture, out var p) && p is > 0 and <= 65535 ? p : MatSmtpClient.DefaultSmtpPort;
            var tls = Get(ManagedVariables.MailTls, "tls")?.Trim().ToLowerInvariant() is ("starttls" or "tls") and var t ? t : "none";
            return new Settings(host, port, user, password, from.Split(',', ';')[0].Trim(), tls);
        }
    }
}
