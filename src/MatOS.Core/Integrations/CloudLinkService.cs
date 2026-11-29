using MatOS.Core.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Integrations;

/// <summary>A sign-in with the Mattiverse account that waits for the person (kept in memory: one at a time per MatOS).</summary>
public sealed record PendingCloudLink(string DeviceCode, string UserCode, string VerificationUri, string VerificationUriComplete, DateTime ExpiresAt, int Interval)
{
    public DateTime? PolledAt { get; set; }

    public int Interval { get; set; } = Interval;
}

/// <summary>What the pages show of the link: <c>none</c>, <c>pending</c> (with the code), <c>linked</c>, <c>denied</c>, <c>expired</c> or <c>error</c>.</summary>
public sealed record CloudLinkView(string State, string? Email = null, string? Label = null, string? UserCode = null, string? VerificationUri = null,
    string? VerificationUriComplete = null, DateTime? ExpiresAt = null, string? Message = null);

/// <summary>The sign-in that waits, shared by the requests (a singleton).</summary>
public sealed class CloudLinkState
{
    private readonly Lock _lock = new();
    private PendingCloudLink? _pending;

    public PendingCloudLink? Pending
    {
        get { lock (_lock) { return _pending; } }
        set { lock (_lock) { _pending = value; } }
    }
}

/// <summary>
/// The link of this MatOS to a Mattiverse account (docs/SERVICES.md "Linking a MatOS", docs/ARCHITECTURE.md "The Mattiverse account"): the sign-in by a code
/// the person confirms in the browser (the device flow; MatOS never sees the password), the claim of a free address from before the accounts, the end of
/// the link, and the call now and then that keeps the account's overview current. MatOS works without a link; only the cloud features need it.
/// </summary>
public sealed class CloudLinkService
{
    private readonly SystemConfigService _config;
    private readonly ServicesClient _services;
    private readonly CloudLinkState _state;
    private readonly ILogger<CloudLinkService> _logger;

    public CloudLinkService(SystemConfigService config, ServicesClient services, CloudLinkState state, ILogger<CloudLinkService> logger)
    {
        _config = config;
        _services = services;
        _state = state;
        _logger = logger;
    }

    /// <summary>Where a person creates an account (the portal's sign-up), with the link of the code after it.</summary>
    public string SignUpUrl => $"{_services.BaseUrl}/account/signup";

    /// <summary>Starts a sign-in (a new one replaces one that waits). The name MatOS proposes for itself is its instance name.</summary>
    public async Task<CloudLinkView> StartAsync(CancellationToken ct = default)
    {
        var config = await _config.GetAsync(ct);
        if (config.Cloud is { } linked)
        {
            return new CloudLinkView("linked", linked.Email, linked.Label);
        }

        var result = await _services.StartLinkAsync(string.IsNullOrWhiteSpace(config.InstanceName) ? "MatOS" : config.InstanceName, ct);
        if (!result.Ok)
        {
            return new CloudLinkView("error", Message: result.Message ?? ServicesClient.UnreachableMessage);
        }

        var start = result.Value!;
        var pending = new PendingCloudLink(start.DeviceCode, start.UserCode, start.VerificationUri, start.VerificationUriComplete,
            DateTime.UtcNow.AddSeconds(start.ExpiresIn), Math.Max(1, start.Interval));
        _state.Pending = pending;
        return Pending(pending);
    }

    /// <summary>
    /// The state for the page that waits: asks the cloud at most every interval; once approved the key is stored and an address from before the accounts
    /// is claimed for the account.
    /// </summary>
    public async Task<CloudLinkView> PollAsync(CancellationToken ct = default)
    {
        var config = await _config.GetAsync(ct);
        if (config.Cloud is { } linked)
        {
            return new CloudLinkView("linked", linked.Email, linked.Label);
        }

        if (_state.Pending is not { } pending)
        {
            return new CloudLinkView("none");
        }

        var now = DateTime.UtcNow;
        if (pending.ExpiresAt <= now)
        {
            _state.Pending = null;
            return new CloudLinkView("expired", Message: ServicesClient.MessageFor("expired"));
        }

        if (pending.PolledAt is { } last && now - last < TimeSpan.FromSeconds(pending.Interval))
        {
            return Pending(pending);
        }

        pending.PolledAt = now;
        var answer = await _services.PollLinkAsync(pending.DeviceCode, ct);
        if (answer.Ok)
        {
            var value = answer.Value!;
            _state.Pending = null;
            var link = new CloudLink { Email = value.Email, Label = value.Label, InstallationId = value.InstallationId, LinkedAt = now };
            await _config.SetCloudAsync(link, value.Key, ct);
            _logger.LogInformation("Linked to the Mattiverse account {Email}.", value.Email);
            await ClaimAsync(message => _logger.LogInformation("{Message}", message), ct);
            return new CloudLinkView("linked", value.Email, value.Label);
        }

        switch (answer.Error)
        {
            case "authorization-pending":
                return Pending(pending);
            case "slow-down":
                pending.Interval += 5;
                return Pending(pending);
            case "denied" or "expired" or "invalid":
                _state.Pending = null;
                return new CloudLinkView(answer.Error == "denied" ? "denied" : "expired", Message: answer.Message);
            default:
                // The cloud could not be asked this time: the page keeps waiting and asks again.
                return Pending(pending) with { Message = answer.Message };
        }
    }

