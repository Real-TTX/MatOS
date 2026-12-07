namespace MatOS.Core.Updates;

/// <summary>What one job of several updates takes: its apps (in order), the nodes whose operating system it updates, and whether this computer and MatOS are among them.</summary>
public sealed record UpdateBatch(IReadOnlyList<long> Apps, bool Host = false, bool Self = false, IReadOnlyList<long>? Nodes = null)
{
    /// <summary>The nodes it updates (none when not said).</summary>
    public IReadOnlyList<long> NodeIds => Nodes ?? [];
}

/// <summary>
/// The parts of the update jobs that wait or run (*Update selected*, *Update all*, the night), by the id of the job, so Settings, Updates shows every app of such a
/// job as in line and offers none of it a second time (docs/ARCHITECTURE.md "Settings, Updates"). A singleton in memory, as the queue of the jobs is: a job that
/// did not run when MatOS restarted does not run any more either. The page asks only for the jobs that wait or run, so an entry of a job that ended is never read.
/// </summary>
public sealed class UpdateBatches
{
    private const int Keep = 64;
    private readonly object _gate = new();
    private readonly Dictionary<long, UpdateBatch> _batches = [];

    public void Set(long jobId, UpdateBatch batch)
    {
        lock (_gate)
        {
            _batches[jobId] = batch;
            // only the newest are kept: those of jobs that ended are never asked for again
            foreach (var old in _batches.Keys.OrderByDescending(k => k).Skip(Keep).ToList())
            {
                _batches.Remove(old);
            }
        }
    }

    public UpdateBatch? Get(long jobId)
    {
        lock (_gate)
        {
            return _batches.GetValueOrDefault(jobId);
        }
    }
}
