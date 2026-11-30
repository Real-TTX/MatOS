namespace MatOS.Services.Data;

/// <summary>How the connection to the mail server is secured.</summary>
public enum MailSecurity
{
    /// <summary>Plain first, then STARTTLS (required); the usual submission port 587.</summary>
    StartTls = 0,

    /// <summary>TLS from the first byte (implicit TLS, "SMTPS"); the usual port 465.</summary>
    Tls = 1,

    /// <summary>No encryption at all: only for a server in the same trusted network.</summary>
    None = 2,
}

/// <summary>
/// The System mail of the service (docs/SERVICES.md "The System mail"): the owner's own mail server, set in the admin area. One row. The password is
/// protected with Data Protection (its keys in the volume) and never shown again; the page says only whether one is set.
/// </summary>
public sealed class MailSetting : AuditableEntity
{
    public string Host { get; set; } = "";

    public int Port { get; set; } = 587;

    public MailSecurity Security { get; set; } = MailSecurity.StartTls;

    /// <summary>The user name of the submission account; empty when the server takes mails without a sign-in.</summary>
    public string? Username { get; set; }

    /// <summary>The password, protected; null when none is set.</summary>
    public string? ProtectedPassword { get; set; }

    public string FromAddress { get; set; } = "";

    public string FromName { get; set; } = "Mattiverse Cloud";

    /// <summary>When the connection was last checked and worked (on saving, a test mail, a mail sent).</summary>
    public DateTime? CheckedAt { get; set; }

    /// <summary>The last failure (a check, a test mail, a mail of the service), in plain words; cleared by the next success.</summary>
    public string? LastError { get; set; }

    public DateTime? LastErrorAt { get; set; }

    public DateTime? LastSentAt { get; set; }
}
