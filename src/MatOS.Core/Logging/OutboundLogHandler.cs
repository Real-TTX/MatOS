using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>
/// A line for every call MatOS makes to an engine or another service (every client of the HTTP client factory has it): the target, the method, the path
/// without its query, the status and how long it took. Never a header or a body. A change (POST, PUT, PATCH, DELETE) is Information, a read Debug
/// (pages ask MatDock all the time), a failure or a refusal Warning, a slow read Information. docs/ARCHITECTURE.md "Logging".
/// </summary>
public sealed class OutboundLogHandler : DelegatingHandler
{
    /// <summary>The name of the target a client may give a request (<c>MatDock</c>); else the host of the address.</summary>
    public static readonly HttpRequestOptionsKey<string> TargetOption = new("MatOS.Target");

    /// <summary>A read that takes longer is written as Information.</summary>
    public static readonly TimeSpan Slow = TimeSpan.FromSeconds(5);

    private readonly ILogger _logger;

    public OutboundLogHandler(ILogger logger)
    {
        _logger = logger;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var target = TargetOf(request);
        var path = LogRedactor.PathOf(request.RequestUri);
        var watch = Stopwatch.StartNew();
        try
        {
            var response = await base.SendAsync(request, cancellationToken);
            watch.Stop();
            var level = LevelOf(request.Method, (int)response.StatusCode, watch.Elapsed);
            if (_logger.IsEnabled(level))
            {
                _logger.Log(level, "{Target} {Method} {Path} answered {Status} in {Elapsed} ms", target, request.Method.Method, path, (int)response.StatusCode, watch.ElapsedMilliseconds);
            }

            return response;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug("{Target} {Method} {Path} cancelled after {Elapsed} ms", target, request.Method.Method, path, watch.ElapsedMilliseconds);
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogWarning("{Target} {Method} {Path} failed after {Elapsed} ms: {Error}", target, request.Method.Method, path, watch.ElapsedMilliseconds, ex.GetBaseException().Message);
            throw;
        }
    }

    /// <summary>The level of a call that was answered. Pure.</summary>
    public static LogLevel LevelOf(HttpMethod method, int status, TimeSpan elapsed)
    {
        var reads = method == HttpMethod.Get || method == HttpMethod.Head || method == HttpMethod.Options;
        if (status >= 400)
        {
            // A read that finds nothing is often the question itself (is that stack there?).
            return reads && status == 404 ? LogLevel.Information : LogLevel.Warning;
        }

        return !reads || elapsed >= Slow ? LogLevel.Information : LogLevel.Debug;
    }

    /// <summary>The target of a request: the name a client gave it, else the host (and the port, when it is not the usual one).</summary>
    public static string TargetOf(HttpRequestMessage request)
    {
        if (request.Options.TryGetValue(TargetOption, out var name) && !string.IsNullOrEmpty(name))
        {
            return name;
        }

        var uri = request.RequestUri;
        return uri is { IsAbsoluteUri: true } ? (uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port) : "?";
    }
}
