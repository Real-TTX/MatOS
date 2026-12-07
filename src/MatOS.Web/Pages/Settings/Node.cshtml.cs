using MatOS.Web.Infrastructure;
using MatOS.Web.Support;
using MatOS.Core.Logging;
using MatOS.Core.Apps;
using MatOS.Core.Data;
using MatOS.Core.Entities;
using MatOS.Core.Jobs;
using MatOS.Core.Nodes;
using MatOS.Core.Updates;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;

namespace MatOS.Web.Pages.Settings;

/// <summary>
/// One node (docs/ARCHITECTURE.md "Nodes"): its state, the public key to put on the VM with the line that does it, its apps, the updates of its operating system
/// (<see cref="HostBlock"/>: Check now, Install updates, Restart…, as on Settings, Updates; docs/ARCHITECTURE.md "The updates of this computer"), and testing the
/// connection, a new key and removing it (only a node MatOS added, and only without apps).
/// </summary>
public class NodeModel : PageModel
{
    private readonly NodeService _nodes;
    private readonly AppService _apps;
    private readonly HostUpdateService _host;
    private readonly HostRestartService _restart;
    private readonly JobService _jobs;
    private readonly MatOSDbContext _db;

    public NodeModel(NodeService nodes, AppService apps, HostUpdateService host, HostRestartService restart, JobService jobs, MatOSDbContext db)
    {
        _nodes = nodes;
        _apps = apps;
        _host = host;
        _restart = restart;
        _jobs = jobs;
        _db = db;
    }

    public NodeInfo Node { get; private set; } = default!;

    public IReadOnlyList<InstalledApp> Apps { get; private set; } = [];

    /// <summary>The updates of the node's operating system (null for this machine: Settings, Updates has them).</summary>
    public HostBlock? Updates { get; private set; }

    /// <summary>The answer of the last test, shown once.</summary>
    public string? TestMessage { get; private set; }

    public bool TestOk { get; private set; }

    [TempData] public string? StatusMessage { get; set; }

    [TempData] public bool IsError { get; set; }

    /// <summary>*Restart…* met tasks that wait or run: the question whether to restart anyway, naming them.</summary>
    [TempData] public string? RestartAsk { get; set; }

    /// <summary>The tasks the question named (their ids): Restart anyway sends them back.</summary>
    [TempData] public string? RestartSeen { get; set; }

    public async Task<IActionResult> OnGetAsync(long id)
        => await LoadAsync(id) ? Page() : NotFound();

    public async Task<IActionResult> OnPostTestAsync(long id)
    {
        if (!await LoadAsync(id) || Node.IsLocal)
        {
            return NotFound();
        }

        try
        {
            (TestOk, TestMessage) = await _nodes.TestAsync(id, HttpContext.RequestAborted);
        }
        catch (InvalidOperationException ex)
        {
            (TestOk, TestMessage) = (false, ex.Message);
        }

        await LoadAsync(id);
        return Page();
    }

    public async Task<IActionResult> OnPostKeyAsync(long id)
    {
        if (!await LoadAsync(id) || Node.IsLocal)
        {
            return NotFound();
        }

        try
        {
            await _nodes.NewKeyAsync(id, HttpContext.RequestAborted);
            this.Audit("node.key", Node.Name);
            StatusMessage = "MatDock made a new key. Put it on the VM, then test the connection.";
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = "No new key: " + ex.Message;
            IsError = true;
        }

        return RedirectToPage(new { id });
    }

    public async Task<IActionResult> OnPostRemoveAsync(long id)
    {
        if (!await LoadAsync(id) || Node.IsLocal)
        {
            return NotFound();
        }

        try
        {
            await _nodes.RemoveAsync(id, HttpContext.RequestAborted);
            this.Audit("node.remove", Node.Name);
            StatusMessage = $"{Node.Name} was removed. Its key may still be in the authorized keys on the VM: remove it there.";
            return RedirectToPage("/Settings/Nodes");
        }
        catch (InvalidOperationException ex)
        {
            StatusMessage = $"{Node.Name} was not removed: {ex.Message}";
            IsError = true;
            return RedirectToPage(new { id });
        }
    }

    // ------------------------------------------------------------------ the updates of its operating system (Shared/_HostBlock posts here with node=<id>)

