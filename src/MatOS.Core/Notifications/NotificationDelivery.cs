using System.Threading.Channels;
using MatOS.Core.Configuration;
using MatOS.Core.Data;
using MatOS.Core.Integrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Notifications;

/// <summary>One notification of one person to send: by mail, by push, or both.</summary>
public sealed record DeliveryWork(long NotificationId, bool Mail, bool Push);

/// <summary>The notifications waiting for mail and push (a singleton): the hub puts them here, so a raise never waits for MatSMTP or a push service.</summary>
public sealed class NotificationQueue
{
    private readonly Channel<DeliveryWork> _channel = Channel.CreateBounded<DeliveryWork>(new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest });

    public void Enqueue(DeliveryWork work) => _channel.Writer.TryWrite(work);

    public ChannelReader<DeliveryWork> Reader => _channel.Reader;
}

/// <summary>
/// Sends what waits in <see cref="NotificationQueue"/>: a mail through MatSMTP (<see cref="MatOSMail"/>) and a push message to every browser of the person
/// (<see cref="WebPushSender"/>). A browser whose push service has forgotten it goes; one that fails five times in a row too. Nothing here retries a mail:
/// MatSMTP queues and retries itself once it took it.
/// </summary>
public sealed class NotificationDelivery : BackgroundService
{
    public const int MaxPushFailures = 5;

    private readonly NotificationQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<NotificationDelivery> _logger;

    public NotificationDelivery(NotificationQueue queue, IServiceScopeFactory scopes, ILogger<NotificationDelivery> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                try
                {
                    using var scope = _scopes.CreateScope();
                    await DeliverAsync(scope.ServiceProvider, work, stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Notification {Id} could not be delivered.", work.NotificationId);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
    }

    /// <summary>Sends one notification by the channels of <paramref name="work"/>.</summary>
    public static async Task DeliverAsync(IServiceProvider services, DeliveryWork work, CancellationToken ct)
    {
        var db = services.GetRequiredService<MatOSDbContext>();
        var row = await db.Notifications.Include(n => n.User).FirstOrDefaultAsync(n => n.Id == work.NotificationId, ct);
        if (row?.User is not { IsActive: true } person)
        {
            return;
        }

        var config = await services.GetRequiredService<SystemConfigService>().GetAsync(ct);
        var link = AbsoluteLink(row.Link, config);
        if (work.Mail && NotificationHub.AddressOf(person, NotificationPreferences.Parse(person.NotificationSettings), config) is { } to)
        {
            var mail = await services.GetRequiredService<MatOSMail>().SendAsync(to, $"[{config.InstanceName}] {row.Title}", MailText(row, link, config), ct);
            if (mail.Ok)
            {
                row.MailedAt = DateTime.UtcNow;
            }
        }

        if (work.Push)
        {
            var push = services.GetRequiredService<WebPushSender>();
            var message = new { title = row.Title, body = row.Text ?? row.SourceName, url = row.Link ?? "/", tag = $"{row.Source}:{row.DedupeKey}", severity = NotificationRules.WordOf(row.Severity) };
            foreach (var browser in await db.PushSubscriptions.Where(p => p.UserId == person.Id).ToListAsync(ct))
            {
                switch (await push.SendAsync(browser, message, ct))
                {
                    case PushOutcome.Sent:
                        browser.LastSentAt = DateTime.UtcNow;
                        browser.Failures = 0;
                        row.PushedAt = DateTime.UtcNow;
                        break;
                    case PushOutcome.Gone:
                        db.PushSubscriptions.Remove(browser);
                        break;
                    default:
                        if (++browser.Failures >= MaxPushFailures)
                        {
                            db.PushSubscriptions.Remove(browser);
                        }

                        break;
                }
            }
        }

        await db.SaveChangesAsync(ct);
    }

    /// <summary>The words of the mail: the text, where it leads, who raised it, and where the person changes what reaches them.</summary>
    public static string MailText(Entities.Notification row, string? link, SystemConfig config)
    {
        var lines = new List<string>();
        if (!string.IsNullOrWhiteSpace(row.Text))
        {
            lines.Add(row.Text);
            lines.Add(string.Empty);
        }

        if (link is not null)
        {
            lines.Add(link);
            lines.Add(string.Empty);
        }

        lines.Add($"-- {row.SourceName}, through {config.InstanceName}. What reaches you by mail: Account, Notifications.");
        return string.Join("\n", lines);
    }

    /// <summary>A link for outside MatOS: an address as it is; a path of MatOS with MatOS's public address in front (only when it has one).</summary>
    public static string? AbsoluteLink(string? link, SystemConfig config)
    {
        if (string.IsNullOrEmpty(link))
        {
            return null;
        }

        if (!link.StartsWith('/'))
        {
            return link;
        }

        return string.IsNullOrWhiteSpace(config.BaseDomain) ? null : ProxyPublisher.UrlFor(ProxyPublisher.SelfHost(config.BaseDomain)) + link;
    }
}