    /// <summary>Stops waiting for a sign-in.</summary>
    public void Cancel() => _state.Pending = null;

    /// <summary>
    /// The migration of a free address from before the accounts: it joins the linked account (its key proves it and stays the same). Nothing to do without
    /// a link or an address; an address another account holds stays as it is (and keeps working).
    /// </summary>
    public async Task ClaimAsync(Action<string> log, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        if (config.Hosted is not { } hosted || await _config.GetCloudKeyAsync(ct) is not { } cloudKey || await _config.GetHostedKeyAsync(ct) is not { } key)
        {
            return;
        }

        var claim = await _services.ClaimAsync(cloudKey, key, ct);
        log(claim.Ok ? $"{hosted.Address} belongs to your Mattiverse account now." : $"{hosted.Address} stays as it is: {claim.Message}");
    }

    /// <summary>
    /// Ends the link (the job <c>UnlinkCloud</c>): the cloud forgets this installation (a key it does not know any more counts as done); the free address
    /// stays in the account but no longer works here, so MatOS forgets it too (the caller runs <c>ConnectEngines</c> after it).
    /// </summary>
    public async Task UnlinkAsync(HostedAddressService hosted, Action<string> log, CancellationToken ct)
    {
        var config = await _config.GetAsync(ct);
        if (config.Cloud is not { } link)
        {
            log("This MatOS is not linked to a Mattiverse account.");
            return;
        }

        if (await _config.GetCloudKeyAsync(ct) is { } key)
        {
            var answer = await _services.UnlinkAsync(key, ct);
            if (!answer.Ok && !answer.KeyRefused)
            {
                throw new InvalidOperationException(answer.Message ?? ServicesClient.UnreachableMessage);
            }
        }

        await _config.SetCloudAsync(null, null, ct);
        log($"This MatOS is no longer linked to {link.Email}.");
        if (config.Hosted is { } address)
        {
            await hosted.ForgetAsync(log, ct);
            log($"{address.Address} stays in your Mattiverse account; link a MatOS again to use it.");
        }
    }

    /// <summary>
    /// The call now and then (<see cref="CloudHeartbeat"/>): the account sees this MatOS online and its version, and MatOS learns its name and e-mail. A key
    /// the cloud does not know any more (unlinked in the portal, the account deleted) ends the link here too.
    /// </summary>
    public async Task<CloudInstallation?> RefreshAsync(CancellationToken ct = default)
    {
        var config = await _config.GetAsync(ct);
        if (config.Cloud is not { } link || await _config.GetCloudKeyAsync(ct) is not { } key)
        {
            return null;
        }

        var answer = await _services.GetInstallationAsync(key, ct);
        if (answer.KeyRefused)
        {
            _logger.LogWarning("The Mattiverse Cloud does not know this MatOS any more (unlinked in the account, or the account deleted): the link ends here.");
            await _config.SetCloudAsync(null, null, ct);
            return null;
        }

        if (!answer.Ok)
        {
            return null;
        }

        var value = answer.Value!;
        if (value.Email != link.Email || value.Label != link.Label)
        {
            await _config.UpdateAsync(c =>
            {
                if (c.Cloud is not null)
                {
                    c.Cloud.Email = value.Email;
                    c.Cloud.Label = value.Label;
                }
            }, ct);
        }

        return value;
    }

    private static CloudLinkView Pending(PendingCloudLink pending) =>
        new("pending", UserCode: pending.UserCode, VerificationUri: pending.VerificationUri, VerificationUriComplete: pending.VerificationUriComplete,
            ExpiresAt: pending.ExpiresAt);
}

/// <summary>Calls the Mattiverse Cloud every ten minutes while this MatOS is linked (<see cref="CloudLinkService.RefreshAsync"/>).</summary>
public sealed class CloudHeartbeat : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(10);

    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<CloudHeartbeat> _logger;

    public CloudHeartbeat(IServiceScopeFactory scopes, ILogger<CloudHeartbeat> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken);
            using var timer = new PeriodicTimer(Every);
            do
            {
                try
                {
                    await using var scope = _scopes.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<CloudLinkService>().RefreshAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "The call to the Mattiverse Cloud failed; it runs again in ten minutes.");
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException)
        {
        }
    }
}