    public async Task<IActionResult> OnPostHostCheckAsync(long node)
    {
        if (!await LoadAsync(node) || Updates is not { } block)
        {
            return NotFound();
        }

        if (block.Busy || block.State.Reach != HostReach.Ok || !block.State.Supported)
        {
            Say(block.Busy ? $"Something runs on {Node.Name} already; wait for it." : $"MatOS cannot look at the updates of {Node.Name} right now.", true);
        }
        else
        {
            await _jobs.EnqueueAsync(JobKind.Update, HostUpdateService.CheckTitleOf(block.Target), null, HostUpdateService.CheckJob(block.Node), HttpContext.RequestAborted);
            Say($"Looking for updates of {Node.Name}; this can take a minute.", false);
        }

        return RedirectToPage(null, null, new { id = node }, block.ElementId);
    }

    public async Task<IActionResult> OnPostHostInstallAsync(long node)
    {
        if (!await LoadAsync(node) || Updates is not { } block)
        {
            return NotFound();
        }

        if (block.Busy || !block.State.Manageable)
        {
            Say(block.Busy ? $"Something runs on {Node.Name} already; wait for it." : $"MatOS cannot install the updates of {Node.Name} right now.", true);
        }
        else
        {
            await _jobs.EnqueueAsync(JobKind.Update, HostUpdateService.InstallTitleOf(block.Target), null, HostUpdateService.InstallJob(block.Node), HttpContext.RequestAborted);
            Say($"Installing the updates of {Node.Name}.", false);
        }

        return RedirectToPage(null, null, new { id = node }, block.ElementId);
    }

    /// <summary>*Restart &lt;node&gt;…*: the rules of Settings, Updates (Core/Updates/HostRestart.cs); a node never locks the update screen.</summary>
    public async Task<IActionResult> OnPostHostRestartAsync(long node, string? seen)
    {
        if (!await LoadAsync(node) || Updates is not { } block)
        {
            return NotFound();
        }

        var answer = await _restart.RestartAsync(HostRestartRules.ParseSeen(seen), HttpContext.RequestAborted, block.Node);
        switch (answer.Outcome)
        {
            case HostRestartOutcome.Started:
                Say(answer.Message, false);
                break;
            case HostRestartOutcome.AskFirst:
                RestartAsk = answer.Message;
                RestartSeen = HostRestartRules.SeenValue(answer.Jobs);
                break;
            default:
                Say(answer.Outcome == HostRestartOutcome.Refused ? $"Not restarted: {answer.Message}" : answer.Message, true);
                break;
        }

        return RedirectToPage(null, null, new { id = node }, block.ElementId);
    }

    private void Say(string message, bool error)
    {
        StatusMessage = message;
        IsError = error;
    }

    private async Task<bool> LoadAsync(long id)
    {
        var ct = HttpContext.RequestAborted;
        if ((await _nodes.ListAsync(ct, fresh: true)).FirstOrDefault(n => n.Id == id) is not { } node)
        {
            return false;
        }

        Node = node;
        Apps = (await _apps.ListAsync(ct)).Where(a => a.NodeId == node.AppNodeId).ToList();
        if (!node.IsLocal)
        {
            // Its operating system: read now (an offline node is not asked), with what runs for it.
            var target = HostTarget.Of(node);
            var state = await _host.ReadAsync(target, ct);
            var active = await _db.Jobs.AsNoTracking()
                .Where(j => j.Kind == JobKind.Update && (j.Status == JobStatus.Queued || j.Status == JobStatus.Running))
                .OrderByDescending(j => j.Id).ToListAsync(ct);
            var installTitle = HostUpdateService.InstallTitleOf(target);
            var last = await _db.Jobs.AsNoTracking().Where(j => j.Title == installTitle && j.Status != JobStatus.Queued && j.Status != JobStatus.Running)
                .OrderByDescending(j => j.Id).FirstOrDefaultAsync(ct);
            Updates = HostBlock.Build(target, state, active, false, false, last, Apps.Select(a => a.Name).Order(StringComparer.OrdinalIgnoreCase).ToList(), _host.Simulated,
                DateTime.UtcNow);
            Updates.AlwaysOpen = true;
            Updates.Live = Updates.Busy ? "3000" : null;
        }

        return true;
    }
}
