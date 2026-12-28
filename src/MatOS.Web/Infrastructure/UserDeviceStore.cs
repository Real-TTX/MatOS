using System.Globalization;
using System.Security.Claims;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Logging;
using MatPlatform;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Infrastructure;

/// <summary>
/// Ends all devices of a person (docs/ARCHITECTURE.md "The interface for apps"): a new password, an account that is switched off, "sign out everywhere" at
/// MatIdentity. A device that was allowed a moment ago and has not fetched its key yet gets none (<see cref="MatDeviceRequests.Forget"/>, before the rows go).
/// </summary>
public sealed class DeviceRevocation(MatOSDbContext db, MatDeviceRequests requests)
{
    public async Task EndAllAsync(long userId, CancellationToken ct = default)
    {
        requests.Forget(userId.ToString(CultureInfo.InvariantCulture));
        var devices = await db.UserDevices.Where(d => d.UserId == userId).ToListAsync(ct);
        if (devices.Count > 0)
        {
            db.UserDevices.RemoveRange(devices); // soft delete
            await db.SaveChangesAsync(ct);
        }
    }

    /// <summary>The devices of the person MatIdentity knows as <paramref name="subject"/>; nobody linked to it: nothing.</summary>
    public async Task EndAllAsync(string subject, CancellationToken ct = default)
    {
        foreach (var id in await db.Users.Where(u => u.ExternalSubject == subject).Select(u => u.Id).ToListAsync(ct))
        {
            await EndAllAsync(id, ct);
        }
    }
}

/// <summary>What the shared sign-in of devices (MatPlatform/MatDeviceSignIn.cs) keeps in MatOS: the table <see cref="UserDevice"/>, and who a device acts as.</summary>
public sealed class UserDeviceStore(MatOSDbContext db, AuditLog audit) : IMatDeviceStore
{
    /// <summary>The person with the role they have now. One who is switched off, or has to change their password first, has no device that works.</summary>
    public async Task<MatDeviceAccount?> AccountAsync(string userId, CancellationToken ct)
    {
        if (!TryId(userId, out var id) || await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, ct) is not { } user
            || !user.IsActive || user.Role == UserRole.Anonymous || user.MustChangePassword)
        {
            return null;
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role.ToString()),
            new(AuthConstants.DisplayNameClaim, user.DisplayName),
        };
        return new MatDeviceAccount(userId, user.DisplayName, user.Username.Contains('@', StringComparison.Ordinal) ? user.Username : null,
            new ClaimsPrincipal(new ClaimsIdentity(claims, MatDeviceSignIn.Scheme)));
    }

    public async Task AddAsync(MatDevice device, string keyHash, CancellationToken ct)
    {
        if (!TryId(device.UserId, out var userId))
        {
            throw new ArgumentException("Unknown user.", nameof(device));
        }

        db.UserDevices.Add(new UserDevice
        {
            UserId = userId,
            KeyHash = keyHash,
            Client = device.Client,
            DeviceName = device.DeviceName,
            LastUsedAt = device.LastUsed?.UtcDateTime,
            LastUsedFrom = device.LastAddress,
        });
        await db.SaveChangesAsync(ct);
        audit.Record("device.connect", device.DeviceName, device.Client, AuditOutcome.Succeeded, null, await ActorAsync(userId, device.LastAddress, ct));
    }

    public async Task<MatDevice?> FindAsync(string keyHash, CancellationToken ct)
        => await db.UserDevices.AsNoTracking().FirstOrDefaultAsync(d => d.KeyHash == keyHash, ct) is { } device ? ToDevice(device) : null;

    public async Task<IReadOnlyList<MatDevice>> ListAsync(string userId, CancellationToken ct)
        => !TryId(userId, out var id) ? [] : [.. (await db.UserDevices.AsNoTracking().Where(d => d.UserId == id).OrderByDescending(d => d.Id).ToListAsync(ct)).Select(ToDevice)];

    public async Task<bool> RemoveAsync(string userId, string id, CancellationToken ct)
    {
        if (!TryId(userId, out var owner) || !TryId(id, out var deviceId)
            || await db.UserDevices.FirstOrDefaultAsync(d => d.Id == deviceId && d.UserId == owner, ct) is not { } device)
        {
            return false;
        }

        db.UserDevices.Remove(device); // soft delete
        await db.SaveChangesAsync(ct);
        audit.Record("device.disconnect", device.DeviceName, device.Client, AuditOutcome.Succeeded);
        return true;
    }

    /// <summary>Only these two columns: that a device was used is no change by a person.</summary>
    public async Task TouchAsync(string id, DateTimeOffset now, string? address, CancellationToken ct)
    {
        if (TryId(id, out var deviceId))
        {
            DateTime? used = now.UtcDateTime;
            await db.UserDevices.Where(d => d.Id == deviceId)
                .ExecuteUpdateAsync(set => set.SetProperty(d => d.LastUsedAt, used).SetProperty(d => d.LastUsedFrom, address), ct);
        }
    }

    /// <summary>The key is fetched by a request nobody is signed in to: the entry of the audit log names the person the device belongs to.</summary>
    private async Task<AuditActor> ActorAsync(long userId, string? address, CancellationToken ct)
        => new(await db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Username).FirstOrDefaultAsync(ct) ?? "unknown", userId, address, AuditVia.Api, null);

    private static MatDevice ToDevice(UserDevice d) => new(
        d.Id.ToString(CultureInfo.InvariantCulture), d.UserId.ToString(CultureInfo.InvariantCulture), d.Client, d.DeviceName, Utc(d.CreateDate), d.LastUsedAt is { } used ? Utc(used) : null, d.LastUsedFrom);

    private static DateTimeOffset Utc(DateTime time) => new(DateTime.SpecifyKind(time, DateTimeKind.Utc));

    private static bool TryId(string? text, out long id) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
