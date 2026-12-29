using System.Text.RegularExpressions;
using MatOS.Core.Docker;
using MatOS.Core.Engines;
using MatOS.Core.Nodes;
using MatOS.Core.Tasks;
using MatOS.Core.Volumes;
using MatOS.Web.Support;

namespace MatOS.Web.Infrastructure;

/// <summary>The Task Manager for the app on a phone: the computer, what runs on it and what each uses, restarting, stopping and starting, the log of a container.</summary>
public static partial class AppApi
{
    private const int LogLines = 300;

    private static void MapTasks(RouteGroupBuilder admin)
    {
        admin.MapGet("/tasks", async (long? node, TaskManagerService tasks, NodeService nodes, CancellationToken ct) =>
        {
            var computers = FileGroups.Computers(await nodes.ChoicesAsync(ct), node);
            // a number MatDock does not know is this computer, as on the page
            var known = computers.Any(c => c.Node == node) ? node : null;
            var snapshot = await tasks.ReadAsync(ct, known);
            return Answer(new
            {
                computers = computers.Select(c => new { node = c.Node, name = c.Name, online = c.Online, status = c.Status, current = c.Current }),
                measured = snapshot.Measured,
                problem = snapshot.Error,
                running = snapshot.Running,
                total = snapshot.Total,
                host = snapshot.Host is { } h
                    ? new { cores = h.Cores, cpuPercent = h.CpuPercent, memoryTotal = h.MemoryTotal, memoryUsed = h.MemoryUsed, memoryPercent = h.MemoryPercent, diskTotal = h.DiskTotal, diskUsed = h.DiskUsed, diskPercent = h.DiskPercent, uptimeSeconds = h.UptimeSeconds }
                    : null,
                points = snapshot.Points.Select(p => new { at = Utc(p.AtUtc), cpu = p.Cpu, memory = p.Memory, net = p.Net, disk = p.Disk }),
                groups = snapshot.Groups.Select(g => new
                {
                    id = g.Key,
                    name = g.Name,
                    section = g.Section.ToString().ToLowerInvariant(),
                    app = g.App?.Id,
                    state = TaskView.StateOf(g),
                    running = g.Running,
                    total = g.Total,
                    cpu = g.Cpu,
                    memory = g.MemoryBytes,
                    memoryPercent = g.MemoryPercent,
                    net = g.Net,
                    disk = g.Disk,
                    commands = g.App is null ? [] : TaskCommands.Offered(g.Actions, g.Running > 0, g.Running == g.Total),
                    containers = g.Rows.Select(r => new
                    {
                        id = r.Key,
                        name = r.Container.Name,
                        service = r.Container.Service,
                        image = r.Container.Image,
                        running = r.IsRunning,
                        status = ContainerStatusText.Plain(r.Container.Status),
                        cpu = r.Task.CpuPercent,
                        memory = r.Task.MemoryBytes,
                        net = r.Rate.Net,
                        disk = r.Rate.Disk,
                        commands = TaskCommands.Offered(r.Actions, r.IsRunning, r.IsRunning),
                    }),
                }),
            });
        });

        admin.MapPost("/tasks/{what:regex(^(app|container)$)}/{verb:regex(^(start|stop|restart)$)}", async (string what, string verb, string? id, long? node, TaskCommands commands, CancellationToken ct) =>
        {
            var result = what == "app" ? await commands.GroupAsync(id, verb, node, ct) : await commands.ContainerAsync(id, verb, node, ct);
            return result.Problem is { } problem ? Problem(StatusCodes.Status409Conflict, problem) : Answer(new { job = result.Job });
        });

        admin.MapGet("/tasks/log", async (string? name, long? node, RuntimeReader runtime, CancellationToken ct) =>
        {
            // The name of a container as Docker allows it: nothing else is passed on.
            if (name is null || !ContainerName().IsMatch(name))
            {
                return Problem(StatusCodes.Status404NotFound, "This container is not there any more.");
            }

            try
            {
                return Answer(new { text = await runtime.GetLogsAsync(name, LogLines, ct, node) });
            }
            catch (Exception ex) when (ex is InvalidOperationException or HttpRequestException)
            {
                return Problem(StatusCodes.Status502BadGateway, Said(ex));
            }
        });
    }

    [GeneratedRegex("^[a-zA-Z0-9][a-zA-Z0-9_.-]{0,254}$")]
    private static partial Regex ContainerName();
}
