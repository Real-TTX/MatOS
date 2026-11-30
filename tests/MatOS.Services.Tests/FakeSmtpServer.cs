using System.Collections.Concurrent;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace MatOS.Services.Tests;

/// <summary>How the fake server secures its connections.</summary>
public enum FakeSmtpTls
{
    /// <summary>Plain, and STARTTLS offered.</summary>
    StartTls,

    /// <summary>TLS from the first byte.</summary>
    Implicit,

    /// <summary>Plain, STARTTLS not offered.</summary>
    None,
}

/// <summary>
/// A small SMTP server for the tests of the System mail (RFC 5321 as far as MailKit needs it): EHLO, STARTTLS, AUTH PLAIN and LOGIN against one user,
/// MAIL, RCPT, DATA, QUIT. It keeps every mail it took, with whether it came over TLS and who signed in.
/// </summary>
internal sealed class FakeSmtpServer : IAsyncDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate = TlsHelpers.CreateCertificate("localhost");
    private readonly Task _loop;

    public FakeSmtpServer(FakeSmtpTls tls, string? user = null, string? password = null)
    {
        Tls = tls;
        User = user;
        Password = password;
        _listener.Start();
        _loop = AcceptAsync();
    }

    public FakeSmtpTls Tls { get; }

    public string? User { get; }

    public string? Password { get; }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public ConcurrentQueue<FakeMail> Mails { get; } = new();

    private async Task AcceptAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_stop.Token);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                return;
            }

            _ = Task.Run(async () =>
            {
                using (client)
                {
                    try
                    {
                        await ServeAsync(client.GetStream());
                    }
                    catch (Exception ex) when (ex is IOException or SocketException or System.Security.Authentication.AuthenticationException or ObjectDisposedException)
                    {
                    }
                }
            });
        }
    }

    private async Task ServeAsync(Stream network)
    {
        Stream stream = network;
        var secure = false;
        if (Tls == FakeSmtpTls.Implicit)
        {
            var ssl = new SslStream(network);
            await ssl.AuthenticateAsServerAsync(_certificate);
            stream = ssl;
            secure = true;
        }

        var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
        async Task Say(string line)
        {
            var bytes = Encoding.ASCII.GetBytes(line + "\r\n");
            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }

        await Say("220 fake.test ESMTP");
        string? signedIn = null;
        string? from = null;
        var to = new List<string>();
        while (await reader.ReadLineAsync() is { } line)
        {
            var verb = line.Split(' ')[0].ToUpperInvariant();
            switch (verb)
            {
                case "EHLO":
                case "HELO":
                    var lines = new List<string> { "fake.test" };
                    if (Tls == FakeSmtpTls.StartTls && !secure)
                    {
                        lines.Add("STARTTLS");
                    }

                    if (User is not null)
                    {
                        lines.Add("AUTH PLAIN LOGIN");
                    }

                    lines.Add("8BITMIME");
                    for (var i = 0; i < lines.Count; i++)
                    {
                        await Say((i == lines.Count - 1 ? "250 " : "250-") + lines[i]);
                    }

                    break;
                case "STARTTLS":
                    if (Tls != FakeSmtpTls.StartTls || secure)
                    {
                        await Say("502 not offered");
                        break;
                    }

                    await Say("220 go ahead");
                    var ssl = new SslStream(network);
                    await ssl.AuthenticateAsServerAsync(_certificate);
                    stream = ssl;
                    secure = true;
                    reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    break;
                case "AUTH":
                    var parts = line.Split(' ');
                    string? user = null, pass = null;
                    if (parts.Length >= 2 && parts[1].Equals("PLAIN", StringComparison.OrdinalIgnoreCase))
                    {
                        var payload = parts.Length >= 3 ? parts[2] : await AskAsync(Say, reader, "334 ");
                        var fields = Encoding.UTF8.GetString(Convert.FromBase64String(payload ?? "")).Split('\0');
                        (user, pass) = fields.Length == 3 ? (fields[1], fields[2]) : (null, null);
                    }
                    else if (parts.Length >= 2 && parts[1].Equals("LOGIN", StringComparison.OrdinalIgnoreCase))
                    {
                        user = Decode(parts.Length >= 3 ? parts[2] : await AskAsync(Say, reader, "334 VXNlcm5hbWU6"));
                        pass = Decode(await AskAsync(Say, reader, "334 UGFzc3dvcmQ6"));
                    }

                    if (user == User && pass == Password)
                    {
                        signedIn = user;
                        await Say("235 ok");
                    }
                    else
                    {
                        await Say("535 5.7.8 authentication failed");
                    }

                    break;
                case "MAIL":
                    if (User is not null && signedIn is null)
                    {
                        await Say("530 5.7.0 authentication required");
                        break;
                    }

                    from = Between(line);
                    to.Clear();
                    await Say("250 ok");
                    break;
                case "RCPT":
                    to.Add(Between(line));
                    await Say("250 ok");
                    break;
                case "DATA":
                    await Say("354 end with .");
                    var data = new StringBuilder();
                    while (await reader.ReadLineAsync() is { } dataLine && dataLine != ".")
                    {
                        data.Append(dataLine.StartsWith("..", StringComparison.Ordinal) ? dataLine[1..] : dataLine).Append("\r\n");
                    }

                    Mails.Enqueue(new FakeMail(from ?? "", [.. to], data.ToString(), secure, signedIn));
                    await Say("250 queued");
                    break;
                case "RSET":
                case "NOOP":
                    await Say("250 ok");
                    break;
                case "QUIT":
                    await Say("221 bye");
                    return;
                default:
                    await Say("500 unknown");
                    break;
            }
        }
    }

    private static async Task<string?> AskAsync(Func<string, Task> say, StreamReader reader, string prompt)
    {
        await say(prompt);
        return await reader.ReadLineAsync();
    }

    private static string? Decode(string? base64) => base64 is null ? null : Encoding.UTF8.GetString(Convert.FromBase64String(base64));

    private static string Between(string line)
    {
        var start = line.IndexOf('<');
        var end = line.IndexOf('>');
        return start >= 0 && end > start ? line[(start + 1)..end] : "";
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _listener.Stop();
        await _loop;
        _stop.Dispose();
        _certificate.Dispose();
    }
}

/// <summary>A mail the fake server took: the envelope, the message, whether it came over TLS, who signed in.</summary>
internal sealed record FakeMail(string From, IReadOnlyList<string> To, string Data, bool OverTls, string? SignedIn);
