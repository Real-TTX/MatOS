using System.Collections.Concurrent;
using System.Text;

namespace MatOS.Core.Jobs;

/// <summary>What a running job sees: a scoped service provider, a cancellation token and a way to write its log.</summary>
public sealed class JobContext
{
    private readonly JobLogStore _logs;

    public JobContext(long jobId, string? appSlug, IServiceProvider services, JobLogStore logs, CancellationToken cancellation)
    {
        JobId = jobId;
        AppSlug = appSlug;
        Services = services;
        Cancellation = cancellation;
        _logs = logs;
    }

    public long JobId { get; }

    public string? AppSlug { get; }

    public IServiceProvider Services { get; }

    public CancellationToken Cancellation { get; }

    /// <summary>Appends one line to the job's log (visible live in the UI), without its secrets (<see cref="Logging.LogRedactor"/>).</summary>
    public void Log(string line) => _logs.Append(JobId, line);
}

/// <summary>
/// The live log of the running jobs. A job's log is kept in memory while it runs (the UI polls it) and written to the
/// database every few seconds and when the job ends.
/// </summary>
public sealed class JobLogStore
{
    private readonly ConcurrentDictionary<long, StringBuilder> _logs = new();
    private readonly ConcurrentDictionary<long, DateTime> _written = new();

    /// <summary>
    /// Appends a line to a job whose log is live (<see cref="Start"/>). A line of a job that is over is dropped: the work of a job the worker left behind
    /// (it did not stop when it was cancelled) must not bring its log back.
    /// </summary>
    public void Append(long jobId, string line)
    {
        if (!_logs.TryGetValue(jobId, out var builder))
        {
            return;
        }

        lock (builder)
        {
            builder.Append(Logging.LogRedactor.Redact(line.TrimEnd('\r', '\n'))).Append('\n');

            // (under the lock Remove takes too: a job removed in the meantime gets no entry back)
            if (_logs.TryGetValue(jobId, out var current) && ReferenceEquals(current, builder))
            {
                _written[jobId] = DateTime.UtcNow;
            }
        }
    }

    public bool IsLive(long jobId) => _logs.ContainsKey(jobId);

    /// <summary>When the job last wrote a line (UTC), while it runs; null before its first line. Activity shows it, so a job that hangs is seen.</summary>
    public DateTime? LastWrite(long jobId) => _written.TryGetValue(jobId, out var at) ? at : null;

    /// <summary>The log from <paramref name="offset"/> on, and the offset to ask for next time.</summary>
    public (string Text, int Offset)? Read(long jobId, int offset)
    {
        if (!_logs.TryGetValue(jobId, out var builder))
        {
            return null;
        }

        lock (builder)
        {
            var from = Math.Clamp(offset, 0, builder.Length);
            return (builder.ToString(from, builder.Length - from), builder.Length);
        }
    }

    public string Snapshot(long jobId)
    {
        if (!_logs.TryGetValue(jobId, out var builder))
        {
            return string.Empty;
        }

        lock (builder)
        {
            return builder.ToString();
        }
    }

    public void Remove(long jobId)
    {
        if (_logs.TryRemove(jobId, out var builder))
        {
            lock (builder)
            {
                _written.TryRemove(jobId, out _);
            }
        }
        else
        {
            _written.TryRemove(jobId, out _);
        }
    }

    public void Start(long jobId) => _logs.TryAdd(jobId, new StringBuilder());
}
