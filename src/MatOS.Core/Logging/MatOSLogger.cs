using System.Globalization;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace MatOS.Core.Logging;

/// <summary>
/// The lines on their way to the kept log: the logger puts them here (never waiting), <see cref="LogWriter"/> writes them in batches. When the writer
/// falls behind by <see cref="Capacity"/> lines, new ones are dropped and counted.
/// </summary>
public sealed class LogSink
{
    public const int Capacity = 20_000;

    private readonly Channel<LogRecord> _channel = Channel.CreateBounded<LogRecord>(new BoundedChannelOptions(Capacity)
    {
        // Wait: TryWrite then answers false when the channel is full (DropWrite would say true and drop the line unseen), so a dropped line is counted.
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
    });

    private long _dropped;

    public ChannelReader<LogRecord> Reader => _channel.Reader;

    /// <summary>Lines that did not fit while the writer was behind.</summary>
    public long Dropped => Interlocked.Read(ref _dropped);

    public void Write(LogRecord record)
    {
        if (!_channel.Writer.TryWrite(record))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    public void Complete() => _channel.Writer.TryComplete();
}

/// <summary>
/// The logger of the kept log (docs/ARCHITECTURE.md "Logging"): every line of every category that <see cref="LogLevels"/> lets through, without its secrets
/// (<see cref="LogRedactor"/>), with its scope (the request, the person, the app, the job, the engine; <see cref="LogScope"/>). The console keeps its own
/// logger; this one only fills the sink.
/// </summary>
[ProviderAlias("MatOS")]
public sealed class MatOSLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly LogSink _sink;
    private readonly LogLevels _levels;
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();

    public MatOSLoggerProvider(LogSink sink, LogLevels levels)
    {
        _sink = sink;
        _levels = levels;
    }

    public ILogger CreateLogger(string categoryName) => new MatOSLogger(categoryName, this);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) => _scopes = scopeProvider;

    public void Dispose()
    {
    }

    /// <summary>The logger's own work (the writer, the store) is not written into the log it writes: that would feed itself.</summary>
    internal static bool IsOwn(string category) => category.StartsWith("MatOS.Core.Logging", StringComparison.Ordinal);

    private sealed class MatOSLogger(string category, MatOSLoggerProvider provider) : ILogger
    {
        private readonly string _area = LogAreas.Of(category);
        private readonly bool _own = IsOwn(category);

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
            => provider._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => !_own && provider._levels.IsEnabled(category, logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var scope = new LogScope();
            provider._scopes.ForEachScope(static (value, s) => s.Read(value), scope);
            scope.Read(state);

            var message = formatter(state, exception);
            if (string.IsNullOrEmpty(message) && exception is not null)
            {
                message = exception.Message;
            }

            provider._sink.Write(new LogRecord
            {
                Time = DateTime.UtcNow,
                Level = logLevel,
                Area = _area,
                Category = category,
                EventId = eventId.Id,
                // Cut first: the redaction then never works on more than a line may keep (a path sent by anyone can be long).
                Message = LogRedactor.Redact(Cut(message, 8_000)),
                Exception = exception is null ? null : LogRedactor.Redact(Cut(exception.ToString(), 16_000)),
                RequestId = scope.RequestId,
                User = scope.User,
                App = scope.App,
                JobId = scope.JobId,
                Target = scope.Target,
            });
        }

        private static string Cut(string text, int max) => text.Length <= max ? text : text[..max] + " ...";
    }
}

/// <summary>
/// What a line's scopes and its own values say of where it happened. The names it reads: <c>RequestId</c> (ASP.NET Core's scope of a request),
/// <c>User</c>, <c>App</c> (also <c>AppSlug</c> and <c>Slug</c>), <c>JobId</c>, <c>Engine</c> and <c>Target</c>. The innermost scope wins, a value of the line itself over all.
/// </summary>
public sealed class LogScope
{
    public const string RequestIdKey = "RequestId";
    public const string UserKey = "User";
    public const string AppKey = "App";
    public const string JobIdKey = "JobId";
    public const string TargetKey = "Target";

    public string? RequestId { get; private set; }

    public string? User { get; private set; }

    public string? App { get; private set; }

    public long? JobId { get; private set; }

    public string? Target { get; private set; }

    /// <summary>Reads one scope or the values of a line (a list of pairs; anything else is ignored).</summary>
    public void Read(object? value)
    {
        if (value is not IEnumerable<KeyValuePair<string, object?>> pairs)
        {
            return;
        }

        foreach (var (key, item) in pairs)
        {
            if (item is null)
            {
                continue;
            }

            switch (key)
            {
                case RequestIdKey:
                    RequestId = Text(item);
                    break;
                case UserKey:
                    User = Text(item);
                    break;
                case AppKey or "AppSlug" or "Slug":
                    App = Text(item);
                    break;
                case JobIdKey:
                    JobId = item switch
                    {
                        long l => l,
                        int i => i,
                        _ => long.TryParse(Text(item), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : JobId,
                    };
                    break;
                case TargetKey or "Engine":
                    Target = Text(item);
                    break;
            }
        }
    }

    private static string? Text(object item)
    {
        var text = Convert.ToString(item, CultureInfo.InvariantCulture);
        return string.IsNullOrWhiteSpace(text) ? null : text.Length > 200 ? text[..200] : text;
    }
}
