using System.Net.Mail;
using System.Text;
using MatOS.Services.Configuration;

namespace MatOS.Services.Cloud;

/// <summary>A mail of the service: plain text, one recipient.</summary>
public sealed record CloudMessage(string To, string Subject, string Text);

/// <summary>How a mail leaves the service (docs/SERVICES.md "The mails"); the tests put in one of their own.</summary>
public interface IMailSender
{
    /// <summary>Whether mails can go out at all (an SMTP host, or a pickup folder): without, the sign-up is closed.</summary>
    bool CanSend { get; }

    Task SendAsync(CloudMessage message, CancellationToken ct);
}

/// <summary>
/// Sends through the SMTP submission account of <see cref="MailOptions"/> (System.Net.Mail, as MatOS's own mail: STARTTLS or none), or writes the mail as
/// an <c>.eml</c> file to the pickup folder. A mail that cannot be sent is logged, never shown: the pages say the same whether an account exists or not.
/// </summary>
public sealed class SmtpMailSender(ServicesOptions options, IHostEnvironment environment, ILogger<SmtpMailSender> logger) : IMailSender
{
    private readonly MailOptions _mail = options.Mail;

    /// <summary>The pickup folder: the configured one, in Development <c>{DataPath}/mail</c> while no SMTP host is set.</summary>
    public string? PickupDirectory => !string.IsNullOrWhiteSpace(_mail.PickupDirectory) ? _mail.PickupDirectory
        : string.IsNullOrWhiteSpace(_mail.Host) && environment.IsDevelopment() ? Path.Combine(options.DataPath, "mail") : null;

    public bool CanSend => !string.IsNullOrWhiteSpace(_mail.Host) || PickupDirectory is not null;

    public async Task SendAsync(CloudMessage message, CancellationToken ct)
    {
        using var mail = new MailMessage
        {
            From = _mail.FromAddress() ?? new MailAddress("cloud@mattiverse.de", "Mattiverse Cloud"),
            Subject = message.Subject,
            Body = message.Text,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8,
            IsBodyHtml = false,
        };
        mail.To.Add(message.To);

        using var client = new SmtpClient();
        if (string.IsNullOrWhiteSpace(_mail.Host))
        {
            if (PickupDirectory is not { } folder)
            {
                logger.LogWarning("No mail could be sent ({Subject}): Services:Mail:Host is not set", message.Subject);
                return;
            }

            Directory.CreateDirectory(folder);
            client.DeliveryMethod = SmtpDeliveryMethod.SpecifiedPickupDirectory;
            client.PickupDirectoryLocation = Path.GetFullPath(folder);
        }
        else
        {
            client.Host = _mail.Host.Trim();
            client.Port = _mail.Port;
            client.EnableSsl = _mail.Security == "starttls";
            client.Timeout = 20_000;
            if (!string.IsNullOrEmpty(_mail.Username))
            {
                client.Credentials = new System.Net.NetworkCredential(_mail.Username, _mail.Password);
            }
        }

        try
        {
            await client.SendMailAsync(mail, ct);
        }
        catch (Exception ex) when (ex is SmtpException or InvalidOperationException or IOException)
        {
            // Never the address in the log: only that a mail of this kind did not go.
            logger.LogError(ex, "A mail could not be sent ({Subject})", message.Subject);
        }
    }
}

/// <summary>The words of the mails (English, as every page of the service).</summary>
public static class CloudMails
{
    private const string Foot = "\n\n-- \nMattiverse Cloud\nThis mail was sent because somebody used this address at the Mattiverse Cloud. If that was not you, ignore it: nothing happens.";

    public static CloudMessage Confirm(string to, string link) => new(to, "Confirm your Mattiverse account",
        $"Welcome to the Mattiverse Cloud.\n\nOpen this link to confirm your e-mail address and finish your account (it works for 24 hours):\n\n{link}{Foot}");

    /// <summary>A sign-up with an address that has an account already: the person hears about it, nobody else learns that the account exists.</summary>
    public static CloudMessage Exists(string to, string signIn, string forgot) => new(to, "Your Mattiverse account",
        $"Somebody tried to create a Mattiverse account with this address, but you have one already.\n\nSign in: {signIn}\nForgot your password? {forgot}{Foot}");

    public static CloudMessage Reset(string to, string link) => new(to, "A new password for your Mattiverse account",
        $"Open this link to choose a new password (it works for one hour). Every session of your account is signed out after.\n\n{link}{Foot}");

    public static CloudMessage Email(string to, string link) => new(to, "Confirm your new e-mail address",
        $"Open this link to make this the address of your Mattiverse account (it works for 24 hours):\n\n{link}{Foot}");

    public static CloudMessage Deleted(string to) => new(to, "Your Mattiverse account was deleted",
        $"Your Mattiverse account and its data were deleted, and its free addresses were given back. MatOS keeps working at home and with your own domain.{Foot}");
}
