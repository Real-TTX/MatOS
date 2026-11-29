using System.Text.RegularExpressions;
using MatOS.Services.Api;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Tunnel;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Cloud;

public sealed record LinkRequest(string? Label, string? Version);

public sealed record LinkStartResponse(
    string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, int ExpiresIn, int Interval);

public sealed record LinkTokenRequest(string? DeviceCode);

public sealed record LinkedInstallation(long Id, string Label);

public sealed record LinkTokenResponse(string Key, string Email, LinkedInstallation Installation);

public sealed record LabelRequest(string? Label);

public sealed record NameRequest(string? Name);

public sealed record ClaimRequest(string? Key);

/// <summary>An address as an installation sees it: <c>assigned</c> is <c>here</c>, <c>other</c> or <c>none</c>.</summary>
public sealed record InstallationAddress(
    string Name, string Zone, string Address, string Kind, string Mode, string Assigned, bool TunnelConnected, bool Blocked);

public sealed record InstallationView(
    long Id, string Label, string Email, string? Version, DateTime? LastSeen, int AddressLimit, IReadOnlyList<InstallationAddress> Addresses);

public sealed record AddressResponse(string Name, string Zone, string Key, string Mode);

public sealed record ClaimResponse(string Name, string Zone, string Mode);

/// <summary>
/// The API of the cloud for MatOS (docs/SERVICES.md "API v1", "Linking a MatOS"): the device flow that links an installation to an account, and what a
/// linked installation does with its key (<c>Authorization: Bearer mvi_...</c>): its account's addresses, a new one, using one, claiming one of before.
/// </summary>
public static partial class CloudApi
{
    public static void MapCloudApi(this WebApplication app)
    {
        app.MapPost("/api/v1/link", StartAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapPost("/api/v1/link/token", PollAsync).RequireRateLimiting(InstanceApi.NamesPolicy);
        app.MapGet("/api/v1/installation", GetAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapPut("/api/v1/installation", RenameAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapDelete("/api/v1/installation", UnlinkAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapPost("/api/v1/installation/addresses", CreateAddressAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapPost("/api/v1/installation/addresses/{name}/use", UseAddressAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapPost("/api/v1/installation/claim", ClaimAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
    }

    /// <summary>The refusals of the API and their status codes.</summary>
    public static IResult Error(string code) => Results.Json(new ApiError(code), statusCode: code switch
    {
        "blocked" or "blocked-name" => StatusCodes.Status403Forbidden,
        "unknown-address" => StatusCodes.Status404NotFound,
        "too-many-registrations" or "too-many-links" => StatusCodes.Status429TooManyRequests,
        "invalid" or "invalid-key" or "invalid-label" => StatusCodes.Status400BadRequest,
        _ => StatusCodes.Status409Conflict,
    });

    private static async Task<IResult> StartAsync(LinkRequest? request, HttpContext context, DeviceLinks links, ServicesOptions options)
    {
        var result = await links.StartAsync(request?.Label, request?.Version ?? VersionOf(context), context.ClientIp(), context.RequestAborted);
        if (!result.Ok)
        {
            return Error(result.Error!);
        }

        var start = result.Value!;
        var uri = options.PublicUrl.TrimEnd('/') + PortalArea.LinkPath;
        return Results.Ok(new LinkStartResponse(
            start.DeviceCode, CloudKeys.FormatUserCode(start.UserCode), uri, $"{uri}?code={CloudKeys.FormatUserCode(start.UserCode)}",
            (int)DeviceLinks.Lifetime.TotalSeconds, DeviceLinks.Interval));
    }

    private static async Task<IResult> PollAsync(LinkTokenRequest? request, HttpContext context, DeviceLinks links)
    {
        var poll = await links.PollAsync(request?.DeviceCode, context.RequestAborted);
        if (poll.State != "linked")
        {
            return Results.BadRequest(new ApiError(poll.State));
        }

        return Results.Ok(new LinkTokenResponse(poll.Key!, poll.Email!, new LinkedInstallation(poll.Installation!.Id, poll.Installation.Label)));
    }

    private static async Task<IResult> GetAsync(HttpContext context, ServicesDbContext db, ServicesOptions options, TunnelRegistry registry, CloudAddresses addresses)
    {
        var caller = await InstallationAuth.AuthenticateAsync(context, db);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        return Results.Ok(await ViewAsync(caller.Value.Installation, caller.Value.Account, db, options, registry, addresses, context.RequestAborted));
    }

    private static async Task<IResult> RenameAsync(LabelRequest? request, HttpContext context, ServicesDbContext db, ServicesOptions options, TunnelRegistry registry, CloudAddresses addresses)
    {
        var caller = await InstallationAuth.AuthenticateAsync(context, db);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        if (DeviceLinks.CleanLabel(request?.Label) is not { } label)
        {
            return Error("invalid-label");
        }

        caller.Value.Installation.Label = label;
        await db.SaveChangesAsync(context.RequestAborted);
        return Results.Ok(await ViewAsync(caller.Value.Installation, caller.Value.Account, db, options, registry, addresses, context.RequestAborted));
    }

    /// <summary>MatOS unlinks itself: the installation goes; its names stay with the account, assigned to none, with new keys.</summary>
    private static async Task<IResult> UnlinkAsync(HttpContext context, ServicesDbContext db, CloudAddresses addresses)
    {
        var caller = await InstallationAuth.AuthenticateAsync(context, db, allowBlocked: true);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        await addresses.DetachAsync(caller.Value.Installation, context.RequestAborted);
        db.Installations.Remove(caller.Value.Installation);
        await db.SaveChangesAsync(context.RequestAborted);
        return Results.NoContent();
    }

    private static async Task<IResult> CreateAddressAsync(NameRequest? request, HttpContext context, ServicesDbContext db, ServicesOptions options, CloudAddresses addresses)
    {
        var caller = await InstallationAuth.AuthenticateAsync(context, db);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        var (installation, account) = caller.Value;
        var result = await addresses.CreateAsync(account, request?.Name, dynDns: false, installation.Id, context.ClientIp(), context.RequestAborted);
        if (!result.Ok)
        {
            return Error(result.Error!);
        }

        var key = result.Value!;
        return Results.Created("/api/v1/instance", new AddressResponse(key.Name, options.Zone, key.Key, InstanceApi.ModeText(key.Mode)));
    }

    private static async Task<IResult> UseAddressAsync(string name, HttpContext context, ServicesDbContext db, ServicesOptions options, CloudAddresses addresses)
    {
        var caller = await InstallationAuth.AuthenticateAsync(context, db);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        var result = await addresses.UseAsync(caller.Value.Installation, caller.Value.Account, name, context.RequestAborted);
        if (!result.Ok)
        {
            return Error(result.Error!);
        }

        var key = result.Value!;
        return Results.Ok(new AddressResponse(key.Name, options.Zone, key.Key, InstanceApi.ModeText(key.Mode)));
    }

    private static async Task<IResult> ClaimAsync(ClaimRequest? request, HttpContext context, ServicesDbContext db, ServicesOptions options, CloudAddresses addresses)
    {
        var caller = await InstallationAuth.AuthenticateAsync(context, db);
        if (caller is null)
        {
            return Results.Unauthorized();
        }

        var result = await addresses.ClaimAsync(caller.Value.Installation, caller.Value.Account, request?.Key, context.RequestAborted);
        if (!result.Ok)
        {
            return Error(result.Error!);
        }

        var instance = result.Value!;
        return Results.Ok(new ClaimResponse(instance.Name, options.Zone, InstanceApi.ModeText(instance.Mode)));
    }

    public static async Task<InstallationView> ViewAsync(
        Installation installation, Account account, ServicesDbContext db, ServicesOptions options, TunnelRegistry registry, CloudAddresses addresses, CancellationToken ct)
    {
        var names = await addresses.ListAsync(account.Id, ct);
        var list = names.Select(i => new InstallationAddress(
            i.Name, options.Zone, $"{i.Name}.{options.Zone}", i.DynDnsOnly ? "dyndns" : "matos", InstanceApi.ModeText(i.Mode),
            i.InstallationId == installation.Id ? "here" : i.InstallationId is null ? "none" : "other",
            registry.Get(i.Name) is not null, i.Blocked)).ToList();
        return new InstallationView(installation.Id, installation.Label, account.Email, installation.Version, installation.LastSeen, addresses.LimitOf(account), list);
    }

    /// <summary>The version a MatOS names in its <c>User-Agent</c> (<c>MatOS/1.4.2-20261129</c>).</summary>
    public static string? VersionOf(HttpContext context) =>
        VersionPattern().Match(context.Request.Headers.UserAgent.ToString()) is { Success: true } m ? m.Groups[1].Value[..Math.Min(64, m.Groups[1].Value.Length)] : null;

    [GeneratedRegex(@"\bMatOS/(\S+)")]
    private static partial Regex VersionPattern();
}

/// <summary>
/// The <c>Authorization: Bearer mvi_...</c> of a linked installation, with its account. A blocked account is refused (<c>403 blocked</c> is the caller's
/// to answer: <see cref="AuthenticateAsync"/> returns null and sets nothing; the endpoints answer 401). Every call keeps the last contact and the version.
/// </summary>
public static class InstallationAuth
{
    private static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);

    public static bool HasInstallationKey(HttpContext context) =>
        context.Request.Headers.Authorization.ToString() is { } header && header.StartsWith("Bearer " + CloudKeys.InstallationPrefix, StringComparison.OrdinalIgnoreCase);

    public static async Task<(Installation Installation, Account Account)?> AuthenticateAsync(HttpContext context, ServicesDbContext db, bool allowBlocked = false)
    {
        var header = context.Request.Headers.Authorization.ToString();
        const string scheme = "Bearer ";
        if (!header.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var key = header[scheme.Length..].Trim();
        if (!CloudKeys.LooksLikeInstallationKey(key))
        {
            return null;
        }

        var hash = CloudKeys.Hash(key);
        var installation = await db.Installations.Include(i => i.Account).FirstOrDefaultAsync(i => i.KeyHash == hash, context.RequestAborted);
        if (installation?.Account is not { } account || (account.Blocked && !allowBlocked))
        {
            return null;
        }

        var now = context.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var version = CloudApi.VersionOf(context);
        if (installation.LastSeen is not { } seen || now - seen > TouchEvery || (version is not null && version != installation.Version))
        {
            installation.LastSeen = now;
            installation.Version = version ?? installation.Version;
            await db.SaveChangesAsync(context.RequestAborted);
        }

        return (installation, account);
    }
}
