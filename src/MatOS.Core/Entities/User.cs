namespace MatOS.Core.Entities;

/// <summary>A local application user (Microsoft Entra ID comes later).</summary>
public class User : AuditableEntity
{
    public string Username { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>PBKDF2 hash produced by <c>IPasswordHasher</c> (never the plain password).</summary>
    public string PasswordHash { get; set; } = string.Empty;

    public UserRole Role { get; set; } = UserRole.User;

    public bool IsActive { get; set; } = true;

    /// <summary>Forces a password change on next login (e.g. for a seeded admin).</summary>
    public bool MustChangePassword { get; set; }

    public DateTime? LastLoginAt { get; set; }

    /// <summary>The claim <c>sub</c> of the person in MatIdentity when they sign in through it (the single sign-on); null for a local account only.</summary>
    public string? ExternalSubject { get; set; }

    /// <summary>Preferred theme: system, light or dark (stored in the browser as well, so it applies before login).</summary>
    public string Theme { get; set; } = "system";

    /// <summary>The picture behind the home screen: an id of <c>Wallpapers.All</c>.</summary>
    public string Wallpaper { get; set; } = "orbit";

    /// <summary>How MatOS is drawn for the person: an id of <c>Looks.All</c>. The light and dark theme (<see cref="Theme"/>) is a choice of its own.</summary>
    public string Look { get; set; } = "matos";

    /// <summary>The wallpaper of a look other than MatOS's own (an id of <c>Wallpapers.All</c>), so <see cref="Wallpaper"/> is there again on the way back; null = the one the look comes with.</summary>
    public string? LookWallpaper { get; set; }

    /// <summary>How the person arranged the home screen (the JSON of <c>MatOS.Core.Users.HomeLayout</c>: pages, what is off the screen, sizes of widgets); null = as it comes.</summary>
    public string? HomeLayout { get; set; }

    /// <summary>When the person went through (or skipped) the short tour of the home screen; null = it is shown on their next visit of the home screen.</summary>
    public DateTime? HomeTourSeenAt { get; set; }

    /// <summary>The rules of the notifications of the person (the JSON of <c>MatOS.Core.Notifications.NotificationPreferences</c>: channels, kinds, quiet hours); null = the defaults.</summary>
    public string? NotificationSettings { get; set; }

    public ICollection<UserSession> Sessions { get; set; } = new List<UserSession>();
}
