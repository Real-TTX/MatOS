using System.Security.Claims;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Data;

/// <summary>
/// The service's database (<c>/data/services.db</c>): the installations, the registration log, and the accounts and the audit of the admin area.
/// </summary>
/// <param name="http">Who changes a row of the admin area (its audit columns); absent outside a request (the jobs, the design-time factory).</param>
public sealed class ServicesDbContext(DbContextOptions<ServicesDbContext> options, IHttpContextAccessor? http = null) : DbContext(options)
{
    public DbSet<Instance> Instances => Set<Instance>();

    public DbSet<Registration> Registrations => Set<Registration>();

    public DbSet<CustomDomain> Domains => Set<CustomDomain>();

    public DbSet<User> Users => Set<User>();

    public DbSet<UserSession> UserSessions => Set<UserSession>();

    public DbSet<AdminAction> AdminActions => Set<AdminAction>();

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<AccountSession> AccountSessions => Set<AccountSession>();

    public DbSet<AccountToken> AccountTokens => Set<AccountToken>();

    public DbSet<Installation> Installations => Set<Installation>();

    public DbSet<DeviceLink> DeviceLinks => Set<DeviceLink>();

    public DbSet<SignUp> SignUps => Set<SignUp>();

    public DbSet<MailSetting> MailSettings => Set<MailSetting>();

    public DbSet<UsageHour> UsageHours => Set<UsageHour>();

    public DbSet<UsageDay> UsageDays => Set<UsageDay>();

    public DbSet<DnsHour> DnsHours => Set<DnsHour>();

    public DbSet<DnsDay> DnsDays => Set<DnsDay>();

    public DbSet<ApiDay> ApiDays => Set<ApiDay>();

    public DbSet<TunnelSessionEntry> TunnelSessions => Set<TunnelSessionEntry>();

