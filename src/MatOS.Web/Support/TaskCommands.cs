using MatOS.Core.Apps;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Tasks;

namespace MatOS.Web.Support;

/// <summary>
/// Restarting, stopping and starting from the Task Manager, the same for the page (<c>/Tasks</c>) and the app on a phone (<c>/api/apps/v1/tasks</c>): an app as an app
/// (its stack), a container on its own, each as a job, and only what the Task Manager offers for it.
/// </summary>
public sealed class TaskCommands(TaskManagerService tasks, AppService apps, JobService jobs)
{
    public static readonly string[] Verbs = ["start", "stop", "restart"];

    /// <summary>What can be done to a group or a container now: restart and stop for what runs, start for what does not.</summary>
    public static IReadOnlyList<string> Offered(TaskActions actions, bool running, bool all)
        => Verbs.Where(verb => verb switch
        {
            "start" => actions.HasFlag(TaskActions.StopStart) && !all,
            "stop" => actions.HasFlag(TaskActions.StopStart) && running,
            _ => actions.HasFlag(TaskActions.Restart) && running,
        }).ToList();

    /// <summary>Whether a request is allowed: as <see cref="Offered"/>, and starting what runs already does no harm.</summary>
    public static bool Allowed(TaskActions actions, string verb, bool running)
        => Verbs.Contains(verb) && verb switch
        {
            "restart" => actions.HasFlag(TaskActions.Restart) && running,
            "stop" => actions.HasFlag(TaskActions.StopStart) && running,
            _ => actions.HasFlag(TaskActions.StopStart),
        };

    /// <summary>An app with all of its containers, by the key of its group.</summary>
    public async Task<TaskCommandResult> GroupAsync(string? key, string verb, long? node, CancellationToken ct)
    {
        var snapshot = await tasks.ReadAsync(ct, node);
        var group = snapshot.Groups.FirstOrDefault(g => g.Key == key);
        if (group?.App is not { } target || !Allowed(group.Actions, verb, group.Running > 0) || await apps.GetAsync(target.Id, ct) is not { } app)
        {
            return Refused(snapshot);
        }

        var kind = Kind(verb);
        return new TaskCommandResult(await jobs.EnqueueAsync(kind, $"{kind} {app.Name}", app, AppJobs.Lifecycle(app.Id, verb), ct), app.Name, null);
    }

    /// <summary>One container, by its key: MatDock does it, in a job.</summary>
    public async Task<TaskCommandResult> ContainerAsync(string? key, string verb, long? node, CancellationToken ct)
    {
        var snapshot = await tasks.ReadAsync(ct, node);
        var (group, row) = snapshot.Groups.SelectMany(g => g.Rows.Select(r => (g, r))).FirstOrDefault(p => p.r.Key == key);
        if (row is null || !Allowed(row.Actions, verb, row.IsRunning))
        {
            return Refused(snapshot);
        }

        var app = group.App is { } owner ? await apps.GetAsync(owner.Id, ct) : null;
        var kind = Kind(verb);
        var name = row.Container.Name;
        return new TaskCommandResult(await jobs.EnqueueAsync(kind, $"{kind} {name}", app, AppJobs.ContainerAction(name, verb, snapshot.Node), ct), name, null);
    }

    private static TaskCommandResult Refused(TaskSnapshot snapshot)
        => new(0, string.Empty, snapshot.Measured ? "This cannot be changed here." : "MatDock does not answer, so nothing can be changed right now.");

    private static JobKind Kind(string verb) => verb switch { "start" => JobKind.Start, "stop" => JobKind.Stop, _ => JobKind.Restart };
}

/// <summary>The job of a command and what it is about, or why it was refused.</summary>
public sealed record TaskCommandResult(long Job, string Name, string? Problem);
