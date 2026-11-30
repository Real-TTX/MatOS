using MatOS.Services.Configuration;

namespace MatOS.Services.Cloud;

/// <summary>A mail of the service: plain text, one recipient.</summary>
public sealed record CloudMessage(string To, string Subject, string Text);

/// <summary>How a mail leaves the service (docs/SERVICES.md "The System mail"); the tests put in one of their own.</summary>
public interface IMailSender
{
    /// <summary>Whether mails can go out at all (the System mail, or a pickup folder): without, the sign-up is closed and the admin area warns.</summary>
    Task<bool> CanSendAsync(CancellationToken ct = default);

    Task SendAsync(CloudMessage message, CancellationToken ct);
}

/// <summary>
/// Sends through the System mail the administrator set (<see cref="SystemMail"/>); while none is set, writes the mail as an <c>.eml</c> file to the pickup
/// folder of Development and the browser checks (<see cref="MailOptions.PickupDirectory"/>, in Development <c>{DataPath}/mail</c>). A failure is thrown with
/// plain words and kept for the admin area (the queue logs it without the address).
/// </summary>
public sealed class SystemMailSender(SystemMail mail, ServicesOptions options, IHostEnvironment environment) : IMailSender
{
    /// <summary>The pickup folder: the configured one, in Development <c>{DataPath}/mail</c>.</summary>
    public string? PickupDirectory => !string.IsNullOrWhiteSpace(options.Mail.PickupDirectory) ? options.Mail.PickupDirectory
        : environment.IsDevelopment() ? Path.Combine(options.DataPath, "mail") : null;

    public async Task<bool> CanSendAsync(CancellationToken ct = default) => await mail.IsConfiguredAsync(ct) || PickupDirectory is not null;

    public async Task SendAsync(CloudMessage message, CancellationToken ct)
    {
        if (await mail.IsConfiguredAsync(ct))
        {
            await mail.SendAsync(message, ct);
            return;
        }

        if (PickupDirectory is not { } folder)
        {
            throw new InvalidOperationException("No System mail is set up: the mail was not sent.");
        }

        Directory.CreateDirectory(folder);
        var mime = SystemMail.Mime(message, "cloud@mattiverse.de", "Mattiverse Cloud");
        await mime.WriteToAsync(Path.Combine(folder, $"{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}.eml"), ct);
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