    /// <summary>
    /// Every time is UTC, but SQLite stores text without a kind and EF Core reads it back as <see cref="DateTimeKind.Unspecified"/>, which
    /// JSON then writes without an offset (a client reads it as its local time). The converter marks what is read as UTC.
    /// </summary>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Instance>(e =>
        {
            e.ToTable("Instance");
            e.Property(i => i.Name).HasMaxLength(32).IsRequired();
            e.HasIndex(i => i.Name).IsUnique();
            e.Property(i => i.KeyHash).HasMaxLength(64).IsRequired();
            e.HasIndex(i => i.KeyHash).IsUnique();
            // Stored as text, so the database stays readable with sqlite3 alone.
            e.Property(i => i.Mode).HasConversion<string>().HasMaxLength(16);
            e.Property(i => i.PublicIpv4).HasMaxLength(15);
            e.Property(i => i.PublicIpv6).HasMaxLength(45);
            e.Property(i => i.Version).HasMaxLength(64);
            e.Property(i => i.AcmeUser).HasMaxLength(36);
            e.HasIndex(i => i.AcmeUser).IsUnique();
            e.Property(i => i.AcmeKeyHash).HasMaxLength(64);
            e.Property(i => i.AcmeForKeyHash).HasMaxLength(64);
            e.Property(i => i.CreatedFromIp).HasMaxLength(45);
            e.Property(i => i.LastPortCheck).HasMaxLength(2000);
            e.Property(i => i.BlockedReason).HasMaxLength(300);
            e.HasMany(i => i.Domains).WithOne(d => d.Instance).HasForeignKey(d => d.InstanceId).OnDelete(DeleteBehavior.Cascade);
            // Plain keys, no foreign keys: an account is soft deleted, and the names are given back before (CloudAccounts.DeleteAsync).
            e.HasIndex(i => i.AccountId);
            e.HasIndex(i => i.InstallationId);
        });

        // The Mattiverse accounts (docs/SERVICES.md "Mattiverse accounts").
        modelBuilder.Entity<Account>(e =>
        {
            e.ToTable("Account");
            e.Property(a => a.Email).HasMaxLength(256).IsRequired();
            e.HasIndex(a => a.Email).IsUnique().HasFilter("\"UpdateState\" <> 0");
            e.Property(a => a.PasswordHash).HasMaxLength(256).IsRequired();
            e.Property(a => a.Theme).HasMaxLength(16);
            e.Property(a => a.BlockedReason).HasMaxLength(300);
            e.Property(a => a.TotpSecret).HasMaxLength(512);
            e.Property(a => a.RecoveryCodes).HasMaxLength(1024);
            e.Ignore(a => a.HasSecondStep);
            e.HasQueryFilter(a => a.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<AccountSession>(e =>
        {
            e.ToTable("AccountSession");
            e.Property(s => s.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(s => s.TokenHash).IsUnique();
            e.Property(s => s.UserAgent).HasMaxLength(512);
            e.Property(s => s.Network).HasMaxLength(64);
            e.HasOne(s => s.Account).WithMany(a => a.Sessions).HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(s => s.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<AccountToken>(e =>
        {
            e.ToTable("AccountToken");
            e.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.Property(t => t.Purpose).HasConversion<string>().HasMaxLength(16);
            e.Property(t => t.Value).HasMaxLength(256);
            e.HasIndex(t => new { t.AccountId, t.Purpose });
            e.HasQueryFilter(t => t.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<Installation>(e =>
        {
            e.ToTable("Installation");
            e.Property(i => i.Label).HasMaxLength(64).IsRequired();
            e.Property(i => i.KeyHash).HasMaxLength(64).IsRequired();
            e.HasIndex(i => i.KeyHash).IsUnique();
            e.Property(i => i.Version).HasMaxLength(64);
            e.Property(i => i.LastPortCheck).HasMaxLength(2000);
            e.HasOne(i => i.Account).WithMany(a => a.Installations).HasForeignKey(i => i.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(i => i.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<DeviceLink>(e =>
        {
            e.ToTable("DeviceLink");
            e.Property(d => d.DeviceCodeHash).HasMaxLength(64).IsRequired();
            e.HasIndex(d => d.DeviceCodeHash).IsUnique();
            e.Property(d => d.UserCodeHash).HasMaxLength(64).IsRequired();
            e.HasIndex(d => d.UserCodeHash);
            e.Property(d => d.Label).HasMaxLength(64).IsRequired();
            e.Property(d => d.Version).HasMaxLength(64);
            e.Property(d => d.Network).HasMaxLength(64);
            e.Property(d => d.State).HasConversion<string>().HasMaxLength(16);
            e.HasIndex(d => d.ExpiresAt);
            e.HasQueryFilter(d => d.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<MailSetting>(e =>
        {
            e.ToTable("MailSetting");
            e.Property(m => m.Host).HasMaxLength(253).IsRequired();
            e.Property(m => m.Security).HasConversion<string>().HasMaxLength(16);
            e.Property(m => m.Username).HasMaxLength(256);
            e.Property(m => m.ProtectedPassword).HasMaxLength(2048);
            e.Property(m => m.FromAddress).HasMaxLength(256).IsRequired();
            e.Property(m => m.FromName).HasMaxLength(128).IsRequired();
            e.Property(m => m.LastError).HasMaxLength(300);
            e.HasQueryFilter(m => m.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<SignUp>(e =>
        {
            e.ToTable("SignUp");
            e.Property(r => r.Ip).HasMaxLength(64).IsRequired();
            e.HasIndex(r => new { r.Ip, r.CreateDate });
        });

        modelBuilder.Entity<CustomDomain>(e =>
        {
            e.ToTable("CustomDomain");
            e.Property(d => d.Domain).HasMaxLength(253).IsRequired();
            e.HasIndex(d => d.Domain).IsUnique();
            e.Property(d => d.Status).HasConversion<string>().HasMaxLength(16);
            e.Property(d => d.Detail).HasMaxLength(300);
        });

        modelBuilder.Entity<Registration>(e =>
        {
            e.ToTable("Registration");
            e.Property(r => r.Ip).HasMaxLength(45).IsRequired();
            e.HasIndex(r => new { r.Ip, r.CreateDate });
        });

        modelBuilder.Entity<User>(e =>
        {
            e.ToTable("User");
            e.Property(u => u.Email).HasMaxLength(256).IsRequired();
            e.HasIndex(u => u.Email).IsUnique().HasFilter("\"UpdateState\" <> 0");
            e.Property(u => u.Name).HasMaxLength(256).IsRequired();
            e.Property(u => u.PasswordHash).HasMaxLength(256).IsRequired();
            e.Property(u => u.Role).HasConversion<string>().HasMaxLength(16);
            e.Property(u => u.Theme).HasMaxLength(16);
            e.HasQueryFilter(u => u.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<UserSession>(e =>
        {
            e.ToTable("UserSession");
            e.Property(s => s.Token).HasMaxLength(64).IsRequired();
            e.HasIndex(s => s.Token).IsUnique();
            e.Property(s => s.UserAgent).HasMaxLength(512);
            e.Property(s => s.IpAddress).HasMaxLength(64);
            e.HasOne(s => s.User).WithMany(u => u.Sessions).HasForeignKey(s => s.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(s => s.UpdateState != UpdateState.Deleted);
        });

        modelBuilder.Entity<AdminAction>(e =>
        {
            e.ToTable("AdminAction");
            e.Property(a => a.UserEmail).HasMaxLength(256).IsRequired();
            e.Property(a => a.Action).HasMaxLength(32).IsRequired();
            e.Property(a => a.InstanceName).HasMaxLength(32).IsRequired();
            e.Property(a => a.Detail).HasMaxLength(300);
            e.HasIndex(a => new { a.InstanceName, a.CreateDate });
            e.HasIndex(a => a.AccountId);
            e.HasQueryFilter(a => a.UpdateState != UpdateState.Deleted);
        });

        // The statistics (docs/SERVICES.md "The statistics"). Their rows are never soft deleted: the retention removes them for real, so the
        // promise of how long they are kept holds.
        modelBuilder.Entity<UsageHour>(e =>
        {
            e.ToTable("UsageHour");
            UsageColumns(e);
            e.HasIndex(u => new { u.Hour, u.InstanceName, u.Host, u.Way }).IsUnique();
            e.HasIndex(u => new { u.InstanceName, u.Hour });
        });

        modelBuilder.Entity<UsageDay>(e =>
        {
            e.ToTable("UsageDay");
            UsageColumns(e);
            e.HasIndex(u => new { u.Day, u.InstanceName, u.Host, u.Way }).IsUnique();
            e.HasIndex(u => new { u.InstanceName, u.Day });
        });

        modelBuilder.Entity<DnsHour>(e =>
        {
            e.ToTable("DnsHour");
            e.Property(d => d.Name).HasMaxLength(32).IsRequired();
            e.HasIndex(d => new { d.Hour, d.Name }).IsUnique();
            e.HasIndex(d => new { d.Name, d.Hour });
        });

        modelBuilder.Entity<DnsDay>(e =>
        {
            e.ToTable("DnsDay");
            e.Property(d => d.Name).HasMaxLength(32).IsRequired();
            e.HasIndex(d => new { d.Day, d.Name }).IsUnique();
            e.HasIndex(d => new { d.Name, d.Day });
        });

        modelBuilder.Entity<ApiDay>(e =>
        {
            e.ToTable("ApiDay");
            e.HasIndex(a => a.Day).IsUnique();
        });

        modelBuilder.Entity<TunnelSessionEntry>(e =>
        {
            e.ToTable("TunnelSession");
            e.Property(t => t.InstanceName).HasMaxLength(32).IsRequired();
            e.Property(t => t.Reason).HasConversion<string>().HasMaxLength(16);
            e.Property(t => t.RemoteAddress).HasMaxLength(45);
            e.Property(t => t.Version).HasMaxLength(64);
            e.HasIndex(t => new { t.InstanceName, t.ConnectedAt });
            e.HasIndex(t => t.DisconnectedAt);
        });
    }

    private static void UsageColumns<T>(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<T> e)
        where T : UsageCounts
    {
        e.Property(u => u.InstanceName).HasMaxLength(32).IsRequired();
        e.Property(u => u.Host).HasMaxLength(253).IsRequired();
        e.Property(u => u.Way).HasMaxLength(8).IsRequired();
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ApplyAudit();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ApplyAudit();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// <summary>Fills the audit columns of the new tables and turns a delete of their rows into a soft delete (as in MatOS's database).</summary>
    private void ApplyAudit()
    {
        var now = DateTime.UtcNow;
        long? userId = long.TryParse(http?.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;
        foreach (var entry in ChangeTracker.Entries<AuditableEntity>())
        {
            switch (entry.State)
            {
                case EntityState.Added:
                    entry.Entity.CreateDate = now;
                    entry.Entity.CreateUserId = userId;
                    entry.Entity.UpdateDate = now;
                    entry.Entity.UpdateUserId = userId;
                    entry.Entity.UpdateState = UpdateState.Created;
                    break;
                case EntityState.Modified:
                    entry.Entity.UpdateDate = now;
                    entry.Entity.UpdateUserId = userId;
                    if (entry.Entity.UpdateState != UpdateState.Deleted)
                    {
                        entry.Entity.UpdateState = UpdateState.Updated;
                    }

                    break;
                case EntityState.Deleted:
                    entry.State = EntityState.Modified;
                    entry.Entity.UpdateDate = now;
                    entry.Entity.UpdateUserId = userId;
                    entry.Entity.UpdateState = UpdateState.Deleted;
                    break;
            }
        }
    }
}

/// <summary>Stores a time as it is and reads it back as UTC (see <see cref="ServicesDbContext"/>).</summary>
internal sealed class UtcConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
    value => value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value,
    value => DateTime.SpecifyKind(value, DateTimeKind.Utc));
