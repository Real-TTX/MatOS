using System.Threading.Channels;

namespace MatOS.Services.Cloud;

/// <summary>
/// The mails leave out of the request (a hosted service sends them one after the other): the answer of a page takes the same time whether a mail went
/// or not, so the time tells nobody whether an account exists, and a slow SMTP server keeps no page waiting.
/// </summary>
public sealed class MailQueue(IMailSender sender, ILogger<MailQueue> logger) : BackgroundService
{
    private readonly Channel<CloudMessage> _queue = Channel.CreateBounded<CloudMessage>(new BoundedChannelOptions(1000)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });

    public void Enqueue(CloudMessage message)
    {
        if (!_queue.Writer.TryWrite(message))
        {
            logger.LogWarning("The mail queue is full: a mail ({Subject}) was dropped", message.Subject);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var message in _queue.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                await sender.SendAsync(message, stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "A mail could not be sent ({Subject})", message.Subject);
            }
        }
    }
}
