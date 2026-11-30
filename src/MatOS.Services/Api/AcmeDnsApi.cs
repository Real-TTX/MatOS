using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Instances;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Services.Api;

/// <summary>
/// The credential of an installation for the DNS challenge (<c>POST /api/v1/instance/acme</c>), in the shape Caddy's <c>acmedns</c> module takes it:
/// <c>server_url</c>, <c>username</c>, <c>password</c>, <c>subdomain</c>; <c>fulldomain</c> is the name whose TXT record it sets.
/// </summary>
public sealed record AcmeCredential(string ServerUrl, string Username, string Password, string Subdomain, string Fulldomain);

/// <summary>The body of <c>/acme-dns/update</c>, as acme-dns has it.</summary>
public sealed record AcmeUpdate(string? Subdomain, string? Txt);

/// <summary>The answer of <c>/acme-dns/update</c>, as acme-dns has it.</summary>
public sealed record AcmeUpdated(string Txt);

/// <summary>
/// The DNS challenge for the certificate of a free address (docs/SERVICES.md "One certificate for a free address"): an installation gets a credential
/// that may set only the TXT record <c>_acme-challenge.&lt;its name&gt;.&lt;zone&gt;</c>, through the API of acme-dns (<c>POST /update</c> with
/// <c>X-Api-User</c>, <c>X-Api-Key</c> and <c>{subdomain, txt}</c>), so Caddy's <c>acmedns</c> module needs nothing of its own. The zone answers that
/// record (<see cref="Dns.DnsResponder"/>), and Caddy gets one certificate for <c>*.&lt;name&gt;.&lt;zone&gt;</c> instead of one per app.
/// </summary>
public static class AcmeDnsApi
{
    /// <summary>The path the <c>server_url</c> of the credential names; the module adds <c>/update</c>.</summary>
    public const string BasePath = "/acme-dns";

    public static void MapAcmeDnsApi(this WebApplication app)
    {
        app.MapPost("/api/v1/instance/acme", IssueAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapDelete("/api/v1/instance/acme", RemoveAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
        app.MapPost(BasePath + "/update", UpdateAsync).RequireRateLimiting(InstanceApi.ApiPolicy);
    }

    /// <summary>
    /// A new credential for the installation of the key: the password comes only this once, and an earlier credential of it ends. A blocked name gets none.
    /// </summary>
    private static async Task<IResult> IssueAsync(
        HttpContext context, ServicesDbContext db, ServicesOptions options, InstanceActivity activity, ILoggerFactory loggers)
    {
        var instance = await InstanceAuth.AuthenticateAsync(context, db);
        if (instance is null)
        {
            return Results.Unauthorized();
        }

        if (instance.Blocked)
        {
            return InstanceApi.Blocked();
        }

        var password = AcmeCredentials.CreatePassword();
        instance.AcmeUser = AcmeCredentials.CreateUser();
        instance.AcmeKeyHash = AcmeCredentials.Hash(password);
        instance.AcmeForKeyHash = instance.KeyHash;
        instance.UpdateDate = DateTime.UtcNow;
        await db.SaveChangesAsync(context.RequestAborted);
        await activity.TouchAsync(instance.Name);
        loggers.CreateLogger(typeof(AcmeDnsApi)).LogInformation("A credential for the DNS challenge of {Name}", instance.Name);
        return Results.Ok(new AcmeCredential(
            options.PublicUrl.TrimEnd('/') + BasePath, instance.AcmeUser, password, instance.Name,
            $"{Dns.DnsResponder.ChallengeLabel}.{instance.Name}.{options.Zone}"));
    }

    /// <summary>Ends the credential of the installation of the key, and its values leave the zone.</summary>
    private static async Task<IResult> RemoveAsync(HttpContext context, ServicesDbContext db, AcmeChallenges challenges)
    {
        var instance = await InstanceAuth.AuthenticateAsync(context, db);
        if (instance is null)
        {
            return Results.Unauthorized();
        }

        if (instance.AcmeUser is not null)
        {
            instance.AcmeUser = null;
            instance.AcmeKeyHash = null;
            instance.AcmeForKeyHash = null;
            instance.UpdateDate = DateTime.UtcNow;
            await db.SaveChangesAsync(context.RequestAborted);
        }

        challenges.Clear(instance.Name);
        return Results.NoContent();
    }

    /// <summary>
    /// The update of acme-dns: the credential in <c>X-Api-User</c> and <c>X-Api-Key</c> sets one TXT value of its own name. <c>200</c> with the value is
    /// the only success the client knows; a wrong credential, one of an earlier key or of a blocked name is <c>401</c>, another name or a value that is no
    /// challenge <c>400</c>.
    /// </summary>
    private static async Task<IResult> UpdateAsync(
        AcmeUpdate? update, HttpContext context, ServicesDbContext db, AcmeChallenges challenges, Usage.UsageRecorder usage, ILoggerFactory loggers)
    {
        var user = context.Request.Headers["X-Api-User"].ToString();
        var password = context.Request.Headers["X-Api-Key"].ToString();
        if (!AcmeCredentials.LooksLikeUser(user))
        {
            return Forbidden();
        }

        var instance = await db.Instances.AsNoTracking()
            .Where(i => i.AcmeUser == user)
            .Select(i => new { i.Name, i.KeyHash, i.AcmeKeyHash, i.AcmeForKeyHash, i.Blocked })
            .FirstOrDefaultAsync(context.RequestAborted);
        if (instance is null || !AcmeCredentials.Matches(password, instance.AcmeKeyHash) || instance.AcmeForKeyHash != instance.KeyHash
            || instance.Blocked)
        {
            return Forbidden();
        }

        if (!string.Equals(update?.Subdomain, instance.Name, StringComparison.Ordinal))
        {
            return Results.BadRequest(new ApiError("bad_subdomain"));
        }

        if (!AcmeCredentials.IsChallengeValue(update!.Txt))
        {
            return Results.BadRequest(new ApiError("bad_txt"));
        }

        challenges.Set(instance.Name, update.Txt!);
        usage.CertificateChallenge();
        loggers.CreateLogger(typeof(AcmeDnsApi)).LogInformation("DNS challenge set for {Name}", instance.Name);
        return Results.Ok(new AcmeUpdated(update.Txt!));
    }

    private static IResult Forbidden() => Results.Json(new ApiError("forbidden"), statusCode: StatusCodes.Status401Unauthorized);
}
