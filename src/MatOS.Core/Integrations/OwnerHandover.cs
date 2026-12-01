using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Setup;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Integrations;

/// <summary>
/// The person who set up MatOS keeps their sign-in when MatIdentity comes (docs/ARCHITECTURE.md "The first start"). Once MatIdentity signs people in to MatOS,
/// the sign-in page goes there; MatIdentity seeds only its own administrator <c>admin</c> with a generated password, so the person would stand before a
/// sign-in they have no account for. The first start keeps their e-mail and password (protected) until MatIdentity is there, then MatIdentity gets them as a person
/// through SCIM (an administrator, the same e-mail and password, no change asked), the local account is linked to that person, and the password is forgotten.
/// A person with that user name or e-mail in MatIdentity already (a MatIdentity that was there before) is only linked: their password there stays theirs, and
/// they are made an administrator there when they were not (a sign-in through MatIdentity takes the role from it). How it ended is kept
/// (<see cref="SystemConfig.HandOver"/>) for the screen "Your account in MatIdentity".
/// </summary>
public sealed class OwnerHandover
{
    private readonly SystemConfigService _config;
    private readonly MatIdentityPeople _people;
    private readonly MatOSDbContext _db;
    private readonly ILogger<OwnerHandover> _logger;

    public OwnerHandover(SystemConfigService config, MatIdentityPeople people, MatOSDbContext db, ILogger<OwnerHandover> logger)
    {
        _config = config;
        _people = people;
        _db = db;
        _logger = logger;
    }

    /// <summary>The first start created the account: keep the person until MatIdentity is there.</summary>
    public Task RememberAsync(long userId, string email, string displayName, string password, CancellationToken ct = default)
        => _config.SetOwnerAsync(new PendingOwner { UserId = userId, Username = email, DisplayName = displayName, Email = email }, password, ct);

    /// <summary>No MatIdentity is wanted (or the person is there): the password is not kept any longer.</summary>
    public Task ForgetAsync(CancellationToken ct = default) => _config.SetOwnerAsync(null, null, ct);

    /// <summary>
    /// Why a new password of the person who waits for MatIdentity cannot be used (MatIdentity would refuse it, <see cref="AccountRules"/>), or null when it can
    /// or the user is not that person.
    /// </summary>
    public async Task<string?> PasswordProblemAsync(long userId, string password, CancellationToken ct = default)
        => (await _config.GetAsync(ct)).Owner is { } owner && owner.UserId == userId ? AccountRules.PasswordProblem(password, owner.Email) : null;

    /// <summary>The person who set up MatOS still waits for MatIdentity to know them: the sign-in page keeps MatOS's own form for them.</summary>
    public async Task<bool> IsPendingAsync(CancellationToken ct = default) => (await _config.GetAsync(ct)).Owner is not null;

    /// <summary>The person chose a new password before MatIdentity came: MatIdentity gets the new one.</summary>
    public async Task PasswordChangedAsync(long userId, string password, CancellationToken ct = default)
    {
        if ((await _config.GetAsync(ct)).Owner is { } owner && owner.UserId == userId)
        {
            await _config.SetOwnerAsync(owner, password, ct);
        }
    }

    /// <summary>The action of MatIdentity that counts a person's address as confirmed (docs/ENGINES.md "MatIdentity").</summary>
    public const string ConfirmEmailAction = "confirmEmail";

    /// <summary>What MatIdentity gets: an administrator with the e-mail as the user name and the password of the first start.</summary>
    public static IdentityPersonInput PersonFor(PendingOwner owner, string password)
        => new(owner.Username, string.IsNullOrWhiteSpace(owner.DisplayName) ? owner.Username : owner.DisplayName, owner.Email, Active: true, Administrator: true, password);

