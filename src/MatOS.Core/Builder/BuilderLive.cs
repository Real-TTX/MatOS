using System.Collections.Concurrent;
using System.Text;

namespace MatOS.Core.Builder;

/// <summary>
/// What the App Builder does now, per app, kept in memory while a job of the builder's lane runs (docs/ARCHITECTURE.md "The App Builder", "Live"): the step it is on,
/// the text the AI has written so far, and the switch that stops it. The page asks <c>GET /api/builder/{id}/live</c> and shows the AI at work; Stop cancels it.
/// A singleton: the jobs write, the requests read.
/// </summary>
public sealed class BuilderLive
{
    private readonly ConcurrentDictionary<long, LiveWork> _work = new();
    private readonly ConcurrentDictionary<long, long> _queued = new();
    private readonly ConcurrentDictionary<long, long> _appOfJob = new();
    private readonly ConcurrentQueue<long> _overOrder = new();
    private readonly ConcurrentDictionary<long, byte> _over = new();

    /// <summary>
    /// Notes the job queued for an app that has not started yet (Stop takes it off the queue). The lane may have run it already (the note comes a moment
    /// after the job was queued): a job that is over holds nothing.
    /// </summary>
    public void Queued(long appId, long jobId)
    {
        _queued[appId] = jobId;
        _appOfJob[jobId] = appId;
        if (_over.ContainsKey(jobId))
        {
            Release(jobId);
        }
    }

    /// <summary>The app a job of the builder's lane is for (from its queueing until <see cref="Release"/>), or null.</summary>
    public long? AppOf(long jobId) => _appOfJob.TryGetValue(jobId, out var app) ? app : null;

    /// <summary>The apps whose job waits for its turn.</summary>
    public IReadOnlyCollection<long> QueuedApps => _queued.Keys.ToList();

    /// <summary>
    /// A job is over (ended, cancelled from Activity, stopped at its time limit): it no longer holds its app (<see cref="IsQueued"/>), so the app is not
    /// engaged for good by a job that will never start.
    /// </summary>
    public void Release(long jobId)
    {
        if (_over.TryAdd(jobId, 0))
        {
            _overOrder.Enqueue(jobId);
            while (_overOrder.Count > 500 && _overOrder.TryDequeue(out var old))
            {
                _over.TryRemove(old, out _);
            }
        }

        if (_appOfJob.TryRemove(jobId, out var app))
        {
            _queued.TryRemove(new KeyValuePair<long, long>(app, jobId));
        }
    }

    /// <summary>Whether a job of the builder's lane waits for its turn for the app.</summary>
    public bool IsQueued(long appId) => _queued.ContainsKey(appId);

    /// <summary>The job queued for an app that has not started, taken (null when there is none).</summary>
    public long? TakeQueued(long appId) => _queued.TryRemove(appId, out var job) ? job : null;

    /// <summary>Marks the start of a job's work on an app (a version or an answer); the token of the job is linked to its Stop.</summary>
    public LiveWork Start(long appId, int? version, long? messageId, CancellationToken jobToken)
    {
        var work = new LiveWork(version, messageId, jobToken);
        _queued.TryRemove(appId, out _);
        _work[appId] = work;
        return work;
    }

    public LiveWork? Get(long appId) => _work.TryGetValue(appId, out var work) ? work : null;

    /// <summary>Ends the work (only this one: a newer one of the same app stays).</summary>
    public void End(long appId, LiveWork work)
    {
        _work.TryRemove(new KeyValuePair<long, LiveWork>(appId, work));
        work.Dispose();
    }

    /// <summary>Stops what runs for the app; false when nothing runs.</summary>
    public bool Stop(long appId)
    {
        if (Get(appId) is not { } work)
        {
            return false;
        }

        work.RequestStop();
        return true;
    }
}

/// <summary>One piece of live work: a version being written and built, or an answer being written.</summary>
public sealed class LiveWork : IDisposable
{
    private readonly CancellationTokenSource _stop;
    private readonly StringBuilder _text = new();
    private readonly object _gate = new();
    private string _phase = "Waiting";

    public LiveWork(int? version, long? messageId, CancellationToken jobToken)
    {
        Version = version;
        MessageId = messageId;
        _stop = CancellationTokenSource.CreateLinkedTokenSource(jobToken);
        Started = DateTime.UtcNow;
    }

    public int? Version { get; }

    public long? MessageId { get; }

    public DateTime Started { get; }

    /// <summary>The token of the work: cancelled by Stop or when the job is cancelled.</summary>
    public CancellationToken Token => _stop.Token;

    public bool StopRequested { get; private set; }

    /// <summary>Which attempt the AI is on (0 the first, then the fixes).</summary>
    public int Attempt { get; private set; }

    public string Phase
    {
        get { lock (_gate) { return _phase; } }
        set { lock (_gate) { _phase = value; } }
    }

    public void Append(string delta)
    {
        lock (_gate)
        {
            _text.Append(delta);
        }
    }

    /// <summary>A new answer of the AI begins (a fix): the text starts again.</summary>
    public void NewAttempt(int attempt)
    {
        lock (_gate)
        {
            _text.Clear();
            Attempt = attempt;
        }
    }

    public string Text
    {
        get { lock (_gate) { return _text.ToString(); } }
    }

    public int Length
    {
        get { lock (_gate) { return _text.Length; } }
    }

    public void RequestStop()
    {
        StopRequested = true;
        try
        {
            _stop.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // It ended meanwhile.
        }
    }

    public void Dispose() => _stop.Dispose();
}
