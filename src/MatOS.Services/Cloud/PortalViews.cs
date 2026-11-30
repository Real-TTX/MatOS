using System.Text.Json;
using MatOS.Services.Api;
using MatOS.Services.Configuration;
using MatOS.Services.Data;
using MatOS.Services.Instances;
using MatOS.Services.Tunnel;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace MatOS.Services.Cloud;

/// <summary>The last port check of an installation or a name, in the words of the portal.</summary>
public sealed record ReachView(string Text, string Tone, DateTime? CheckedAt, IReadOnlyList<PortResult> Ports);

/// <summary>An installation as the portal lists it: online or not, its route, its names.</summary>
public sealed record InstallationRowView(Installation Installation, bool Online, string Route, IReadOnlyList<Instance> Addresses, ReachView? Reach)
{
    public string StatusText => Online ? "Online" : "Offline";

    public string StatusTone => Online ? "ok" : "plain";
}

/// <summary>What the pages of the portal show, built from the rows and the live tunnels.</summary>
public static class PortalViews
{
    /// <summary>MatOS asks the cloud every ten minutes when it is linked: seen within this, it counts as online even without a tunnel.</summary>
    public static readonly TimeSpan OnlineFor = TimeSpan.FromMinutes(15);

    public static InstallationRowView Row(Installation installation, IEnumerable<Instance> all, TunnelRegistry registry, DateTime now)
    {
        var mine = all.Where(i => i.InstallationId == installation.Id).OrderBy(i => i.Name).ToList();
        var tunnel = mine.Any(i => registry.Get(i.Name) is not null);
        var online = tunnel || (installation.LastSeen is { } seen && now - seen < OnlineFor);
        var route = mine.Count == 0 ? "No free address"
            : tunnel ? "Tunnel"
            : mine.Any(i => i.Mode == InstanceMode.Direct) ? "Direct"
            : "Tunnel (not connected)";
        return new InstallationRowView(installation, online, route, mine, Reach(installation.LastPortCheck ?? mine.Select(i => i.LastPortCheck).FirstOrDefault(c => c is not null)));
    }

    /// <summary>The words of a port check: whether 80 and 443 answer from outside on IPv4 or IPv6, and whether MatOS (Caddy) answers.</summary>
    public static ReachView? Reach(string? json)
    {
        if (string.IsNullOrEmpty(json))
        {
            return null;
        }

        PortsResult? result;
        try
        {
            result = JsonSerializer.Deserialize<PortsResult>(json, PortsApi.Json);
        }
        catch (JsonException)
        {
            return null;
        }

        if (result is null)
        {
            return null;
        }

        static bool Open(PortResult? p) => p is not null && (p.Ipv4 == "open" || p.Ipv6 == "open");
        var http = result.Ports.FirstOrDefault(p => p.Port == 80);
        var https = result.Ports.FirstOrDefault(p => p.Port == 443);
        var (text, tone) = (Open(http), Open(https)) switch
        {
            (true, true) when https!.Web == "caddy" || http!.Web == "caddy" => ("Reachable directly: ports 80 and 443 answer, and MatOS answers on them.", "ok"),
            (true, true) => ("Ports 80 and 443 answer from outside, but not MatOS.", "warn"),
            (false, false) => ("Not reachable directly: the router forwards neither 80 nor 443. The tunnel works anyway.", "plain"),
            _ => ("Only one of the ports 80 and 443 answers from outside.", "warn"),
        };
        return new ReachView(text, tone, result.CheckedAt, result.Ports);
    }

    public static string Kind(Instance instance) => instance.DynDnsOnly ? "Router or script (DynDNS)" : "MatOS";

    public static string Address(Instance instance, ServicesOptions options) => $"{instance.Name}.{options.Zone}";

    /// <summary>The words of a refusal of the cloud (the codes of <see cref="CloudAddresses"/> and the API).</summary>
    public static string Words(string? code) => code switch
    {
        "address-limit" => "Your account holds as many addresses as it may. Give one back first.",
        "invalid" => "A name has 3 to 32 characters: letters, digits and hyphens, not at the start or the end.",
        "reserved" => "This name is reserved. Please pick another one.",
        "taken" => "This name is taken. Please pick another one.",
        "blocked-name" => "This name is blocked.",
        "blocked" => "Your account is blocked.",
        "too-many-registrations" => "Too many new names from your connection today. Please try again tomorrow.",
        "unknown-installation" => "That MatOS is not linked to your account.",
        "unknown-address" => "Your account has no such address.",
        "dyndns-only" => "A name for a router or a script cannot be used by a MatOS.",
        "not-dyndns" => "Only a name for a router or a script gets its key here; a MatOS gets its own when it uses the name.",
        "installation-limit" => "Your account has linked as many MatOS as it may. Unlink one first.",
        _ => "That did not work. Please try again.",
    };
}

/// <summary>A page of the portal after the sign-in: the account of the cookie, and the flash of a redirect.</summary>
public abstract class PortalPageModel : PageModel
{
    protected Account CurrentAccount { get; private set; } = default!;

    public Account Me => CurrentAccount;

    /// <summary>Loads the signed-in account; false when the session ended meanwhile (the page answers with the sign-in).</summary>
    protected async Task<bool> LoadAccountAsync(CloudAccounts accounts)
    {
        if (User.AccountId() is not { } id || await accounts.FindAsync(id, HttpContext.RequestAborted) is not { } account)
        {
            return false;
        }

        CurrentAccount = account;
        return true;
    }

    protected void Flash(string message, bool error = false)
    {
        TempData["StatusMessage"] = message;
        TempData["IsError"] = error;
    }
}
