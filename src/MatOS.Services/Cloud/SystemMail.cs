using System.Net.Security;
using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using MimeKit;

namespace MatOS.Services.Cloud;

/// <summary>The System mail as the sender uses it: the values and the password in clear (in memory only).</summary>
public sealed record MailServer(string Host, int Port, MailSecurity Security, string? Username, string? Password, string FromAddress, string FromName);

/// <summary>What the page of the System mail saves; an empty <see cref="Password"/> keeps the one that is set.</summary>
public sealed record MailServerInput(
    string? Host, int Port, MailSecurity Security, string? Username, string? Password, bool ForgetPassword, string? FromAddress, string? FromName);

/// <summary>
/// How the certificate of the mail server is checked: the system's rules (a valid certificate for the host name) unless the tests put in one of their
/// own (their fake server has a certificate of a test CA).
/// </summary>
public sealed class MailTls(RemoteCertificateValidationCallback? validate = null)
{
    public RemoteCertificateValidationCallback? Validate { get; } = validate;
}

/// <summary>
/// The System mail (docs/SERVICES.md "The System mail"): the one way the service sends mails, through the owner's own mail server, set in the admin area
/// (never in the environment). MailKit speaks to it with STARTTLS, implicit TLS or none, signs in when a user name is set, and every failure is said in
/// plain words and kept for the admin area: nothing fails silently.
/// </summary>
public sealed class SystemMail(IServiceScopeFactory scopes, IDataProtectionProvider protection, MailTls tls, TimeProvider time, ILogger<SystemMail> logger)
{
    public const int TimeoutMilliseconds = 15_000;

    private IDataProtector Protector => protection.CreateProtector("MatOS.Services.SystemMail");

    private MailSetting? _setting;
    private bool _loaded;

    /// <summary>The stored row (without the password), or null while none is set. Loaded once, kept current by every change.</summary>
    public async Task<MailSetting?> GetAsync(CancellationToken ct = default)
    {
        if (!_loaded)
        {
            await using var scope = scopes.CreateAsyncScope();
            _setting = await scope.ServiceProvider.GetRequiredService<ServicesDbContext>().MailSettings.AsNoTracking().OrderBy(m => m.Id).FirstOrDefaultAsync(ct);
            _loaded = true;
        }

        return _setting;
    }

    /// <summary>Whether a System mail is set (a host and a sender).</summary>
    public async Task<bool> IsConfiguredAsync(CancellationToken ct = default) =>
        await GetAsync(ct) is { Host.Length: > 0, FromAddress.Length: > 0 };

    /// <summary>The server with its password in clear, or null while none is set.</summary>
    public async Task<MailServer?> ServerAsync(CancellationToken ct = default)
    {
        if (await GetAsync(ct) is not { Host.Length: > 0, FromAddress.Length: > 0 } s)
        {
            return null;
        }

        string? password = null;
        if (s.ProtectedPassword is { Length: > 0 } stored)
        {
            try
            {
                password = Protector.Unprotect(stored);
            }
            catch (System.Security.Cryptography.CryptographicException)
            {
                // The keys of Data Protection were lost with the volume: the server will refuse the sign-in, and the page says to set the password again.
                logger.LogError("The password of the System mail cannot be read any more; set it again in the admin area");
            }
        }

        return new MailServer(s.Host, s.Port, s.Security, s.Username, password, s.FromAddress, s.FromName);
    }