    /// <summary>
    /// Part of connecting MatOS to MatIdentity (an install of MatIdentity, <c>ConnectEngines</c>): hands the person over when one waits. A failure is a warning
    /// in the log and the person keeps waiting, so the next connection tries again. Returns whether the person was handed over now.
    /// </summary>
    public async Task<bool> HandOverAsync(Action<string> log, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        if (config.Owner is not { } owner)
        {
            return false;
        }

        var password = await _config.GetOwnerPasswordAsync(ct);
        if (password is null)
        {
            // The keys of MatOS were lost with the volume: nothing to hand over. The person signs in locally (?local=1) and sets a password in MatIdentity.
            log($"Warning: the password of {owner.Email} cannot be read any more; set one for them in People.");
            await RecordAsync(owner, HandOverOutcome.PasswordLost, ct);
            await ForgetAsync(ct);
            return false;
        }

        try
        {
            if (!await _people.IsAvailableAsync(ct))
            {
                _logger.LogWarning("MatIdentity does not take people yet: {Email} waits for it.", owner.Email);
                log($"MatIdentity does not take people yet: {owner.Email} is added once it does.");
                return false;
            }

            var everyone = await _people.PeopleAsync(ct);
            var existing = everyone.FirstOrDefault(p =>
                string.Equals(p.UserName, owner.Username, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrEmpty(p.Email) && string.Equals(p.Email, owner.Email, StringComparison.OrdinalIgnoreCase)));
            var person = existing ?? await _people.CreatePersonAsync(PersonFor(owner, password), actor: null, ct);
            if (existing is { Administrator: false })
            {
                // A sign-in through MatIdentity sets the role from its token (UserService.FindOrCreateExternalAsync): a person who is no administrator there
                // would lose the administration of the MatOS they set up. Their password there stays as it is.
                person = await _people.UpdatePersonAsync(existing.Subject, AdministratorOf(existing), actor: null, ct);
                _logger.LogInformation("{Email} was in MatIdentity already and is made an administrator there.", owner.Email);
                log($"{owner.Email} was in MatIdentity already and is an administrator there now, so they keep the administration of MatOS.");
            }

            if (existing is null && !string.IsNullOrWhiteSpace(owner.Email))
            {
                // The owner gave this address at the first start of their own MatOS and never gets a link to confirm it (no invitation; often no mail server yet):
                // MatOS, the administrator, vouches for it, so an app that lets in only a confirmed address (Vaultwarden) lets them in. A person MatIdentity knew keeps
                // what they have there. An older MatIdentity has no such action: the person confirms it in their account there.
                try
                {
                    var (confirmed, message) = await _people.RunActionAsync(person.Subject, ConfirmEmailAction, actor: null, ct);
                    if (!confirmed)
                    {
                        _logger.LogInformation("The address of {Email} is not confirmed in MatIdentity: {Message}", owner.Email, message);
                    }
                }
                catch (InvalidOperationException ex)
                {
                    _logger.LogInformation("MatIdentity did not confirm the address of {Email}: {Message}", owner.Email, ex.Message);
                }
            }

            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == owner.UserId, ct);
            if (user is not null && string.IsNullOrEmpty(user.ExternalSubject))
            {
                user.ExternalSubject = person.Subject;
                await _db.SaveChangesAsync(ct);
            }

            await RecordAsync(owner, existing is null ? HandOverOutcome.Created : HandOverOutcome.Linked, ct);

            // The baseline of the list "Getting started": a person more than now in MatIdentity is "a person invited". One written before (a first look at
            // the list, an earlier hand-over) stays, raised by the owner when they were created now (GettingStarted.BaselineAfterHandover).
            var created = existing is null;
            var peopleNow = everyone.Count + (created ? 1 : 0);
            await _config.UpdateAsync(c => c.GettingStarted.PeopleAtStart = GettingStarted.BaselineAfterHandover(c.GettingStarted.PeopleAtStart, peopleNow, created), ct);
            await ForgetAsync(ct);
            log(existing is null
                ? $"{owner.Email} signs in to MatOS and every app with the same e-mail and password as before."
                : $"{owner.Email} is in MatIdentity already and signs in with the password they have there.");
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Handing the owner {Email} over to MatIdentity failed.", owner.Email);
            log($"Warning: {owner.Email} could not be added to MatIdentity yet ({ex.Message}). It is tried again when the engines are connected; until then, MatOS's sign-in page keeps its own form.");
            return false;
        }
    }

    /// <summary>The details of a person MatIdentity knew, unchanged but for the administration (no new password).</summary>
    public static IdentityPersonInput AdministratorOf(IdentityPerson person)
        => new(person.UserName, person.DisplayName, person.Email, person.Active, Administrator: true, Password: null);

    /// <summary>Keeps how the hand-over ended, for the screen "Your account in MatIdentity".</summary>
    private Task RecordAsync(PendingOwner owner, string outcome, CancellationToken ct)
        => _config.UpdateAsync(c => c.HandOver = new HandOverResult { Email = owner.Email, Outcome = outcome, At = DateTime.UtcNow }, ct);
}
