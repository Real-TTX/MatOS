namespace MatOS.Services.Data;

/// <summary>
/// A Mattiverse account (docs/SERVICES.md "Mattiverse accounts"): a person who signed up at the cloud. The e-mail address is the user name. It holds
/// free addresses (<see cref="Instance.AccountId"/>) and links MatOS installations (<see cref="Installation"/>). Kept apart from <see cref="User"/>, the
/// administrators of <c>/admin</c>: another cookie, another path, never the same row.
/// </summary>
public sealed class Account : AuditableEntity
{
    /// <summary>Lower case; unique among the rows that are not deleted. A deleted account keeps no address (<c>deleted-{Id}</c>).</summary>
    public string Email { get; set; } = "";

    /// <summary>PBKDF2 as MatOS's hasher writes it, never the password; empty for a deleted account.</summary>
    public string PasswordHash { get; set; } = "";

    /// <summary>When the person opened the link of the confirmation mail; until then nothing of the cloud can be used.</summary>
    public DateTime? ConfirmedAt { get; set; }

    /// <summary>system, light or dark: the theme button of the portal posts it.</summary>
    public string Theme { get; set; } = "system";

    /// <summary>Free addresses this account may hold; null is <see cref="Configuration.AccountOptions.AddressesPerAccount"/>.</summary>
    public int? AddressLimit { get; set; }

    /// <summary>An administrator blocked the account: no sign-in, no link, its installations' keys and its addresses are refused.</summary>
    public bool Blocked { get; set; }

    public string? BlockedReason { get; set; }

    public DateTime? BlockedAt { get; set; }

    public DateTime? LastSignIn { get; set; }

    /// <summary>The secret of the second step (TOTP, RFC 6238), protected with Data Protection; null while it is off.</summary>
    public string? TotpSecret { get; set; }

    /// <summary>The time step of the last code that signed in: the same code is not taken twice.</summary>
    public long? TotpLastStep { get; set; }

    /// <summary>The recovery codes of the second step: SHA-256 hashes, comma-separated; a used one is taken out.</summary>
    public string? RecoveryCodes { get; set; }

    public List<AccountSession> Sessions { get; set; } = [];

    public List<Installation> Installations { get; set; } = [];

    /// <summary>Whether the second step is on.</summary>
    public bool HasSecondStep => !string.IsNullOrEmpty(TotpSecret);
}

/// <summary>A browser signed in to the portal. The cookie carries a token; only its SHA-256 is kept here.</summary>
public sealed class AccountSession : AuditableEntity
{
    /// <summary>SHA-256 (hex) of the token in the cookie.</summary>
    public string TokenHash { get; set; } = "";

    public long AccountId { get; set; }

    public Account? Account { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime LastSeenAt { get; set; }

    public string? UserAgent { get; set; }

    /// <summary>The network of the sign-in, not the address (an IPv4 /24, an IPv6 /48): enough for a person to recognise it.</summary>
    public string? Network { get; set; }
}

/// <summary>What an <see cref="AccountToken"/> is for.</summary>
public enum AccountTokenPurpose
{
    /// <summary>The link of the confirmation mail after the sign-up.</summary>
    Confirm = 1,

    /// <summary>The link of "Forgot your password?".</summary>
    Reset = 2,

    /// <summary>The link that confirms a new e-mail address (<see cref="AccountToken.Value"/>).</summary>
    Email = 3,

    /// <summary>The link an administrator passes on: it sets the password and confirms the account.</summary>
    Invite = 4,
}

/// <summary>A link of a mail: used once, for a short while; only its SHA-256 is kept.</summary>
public sealed class AccountToken : AuditableEntity
{
    public long AccountId { get; set; }

    public AccountTokenPurpose Purpose { get; set; }

    public string TokenHash { get; set; } = "";

    public DateTime ExpiresAt { get; set; }

    public DateTime? UsedAt { get; set; }

    /// <summary>The new e-mail address of <see cref="AccountTokenPurpose.Email"/>.</summary>
    public string? Value { get; set; }
}

/// <summary>
/// A MatOS installation linked to an account (docs/SERVICES.md "Linking a MatOS"): its own key (<c>mvi_</c>, only the SHA-256 kept), the account's
/// addresses that are assigned to it (<see cref="Instance.InstallationId"/>), and what the portal shows of it.
/// </summary>
public sealed class Installation : AuditableEntity
{
    public long AccountId { get; set; }

    public Account? Account { get; set; }

    /// <summary>The person's name for it ("Home server"); MatOS proposes one at the link.</summary>
    public string Label { get; set; } = "";

    public string KeyHash { get; set; } = "";

    /// <summary>The MatOS version it named last (its <c>User-Agent</c>).</summary>
    public string? Version { get; set; }

    /// <summary>When it last called the service with its key (written at most every few minutes).</summary>
    public DateTime? LastSeen { get; set; }

    /// <summary>The last port check it asked for with its key (the JSON of <c>POST /api/v1/ports/check</c>).</summary>
    public string? LastPortCheck { get; set; }
}

/// <summary>The state of a <see cref="DeviceLink"/>.</summary>
public enum DeviceLinkState
{
    Pending = 0,
    Approved = 1,
    Denied = 2,

    /// <summary>MatOS fetched its key: the link cannot be used again.</summary>
    Done = 3,
}

/// <summary>
/// A link of a MatOS that waits for its person (the device flow of RFC 8628): MatOS holds the device code, the person types or opens the user code at
/// <c>/link</c>, signs in and approves. Both codes are kept as SHA-256 only, and the row is removed a day after it ran out.
/// </summary>
public sealed class DeviceLink : AuditableEntity
{
    public string DeviceCodeHash { get; set; } = "";

    public string UserCodeHash { get; set; } = "";

    /// <summary>The name MatOS proposed for itself.</summary>
    public string Label { get; set; } = "";

    public string? Version { get; set; }

    /// <summary>The network MatOS asked from (an IPv4 /24, an IPv6 /48): the approval page shows it, so a person sees whether it is their own.</summary>
    public string? Network { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DeviceLinkState State { get; set; }

    public long? AccountId { get; set; }

    public long? InstallationId { get; set; }

    /// <summary>The last poll of MatOS (a faster one is <c>slow-down</c>).</summary>
    public DateTime? PolledAt { get; set; }
}