    /// <summary>
    /// Checks <paramref name="input"/> (connects, secures, signs in; sends nothing) and saves it only when that worked. The words of the failure, or null.
    /// </summary>
    public async Task<string?> SaveAsync(MailServerInput input, CancellationToken ct)
    {
        if (Validate(input) is { } problem)
        {
            return problem;
        }

        var current = await GetAsync(ct);
        var password = input.ForgetPassword ? null
            : !string.IsNullOrEmpty(input.Password) ? input.Password
            : (await ServerAsync(ct))?.Password;
        var server = new MailServer(input.Host!.Trim(), input.Port, input.Security, Clean(input.Username), password, input.FromAddress!.Trim(),
            string.IsNullOrWhiteSpace(input.FromName) ? "Mattiverse Cloud" : input.FromName.Trim());
        if (await CheckAsync(server, ct) is { } failure)
        {
            return failure;
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
        var row = current is null ? null : await db.MailSettings.FirstOrDefaultAsync(m => m.Id == current.Id, ct);
        if (row is null)
        {
            row = new MailSetting();
            db.MailSettings.Add(row);
        }

        row.Host = server.Host;
        row.Port = server.Port;
        row.Security = server.Security;
        row.Username = server.Username;
        row.ProtectedPassword = string.IsNullOrEmpty(password) ? null : Protector.Protect(password);
        row.FromAddress = server.FromAddress;
        row.FromName = server.FromName;
        row.CheckedAt = time.GetUtcNow().UtcDateTime;
        row.LastError = null;
        row.LastErrorAt = null;
        await db.SaveChangesAsync(ct);
        _setting = row;
        _loaded = true;
        return null;
    }

    /// <summary>Removes the System mail: mails can no longer be sent (the sign-up closes).</summary>
    public async Task RemoveAsync(CancellationToken ct)
    {
        // For real, not soft: the protected password must not stay behind.
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ServicesDbContext>().MailSettings.IgnoreQueryFilters().ExecuteDeleteAsync(ct);
        _setting = null;
        _loaded = true;
    }

    /// <summary>Connects, secures and signs in, and sends nothing: the words of what failed, or null.</summary>
    public async Task<string?> CheckAsync(MailServer server, CancellationToken ct)
    {
        try
        {
            using var client = await ConnectAsync(server, ct);
            await client.DisconnectAsync(true, ct);
            return null;
        }
        catch (Exception ex) when (Words(ex, server) is { } words)
        {
            return words;
        }
    }

    /// <summary>
    /// Sends one mail through the System mail (the queue's mails, the test mail). A failure is kept for the admin area and thrown as an
    /// <see cref="InvalidOperationException"/> with plain words.
    /// </summary>
    public async Task SendAsync(CloudMessage message, CancellationToken ct)
    {
        var server = await ServerAsync(ct) ?? throw new InvalidOperationException("No System mail is set up.");
        var mime = Mime(message, server.FromAddress, server.FromName);
        try
        {
            using var client = await ConnectAsync(server, ct);
            await client.SendAsync(mime, ct);
            await client.DisconnectAsync(true, ct);
        }
        catch (Exception ex) when (Words(ex, server) is { } words)
        {
            await RecordAsync(words, ct);
            throw new InvalidOperationException(words, ex);
        }

        await RecordAsync(null, ct);
    }

    /// <summary>The mail as MIME: plain text in UTF-8, quoted-printable (a long link stays one link).</summary>
    public static MimeMessage Mime(CloudMessage message, string fromAddress, string fromName)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress(fromName, fromAddress));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        var body = new TextPart("plain") { Text = message.Text };
        body.ContentTransferEncoding = ContentEncoding.QuotedPrintable;
        mime.Body = body;
        return mime;
    }

    private async Task<SmtpClient> ConnectAsync(MailServer server, CancellationToken ct)
    {
        var client = new SmtpClient { Timeout = TimeoutMilliseconds };
        if (tls.Validate is { } validate)
        {
            client.ServerCertificateValidationCallback = validate;
        }

        try
        {
            var options = server.Security switch
            {
                MailSecurity.Tls => SecureSocketOptions.SslOnConnect,
                MailSecurity.None => SecureSocketOptions.None,
                _ => SecureSocketOptions.StartTls,
            };
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeoutMilliseconds);
            await client.ConnectAsync(server.Host, server.Port, options, timeout.Token);
            if (!string.IsNullOrEmpty(server.Username))
            {
                await client.AuthenticateAsync(server.Username, server.Password ?? "", timeout.Token);
            }

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private async Task RecordAsync(string? error, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ServicesDbContext>();
            if (await db.MailSettings.OrderBy(m => m.Id).FirstOrDefaultAsync(ct) is not { } row)
            {
                return;
            }

            var now = time.GetUtcNow().UtcDateTime;
            if (error is null)
            {
                row.CheckedAt = now;
                row.LastSentAt = now;
                row.LastError = null;
                row.LastErrorAt = null;
            }
            else
            {
                row.LastError = error.Length > 300 ? error[..300] : error;
                row.LastErrorAt = now;
            }

            await db.SaveChangesAsync(ct);
            _setting = row;
        }
        catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException)
        {
            logger.LogWarning(ex, "The state of the System mail could not be saved");
        }
    }

    /// <summary>The words of a failure of the connection, the TLS, the sign-in or the sending; null for anything else (it is thrown on).</summary>
    public static string? Words(Exception ex, MailServer server) => ex switch
    {
        AuthenticationException => "The mail server refused the user name or the password.",
        SslHandshakeException => $"The TLS handshake with {server.Host}:{server.Port} failed. Does the TLS mode fit the port (STARTTLS usually 587, implicit TLS 465)? Is the certificate valid for {server.Host}?",
        NotSupportedException when server.Security == MailSecurity.StartTls => $"{server.Host}:{server.Port} does not offer STARTTLS. Choose implicit TLS for port 465, or another port.",
        SmtpCommandException command when command.ErrorCode == SmtpErrorCode.RecipientNotAccepted => $"The mail server refused the recipient ({command.StatusCode}: {command.Message}).",
        SmtpCommandException command when command.ErrorCode == SmtpErrorCode.SenderNotAccepted => $"The mail server refused the sender {server.FromAddress} ({command.StatusCode}: {command.Message}). May the account send as this address?",
        SmtpCommandException command => $"The mail server refused the mail ({command.StatusCode}: {command.Message}).",
        SmtpProtocolException protocol => $"The mail server answered something that is not SMTP ({protocol.Message}). Does the TLS mode fit the port?",
        SocketException socket => $"{server.Host}:{server.Port} cannot be reached ({socket.SocketErrorCode}).",
        OperationCanceledException or TimeoutException => $"{server.Host}:{server.Port} did not answer within {TimeoutMilliseconds / 1000} seconds.",
        ServiceNotConnectedException or ServiceNotAuthenticatedException => $"The connection to {server.Host}:{server.Port} broke off.",
        IOException io => $"The connection to {server.Host}:{server.Port} broke off ({io.Message}). Does the TLS mode fit the port?",
        _ => null,
    };

    private static string? Validate(MailServerInput input)
    {
        if (string.IsNullOrWhiteSpace(input.Host) || input.Host.Trim().Length > 253 || input.Host.Trim().Any(c => char.IsWhiteSpace(c) || c is '/' or ':'))
        {
            return "Enter the host name of the mail server, such as mail.example.com.";
        }

        if (input.Port is < 1 or > 65535)
        {
            return "The port is a number from 1 to 65535.";
        }

        if (!MailboxAddress.TryParse(input.FromAddress?.Trim() ?? "", out var from) || !from.Address.Contains('@'))
        {
            return "Enter the sender address, such as cloud@mattiverse.de.";
        }

        if (!string.IsNullOrEmpty(input.Password) && string.IsNullOrWhiteSpace(input.Username))
        {
            return "A password needs its user name.";
        }

        return null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
