using System.Security.Claims;
using MatOS.Core.Entities;
using MatOS.Core.Nodes;

namespace MatOS.Core.Mcp;

/// <summary>
/// The rules of the MCP tools (docs/ARCHITECTURE.md "MCP"), the same as the pages': an administrator does everything, a user only reads the apps they may use.
/// A tool that removes or overwrites data runs only with <c>confirm: true</c>. Pure: each rule answers the problem in plain words, or null, and the tools
/// (MatOS.Web/Mcp/MatOSTools.cs) turn a problem into an error of the tool.
/// </summary>
public static class McpRules
{
    public const string AdminOnly = "This needs an administrator of MatOS: the token acts as a person with the role User, who can only look at the apps they may use.";

    public const string NoPerson = "The token does not stand for a person of MatOS.";

    /// <summary>
    /// The claim of a caller that asks a person itself before every tool that says <c>destructiveHint</c> (the provider of <c>ai.tools</c>, MatAi): its value is the
    /// app. MatAi's approval is the person's agreement, so <see cref="ConfirmProblem"/> asks no second time.
    /// </summary>
    public const string ApprovingCallerClaim = "matos:ai-tools";

    /// <summary>The role the caller acts with (Anonymous when not signed in).</summary>
    public static UserRole RoleOf(ClaimsPrincipal user)
        => user.Identity?.IsAuthenticated == true && Enum.TryParse<UserRole>(user.FindFirst(ClaimTypes.Role)?.Value, out var role) ? role : UserRole.Anonymous;

    /// <summary>Null when the caller is an administrator.</summary>
    public static string? AdminProblem(ClaimsPrincipal user) => RoleOf(user) == UserRole.Admin ? null : AdminOnly;

    /// <summary>Null when the caller is a person (User or Admin).</summary>
    public static string? PersonProblem(ClaimsPrincipal user) => RoleOf(user) is UserRole.User or UserRole.Admin ? null : NoPerson;

    /// <summary>Null when <paramref name="confirm"/> is true; <paramref name="what"/> says what the tool does ("removes Nextcloud (its data stays)").</summary>
    public static string? ConfirmProblem(bool confirm, string what)
        => confirm ? null : $"This {what}. Ask the person first, then call the tool again with confirm set to true.";

    /// <summary>As <see cref="ConfirmProblem(bool, string)"/>, and null for a caller whose own approval comes first (<see cref="ApprovingCallerClaim"/>).</summary>
    public static string? ConfirmProblem(ClaimsPrincipal user, bool confirm, string what)
        => ApprovesItself(user) ? null : ConfirmProblem(confirm, what);

    /// <summary>True for the caller of <c>ai.tools</c>: a person approved the call in that app before it came here.</summary>
    public static bool ApprovesItself(ClaimsPrincipal user) => user.Identity?.IsAuthenticated == true && user.HasClaim(c => c.Type == ApprovingCallerClaim);

    /// <summary>The job of a lifecycle command (start, stop, restart, as the buttons of the page of an app), or null for another word.</summary>
    public static JobKind? LifecycleKind(string command) => command switch
    {
        "start" => JobKind.Start,
        "stop" => JobKind.Stop,
        "restart" => JobKind.Restart,
        _ => null,
    };

    /// <summary>An engine stays (it is a part of MatOS): only a failed install of it can be removed to start over, as on the page Uninstall.</summary>
    public static bool CannotUninstall(InstalledApp app) => app.IsCore && app.Lifecycle != AppLifecycle.Failed;

    /// <summary>The size of a page of a list: <paramref name="limit"/> between 1 and <paramref name="max"/>, <paramref name="fallback"/> when not given.</summary>
    public static int Limit(int? limit, int fallback, int max) => Math.Clamp(limit ?? fallback, 1, max);

    /// <summary>
    /// The node a tool names (docs/ARCHITECTURE.md "Nodes"): its id or its name as Settings, Nodes and <c>list_nodes</c> show them (case does not matter), and
    /// <c>This machine</c> (or <c>local</c>) for this machine. Null when there is none of that.
    /// </summary>
    public static NodeInfo? FindNode(IReadOnlyList<NodeInfo> nodes, string? key)
    {
        var k = key?.Trim() ?? string.Empty;
        if (k.Length == 0)
        {
            return null;
        }

        if (k.Equals(NodeService.ThisMachine, StringComparison.OrdinalIgnoreCase) || k.Equals("local", StringComparison.OrdinalIgnoreCase))
        {
            return nodes.FirstOrDefault(n => n.IsLocal);
        }

        return (long.TryParse(k, out var id) ? nodes.FirstOrDefault(n => n.Id == id) : null)
            ?? nodes.FirstOrDefault(n => n.Name.Equals(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Why an app cannot go to <paramref name="node"/> now (the tool named <paramref name="key"/>), or null: no such node, switched off, or not online.</summary>
    public static string? NodeProblem(NodeInfo? node, string? key)
        => node is null ? $"There is no node '{key?.Trim()}'. list_nodes names them (or say \"{NodeService.ThisMachine}\")."
            : node.IsLocal ? null
            : !node.Enabled ? $"{node.Name} is switched off in MatDock."
            : !node.IsOnline ? $"{node.Name} is not online ({node.StatusText}). Test its connection under Settings, Nodes, then try again."
            : null;
}
