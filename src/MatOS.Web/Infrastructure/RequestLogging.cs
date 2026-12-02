using System.Diagnostics;
using MatOS.Core.Logging;

namespace MatOS.Web.Infrastructure;

/// <summary>Who acts in a request (docs/ARCHITECTURE.md "Logging"): the person signed in, their address, how they came (a page, the API, MCP), the request id.</summary>
public sealed class HttpAuditContext : IAuditContext
{
    public const string RecordedKey = "matos.audit.recorded";

    private readonly IHttpContextAccessor _http;

    public HttpAuditContext(IHttpContextAccessor http)
    {
        _http = http;
    }

    public AuditActor Actor
    {
        get
        {
            var context = _http.HttpContext;
            if (context is null)
            {
                return AuditActor.System;
            }

            var user = context.User;
            var signedIn = user.Identity?.IsAuthenticated == true;
            return new AuditActor(
                signedIn ? user.GetUsername() ?? user.GetDisplayName() : "anonymous",
                signedIn ? user.GetUserId() : null,
                IpOf(context.Connection.RemoteIpAddress),
                AuditRules.ViaOf(context.Request.Path.Value ?? "/"),
                context.TraceIdentifier);
        }
    }

    /// <summary>An address as people read it: an IPv4 address that came in IPv6 form (<c>::ffff:10.0.0.2</c>) as IPv4.</summary>
    public static string? IpOf(System.Net.IPAddress? address)
        => address is null ? null : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();

    public void MarkRecorded()
    {
        if (_http.HttpContext is { } context)
        {
            context.Items[RecordedKey] = true;
        }
    }
}

/// <summary>
/// Every request in the log (docs/ARCHITECTURE.md "Logging"): the person as a scope of every line written while it runs (ASP.NET Core adds the request id),
/// a line when it ends (a change as Information, a read as Debug, an error of the server as Error), and the general entry of the audit log for a change no
/// service recorded itself (<see cref="AuditRules"/>).
/// </summary>
public sealed class RequestLogMiddleware
{
    private static readonly TimeSpan SlowRead = TimeSpan.FromSeconds(3);

    private readonly RequestDelegate _next;
    private readonly ILogger _logger;

    public RequestLogMiddleware(RequestDelegate next, ILoggerFactory loggers)
    {
        _next = next;
        _logger = loggers.CreateLogger(LogAreas.RequestCategory);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var signedIn = context.User.Identity?.IsAuthenticated == true;
        using var scope = signedIn
            ? _logger.BeginScope(new Dictionary<string, object?> { [LogScope.UserKey] = context.User.GetUsername() })
            : null;

        var watch = Stopwatch.StartNew();
        var failed = false;
        try
        {
            await _next(context);
        }
        catch
        {
            failed = true;
            throw;
        }
        finally
        {
            watch.Stop();
            if (context.RequestAborted.IsCancellationRequested)
            {
                // The browser went away (a page left while it loaded): not an error of MatOS, and nothing the person finished.
                _logger.LogDebug("{Method} {Path} was cancelled by the client after {Elapsed} ms", context.Request.Method, PathForLog(context), watch.ElapsedMilliseconds);
            }
            else
            {
                var status = failed ? StatusCodes.Status500InternalServerError : context.Response.StatusCode;
                WriteLine(context, status, watch.Elapsed);
                Audit(context, status, signedIn || context.User.Identity?.IsAuthenticated == true);
            }
        }
    }

    /// <summary>
    /// The path of a request as the log may keep it: the route of its endpoint when that has parameters (<c>/s/{token}</c>: a shared link's token never reaches the
    /// log), else the path as it came. Never the query.
    /// </summary>
    public static string PathForLog(HttpContext context)
    {
        if (context.GetEndpoint() is RouteEndpoint { RoutePattern: { Parameters.Count: > 0 } pattern })
        {
            return "/" + (pattern.RawText ?? string.Empty).TrimStart('/');
        }

        return context.Request.Path.Value is { Length: > 0 } path ? path : "/";
    }

    private void WriteLine(HttpContext context, int status, TimeSpan elapsed)
    {
        var request = context.Request;
        var change = !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method) && !HttpMethods.IsOptions(request.Method);
        var level = status >= 500 ? LogLevel.Error
            : change || elapsed >= SlowRead ? LogLevel.Information
            : LogLevel.Debug;
        if (_logger.IsEnabled(level))
        {
            var handler = request.Query["handler"].ToString();
            _logger.Log(level, "{Method} {Path}{Handler} answered {Status} in {Elapsed} ms", request.Method, PathForLog(context),
                string.IsNullOrEmpty(handler) ? string.Empty : " (" + handler + ")", status, (long)elapsed.TotalMilliseconds);
        }
    }

    private static void Audit(HttpContext context, int status, bool signedIn)
    {
        if (context.Items.ContainsKey(HttpAuditContext.RecordedKey))
        {
            return;
        }

        var request = context.Request;
        var query = request.Query.ToDictionary(q => q.Key.ToLowerInvariant(), q => (string?)q.Value.ToString(), StringComparer.Ordinal);
        var path = PathForLog(context);
        if (!AuditRules.ShouldRecord(request.Method, path, signedIn, query))
        {
            return;
        }

        var detail = AuditRules.DetailOf(query);
        detail = detail is null ? AuditRules.StatusText(status) : detail + ", " + AuditRules.StatusText(status);
        try
        {
            context.RequestServices.GetRequiredService<AuditLog>()
                .Record("request", AuditRules.TargetOf(request.Method, path, query.GetValueOrDefault("handler")), detail, AuditRules.OutcomeOf(status));
        }
        catch (Exception ex)
        {
            context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(LogAreas.AuditCategory).LogError(ex, "The audit entry of {Path} could not be written", path);
        }
    }
}

/// <summary>
/// The console of MatOS without secrets: one line per entry, <c>time level category [scope] message</c>, the error indented below it
/// (<see cref="LogRedactor"/>; docs/ARCHITECTURE.md "Logging"). <c>docker logs</c> shows it.
/// </summary>
public sealed class RedactingConsoleFormatter : Microsoft.Extensions.Logging.Console.ConsoleFormatter
{
    public const string FormatterName = "matos";

    public RedactingConsoleFormatter()
        : base(FormatterName)
    {
    }

    public override void Write<TState>(in Microsoft.Extensions.Logging.Abstractions.LogEntry<TState> logEntry, IExternalScopeProvider? scopeProvider, TextWriter textWriter)
    {
        var message = logEntry.Formatter?.Invoke(logEntry.State, logEntry.Exception);
        if (string.IsNullOrEmpty(message) && logEntry.Exception is null)
        {
            return;
        }

        var scope = new LogScope();
        scopeProvider?.ForEachScope(static (value, s) => s.Read(value), scope);
        var record = new LogRecord
        {
            Time = DateTime.UtcNow,
            Level = logEntry.LogLevel,
            Area = logEntry.Category,
            Category = logEntry.Category,
            Message = LogRedactor.Redact(Cut(message ?? string.Empty, 8_000)),
            Exception = logEntry.Exception is null ? null : LogRedactor.Redact(Cut(logEntry.Exception.ToString(), 16_000)),
            RequestId = null,
            User = scope.User,
            App = scope.App,
            JobId = scope.JobId,
            Target = scope.Target,
        };
        textWriter.Write(LogFormat.Line(record));
        textWriter.Write('\n');
    }

    private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + " ...";
}
