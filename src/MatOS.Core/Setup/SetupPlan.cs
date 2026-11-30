using System.Text.RegularExpressions;
using MatOS.Core.Catalog;
using MatOS.Core.Configuration;
using MatOS.Core.Engines;
using MatOS.Core.Integrations;

namespace MatOS.Core.Setup;

/// <summary>How the person reaches their apps (the third step of the first start, <c>/Setup/Choose</c>).</summary>
public static class Reach
{
    /// <summary>A free address of the address service, <c>&lt;name&gt;.my.mattiverse.de</c> (recommended): from anywhere, HTTPS, no router setting.</summary>
    public const string Free = "free";

    /// <summary>The person's own domain, with the account of its DNS provider.</summary>
    public const string Domain = "domain";

    /// <summary>Only at home: no address, every app on a port of this machine.</summary>
    public const string Home = "home";

    public static readonly IReadOnlyList<string> All = [Free, Domain, Home];
}

/// <summary>The certificates of an own domain with a DNS account (<see cref="Configuration.SystemConfig.Certificates"/>, the certificate card of the first start).</summary>
public static class CertificateMode
{
    /// <summary>One certificate for all apps (<c>*.domain</c>, through the DNS challenge with the account of the DNS provider): the default.</summary>
    public const string Wildcard = "wildcard";

    /// <summary>A certificate for each app (its own name in the certificate, every app asks Let's Encrypt itself).</summary>
    public const string PerApp = "perapp";

    /// <summary>The stored value of a form's answer: <see cref="PerApp"/> when it says so, else <see cref="Wildcard"/>.</summary>
    public static string Normalize(string? mode) => string.Equals(mode?.Trim(), PerApp, StringComparison.OrdinalIgnoreCase) ? PerApp : Wildcard;
}

/// <summary>
/// What the person chose in the first start: the way to the apps and, for an own domain, its DNS account, the internet address and the certificates. The
/// engines follow from it (<see cref="Engines"/>, <see cref="SetupPlan.EnginesFor"/>).
/// </summary>
/// <param name="Reach">One of <see cref="Setup.Reach"/>.</param>
/// <param name="Name">The name of the free address (<see cref="Reach.Free"/>).</param>
/// <param name="BaseDomain">The own domain (<see cref="Reach.Domain"/>).</param>
/// <param name="PublicHost">The address of this machine (Advanced); empty: the one of the browser.</param>
/// <param name="Ip">An own domain with a DNS account: where its records point (<see cref="DnsIp"/>); null without a DNS account (no records are written).</param>
/// <param name="RoutePolicy">An own domain: how it is reached from outside (<see cref="DomainRoute"/>: MatOS chooses, or only through the router).</param>
/// <param name="Provider">An own domain: the id of its DNS provider (<see cref="DnsProviders"/>), or <see cref="SetupPlan.ManualDns"/> for records made by hand.</param>
/// <param name="IpMode">An own domain with a DNS provider: the answer to "fixed IP?" (<see cref="DnsIp.Dynamic"/>, <see cref="DnsIp.Unsure"/> or <see cref="DnsIp.Fixed"/>).</param>
/// <param name="Certificates">An own domain with a DNS provider: one certificate for all apps or one each (<see cref="CertificateMode"/>).</param>
public sealed record SetupChoices(
    string Reach,
    string? Name,
    string? BaseDomain,
    string? PublicHost,
    DnsIp? Ip = null,
    string RoutePolicy = DomainRoute.Auto,
    string? Provider = null,
    string IpMode = DnsIp.Unsure,
    string Certificates = CertificateMode.Wildcard)
{
    /// <summary>The engines that follow from the answers, in the order they are installed (<see cref="SetupPlan.EnginesFor"/>).</summary>
    public IReadOnlyList<string> Engines => SetupPlan.EnginesFor(Reach, Provider, IpMode);
}

/// <summary>A record the person creates at the DNS provider of an own domain (records by hand or a fixed IP: nothing writes them, <see cref="SetupPlan.RecordsFor"/>).</summary>
/// <param name="Name">The host, like <c>matos.example.com</c> or <c>*.example.com</c>.</param>
/// <param name="Type"><c>A</c>, <c>AAAA</c> or <c>CNAME</c>.</param>
/// <param name="Value">Where it points (empty while it is not known).</param>
/// <param name="Optional">Only when the server has a fixed IPv6 address (the <c>AAAA</c> records).</param>
public sealed record DnsRecordHint(string Name, string Type, string Value, bool Optional)
{
    /// <summary>The one sentence of its row.</summary>
    public string Sentence => Optional ? "Only when your server has a fixed IPv6 address." : "Create this entry at your DNS provider.";
}

/// <summary>A problem of the choices: the field it belongs to (empty: the whole form) and what to do, in plain words.</summary>
public sealed record SetupProblem(string Field, string Message);

/// <summary>One line of the progress screen, planned before its job exists.</summary>
public sealed record PlannedStep(string Key, string Kind, string Label, string? CatalogId);

/// <summary>
/// The rules of the first start without any side effect (docs/ARCHITECTURE.md "The first start"): the plain names of the engines, which engines follow from the
/// answers, whether the choices fit together, and the steps "Set up MatOS" queues, in their order.
/// </summary>
public static partial class SetupPlan
{
    public const string EngineKind = "engine";
    public const string AppKind = "app";
    public const string AddressKind = "address";
    public const string ConnectKind = "connect";
    public const string SignInKind = "signin";
    public const string DnsKind = "dns";
    public const string ReachKind = "reach";

    /// <summary>The answer "I make the records myself" of the DNS provider of an own domain: no DNS account, the person creates the records (<see cref="RecordsFor"/>).</summary>
    public const string ManualDns = "manual";

    /// <summary>The key of the step that writes the DNS records of an own domain.</summary>
    public const string DnsKey = "dns";

    /// <summary>The key of the step that checks whether the apps can be reached from the internet (and picks the way in).</summary>
    public const string ReachKey = "reach";

    /// <summary>The line of <see cref="ReachKey"/>.</summary>
    public const string ReachLabel = "Checking whether your apps can be reached from the internet";

    /// <summary>The key of the step of the free address.</summary>
    public const string AddressKey = "address";

    /// <summary>The key of the step that connects engines that were there before the first start.</summary>
    public const string ConnectKey = "connect";

    /// <summary>The key of the step that makes sure MatIdentity knows the person who set up MatOS (<c>OwnerHandover</c>).</summary>
    public const string SignInKey = "signin";

    /// <summary>The kind of the last line: MatOS answers where the person opens it (<c>AppJobs.CheckSelf</c>).</summary>
    public const string SelfCheckKind = "selfcheck";

    /// <summary>The key of <see cref="SelfCheckKind"/>.</summary>
    public const string SelfCheckKey = "selfcheck";

    /// <summary>The line of <see cref="SelfCheckKey"/>: at its address, or on the network at home.</summary>
    public static string SelfCheckLabel(string? reach) => reach == Reach.Home
        ? "Checking that MatOS answers on your home network"
        : "Checking that MatOS answers at its address";

    /// <summary>The key of the line that installs an engine.</summary>
    public static string EngineKey(string catalogId) => $"{EngineKind}:{catalogId}";

    /// <summary>
    /// The lines a line runs on, by key: an engine other than MatDock and an app need MatDock; connecting needs every engine; the sign-in needs MatIdentity;
    /// the records need Matddns; the free address, the check of the reachability and the self check need Matcad, and the self check also the connection, the
    /// free address and the records (it can pass only once they are there, and "Try again" of one of them puts it behind).
    /// The caller keeps only the keys that are part of the run.
    /// </summary>
    public static IReadOnlyList<string> NeedsOf(string key, string kind)
    {
        var matdock = EngineKey(EngineIds.MatDock);
        var matcad = EngineKey(EngineIds.Matcad);
        return kind switch
        {
            EngineKind => key == matdock ? [] : [matdock],
            AppKind => [matdock],
            ConnectKind => EngineIds.All.Select(EngineKey).ToList(),
            SignInKind => [EngineKey(EngineIds.MatIdentity)],
            DnsKind => [EngineKey(EngineIds.Matddns)],
            AddressKind or ReachKind => [matcad],
            SelfCheckKind => [matcad, ConnectKey, AddressKey, DnsKey],
            _ => [],
        };
    }

    /// <summary>
    /// The way to the apps is confirmed and the whole run is queued (phase 2, or a run stored before the phases existed). A run in phase 1 (only the first
    /// engines; also after a problem with the answers, such as a name that was taken) leaves the person on the screen of the choices.
    /// </summary>
    public static bool Continued(SetupRun? run) => run is { Phase: >= 2 };

    /// <summary>
    /// The catalog id of MatAi, the AI of the apps (it provides <c>ai.openai</c>). The first start installs it like MatSMTP, but as an app, not an engine:
    /// nothing of MatOS needs it, and an administrator may remove it (docs/ARCHITECTURE.md "The first start").
    /// </summary>
    public const string MatAi = "matai";

    /// <summary>The apps the first start installs besides the engines, in their order, while their catalog entry installs (<see cref="StartAppsOf"/>).</summary>
    public static readonly IReadOnlyList<string> StartApps = [MatAi];

    /// <summary>
    /// An app the first start installs by itself: one the catalog has, in a state that installs (integrated, beta or alpha: the rule of the first-apps picker
    /// before it). A preview is only announced (<c>AppService</c> refuses it, so its line could only fail, and Try again the same way), and the first start
    /// does not bring a third-party app on its own.
    /// </summary>
    public static bool CanStart(CatalogApp? app) => app is { State: AppStates.Integrated or AppStates.Beta or AppStates.Alpha };

    /// <summary>
    /// The apps of <see cref="StartApps"/> the first start installs with this catalog (<see cref="CanStart"/>), in their order: what the screen of the engines
    /// shows and phase 1 queues. A catalog of its own without the entry, or one where it is a preview, leaves it out.
    /// </summary>
    public static IReadOnlyList<string> StartAppsOf(Func<string, CatalogApp?> catalog) => StartApps.Where(id => CanStart(catalog(id))).ToList();

    /// <summary>The key of the line that installs an app.</summary>
    public static string AppKey(string catalogId) => $"{AppKind}:{catalogId}";

    /// <summary>The catalog id of a line that installs an engine or an app (<see cref="EngineKey"/>, <see cref="AppKey"/>).</summary>
    public static string CatalogIdOf(string key) => key[(key.IndexOf(':') + 1)..];

    /// <summary>
    /// The first lines, queued when the person leaves the screen of the engines (before the way to the apps is chosen): MatDock, then MatSMTP (unless
    /// <paramref name="chosen"/> leaves it out), then MatAi (<see cref="StartAppsOf"/>: an app, so <paramref name="chosen"/> names engines only, and only while
    /// <paramref name="catalog"/> has it in a state that installs), each unless it is installed already.
    /// </summary>
    public static IReadOnlyList<PlannedStep> FirstSteps(IReadOnlySet<string> installed, Func<string, CatalogApp?> catalog, IReadOnlySet<string>? chosen = null)
    {
        var steps = new List<PlannedStep>();
        foreach (var engine in new[] { EngineIds.MatDock, EngineIds.MatSmtp })
        {
            if (installed.Contains(engine) || (engine != EngineIds.MatDock && chosen is not null && !chosen.Contains(engine)))
            {
                continue;
            }

            steps.Add(new PlannedStep(EngineKey(engine), EngineKind, EngineLabel(engine), engine));
        }

        // MatAi downloads while the person answers the next screen too; the connection of the engines gives it its sign-in and its address later, like every app.
        foreach (var app in StartAppsOf(catalog).Where(a => !installed.Contains(a)))
        {
            steps.Add(new PlannedStep(AppKey(app), AppKind, EngineLabel(app), app));
        }

        return steps;
    }

    /// <summary>
    /// The run as the progress screen shows it: without a line that installs an app the first start does not install (<see cref="CanStart"/>) and whose job
    /// did not work (<paramref name="failed"/>). A MatOS before that rule queued MatAi while it was a preview: its line could only fail again, and no line needs
    /// an app (<see cref="NeedsOf"/>). The stored run is not changed; the same run comes back when nothing is left out.
    /// </summary>
    public static SetupRun Shown(SetupRun run, Func<string, CatalogApp?> catalog, Func<long, bool> failed)
    {
        bool Stale(SetupRunStep step) => step.Kind == AppKind && !CanStart(catalog(CatalogIdOf(step.Key))) && failed(step.JobId);
        if (!run.Steps.Any(Stale))
        {
            return run;
        }

        return new SetupRun
        {
            StartedAt = run.StartedAt,
            Phase = run.Phase,
            ContinuedAt = run.ContinuedAt,
            Reach = run.Reach,
            WithIdentity = run.WithIdentity,
            Steps = run.Steps.Where(s => !Stale(s)).ToList(),
        };
    }

    /// <summary>
    /// The lines that follow from <paramref name="key"/>: every line that needs it, and every line that needs one of those (the closure over
    /// <see cref="SetupRunStep.Needs"/>), in the order of the plan. "Try again" of the line puts them behind its new job.
    /// </summary>
    public static IReadOnlyList<SetupRunStep> Dependents(IReadOnlyList<SetupRunStep> steps, string key)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal) { key };
        bool grew;
        do
        {
            grew = false;
            foreach (var step in steps)
            {
                if (!reached.Contains(step.Key) && step.Needs.Any(reached.Contains))
                {
                    reached.Add(step.Key);
                    grew = true;
                }
            }
        }
        while (grew);

        return steps.Where(s => s.Key != key && reached.Contains(s.Key)).ToList();
    }

    /// <summary>
    /// The failed lines a line of <paramref name="key"/> runs on that need no failed line themselves (the closure over <see cref="SetupRunStep.Needs"/>), in
    /// the order of the plan: a line that failed because one of these failed works again only after them, so its "Try again" retries these (their own "Try
    /// again" puts the failed line behind them). Empty when nothing it needs failed. <paramref name="failed"/> says whether a line failed.
    /// </summary>
    public static IReadOnlyList<SetupRunStep> FailedNeeds(IReadOnlyList<SetupRunStep> steps, string key, Func<string, bool> failed)
    {
        var byKey = steps.GroupBy(s => s.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var open = new Stack<string>();
        if (byKey.TryGetValue(key, out var start))
        {
            start.Needs.ForEach(open.Push);
        }

        while (open.TryPop(out var need))
        {
            if (byKey.TryGetValue(need, out var line) && reached.Add(need))
            {
                line.Needs.ForEach(open.Push);
            }
        }

        bool HasFailedNeed(SetupRunStep line)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var next = new Stack<string>(line.Needs);
            while (next.TryPop(out var need))
            {
                if (!seen.Add(need) || !byKey.TryGetValue(need, out var other))
                {
                    continue;
                }

                if (failed(need))
                {
                    return true;
                }

                other.Needs.ForEach(next.Push);
            }

            return false;
        }

        return steps.Where(s => s.Key != key && reached.Contains(s.Key) && failed(s.Key) && !HasFailedNeed(s)).ToList();
    }

    /// <summary>The engine in plain words, with its name after it: what the progress screen and the summary say.</summary>
    public static string EngineLabel(string catalogId) => catalogId switch
    {
        EngineIds.MatDock => "App manager (MatDock)",
        EngineIds.Matcad => "Web addresses and HTTPS (Matcad)",
        EngineIds.Matddns => "Address updater (Matddns)",
        EngineIds.MatIdentity => "One sign-in for all apps (MatIdentity)",
        EngineIds.MatSmtp => "Mail (MatSMTP)",
        MatAi => "AI for your apps (MatAi)",
        _ => catalogId,
    };

    /// <summary>What the engine does, in one sentence (the engines under Advanced).</summary>
    public static string EngineDoes(string catalogId) => catalogId switch
    {
        EngineIds.MatDock => "Runs your apps, keeps them up to date and backs them up. Always needed.",
        EngineIds.Matcad => "Gives every app its own web address with HTTPS.",
        EngineIds.Matddns => "Keeps your addresses pointing at this computer when your internet address changes.",
        EngineIds.MatIdentity => "One account for you and the people you invite, in every app.",
        EngineIds.MatSmtp => "Lets your apps send mail, like invitations and password resets.",
        MatAi => "One place for the AI of your apps. You add your AI account (OpenAI, Anthropic, your ChatGPT account, your own Ollama) in MatAi later.",
        _ => string.Empty,
    };

    /// <summary>
    /// The engines that follow from the answers of the first start, in the order they are installed. Always MatDock, Matcad, MatIdentity and MatSMTP: Matcad
    /// also at home, where it publishes the ports of the apps (<c>BindingBroker.PortsAsync</c>; every app is reached through Matcad, with or without a
    /// domain). Matddns only for an own domain with the account of a DNS provider MatOS knows (<see cref="DnsProviders"/>) whose internet address changes or
    /// may change (<paramref name="ipMode"/> not <see cref="DnsIp.Fixed"/>): it keeps the records on that address. A fixed address or records by hand need no
    /// address updater.
    /// </summary>
    public static IReadOnlyList<string> EnginesFor(string? reach, string? provider, string? ipMode)
    {
        var engines = new List<string> { EngineIds.MatDock, EngineIds.Matcad, EngineIds.MatIdentity, EngineIds.MatSmtp };
        if (reach == Reach.Domain && DnsProviders.Find(provider) is not null && !string.Equals(ipMode?.Trim(), DnsIp.Fixed, StringComparison.OrdinalIgnoreCase))
        {
            engines.Add(EngineIds.Matddns);
        }

        return EnginesOf(engines);
    }

    /// <summary>The engines in the order they are installed, MatDock always among them.</summary>
    public static IReadOnlyList<string> EnginesOf(IEnumerable<string> chosen)
    {
        var set = new HashSet<string>(chosen, StringComparer.Ordinal) { EngineIds.MatDock };
        return EngineIds.All.Where(set.Contains).ToList();
    }

    /// <summary>
    /// What does not fit: a name of the free address that breaks the rules, an own domain that is missing or one of the free addresses, an own domain without
    /// the answer where its DNS is managed. The credentials of the DNS account are checked by the page (its fields are the web project's). Matcad is always
    /// one of the engines (<see cref="EnginesFor"/>), so every way has it.
    /// </summary>
    public static IReadOnlyList<SetupProblem> Problems(SetupChoices choices, SystemConfig config)
    {
        var problems = new List<SetupProblem>();
        switch (choices.Reach)
        {
            case Reach.Free:
                var name = ServicesClient.Normalize(choices.Name);
                if (string.IsNullOrWhiteSpace(choices.Name))
                {
                    problems.Add(new SetupProblem("Name", "Please choose a name for your address."));
                }
                else if (name is null)
                {
                    problems.Add(new SetupProblem("Name", ServicesClient.MessageFor("invalid")));
                }
                else if (ServicesClient.Reserved.Contains(name))
                {
                    problems.Add(new SetupProblem("Name", ServicesClient.MessageFor("reserved")));
                }

                break;

            case Reach.Domain:
                var domain = choices.BaseDomain?.Trim().Trim('.').ToLowerInvariant();
                if (string.IsNullOrEmpty(domain))
                {
                    problems.Add(new SetupProblem("BaseDomain", "Please enter your domain, like example.com."));
                }
                else if (!HostPattern().IsMatch(domain) || !domain.Contains('.'))
                {
                    problems.Add(new SetupProblem("BaseDomain", "Enter a domain like example.com."));
                }
                else if (HostedAddressService.CheckDomain(config, domain, null) is { } hosted)
                {
                    problems.Add(new SetupProblem("BaseDomain", hosted));
                }

                if (DnsProviders.Find(choices.Provider) is null && !IsManual(choices.Provider))
                {
                    problems.Add(new SetupProblem("DnsProvider", "Please choose where your domain is managed, or that you create its records yourself."));
                }

                break;

            case Reach.Home:
                break;

            default:
                problems.Add(new SetupProblem("Reach", "Please choose how you reach your apps."));
                break;
        }

        if (!string.IsNullOrWhiteSpace(choices.PublicHost) && !HostPattern().IsMatch(choices.PublicHost.Trim()))
        {
            problems.Add(new SetupProblem("PublicHost", "Enter a name or an IP address like nas.local or 192.168.1.20."));
        }

        return problems;
    }

    /// <summary>The answer "I create the records myself" (<see cref="ManualDns"/>).</summary>
    public static bool IsManual(string? provider) => string.Equals(provider?.Trim(), ManualDns, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The choices as they are stored: an own domain whose records nothing writes (by hand, or a fixed IP without the address updater, <see cref="EnginesFor"/>)
    /// is reached only through the router (<see cref="DomainRoute.Direct"/>): the tunnel needs Matddns to point the records at it. Records by hand have no DNS
    /// account, so nothing says where they point (<see cref="SetupChoices.Ip"/> null). The certificate answer is one of <see cref="CertificateMode"/>.
    /// </summary>
    public static SetupChoices Normalize(SetupChoices choices)
    {
        if (choices.Reach != Reach.Domain)
        {
            return choices;
        }

        var normalized = choices with { Certificates = CertificateMode.Normalize(choices.Certificates) };
        if (DnsProviders.Find(choices.Provider) is null)
        {
            return normalized with { Ip = null, RoutePolicy = DomainRoute.Direct };
        }

        return string.Equals(choices.IpMode?.Trim(), DnsIp.Fixed, StringComparison.OrdinalIgnoreCase)
            ? normalized with { RoutePolicy = DomainRoute.Direct }
            : normalized;
    }

    /// <summary>
    /// The records the person creates at the DNS provider of an own domain when nothing writes them: <c>matos.&lt;domain&gt;</c> and <c>*.&lt;domain&gt;</c>, as
    /// <c>A</c> records to <paramref name="ipv4"/> (empty while it is not known) and, with an <paramref name="ipv6"/>, <c>AAAA</c> records marked optional; or
    /// as <c>CNAME</c> records to <paramref name="cname"/> when the person gave a host name (a router's DynDNS name, say).
    /// </summary>
    public static IReadOnlyList<DnsRecordHint> RecordsFor(string domain, string? ipv4, string? ipv6, string? cname)
    {
        var name = domain.Trim().Trim('.').ToLowerInvariant();
        string[] hosts = [ProxyPublisher.SelfHost(name), "*." + name];
        if (!string.IsNullOrWhiteSpace(cname))
        {
            var target = cname.Trim().TrimEnd('.').ToLowerInvariant();
            return hosts.Select(h => new DnsRecordHint(h, "CNAME", target, false)).ToList();
        }

        var records = hosts.Select(h => new DnsRecordHint(h, "A", ipv4?.Trim() ?? string.Empty, false)).ToList();
        if (!string.IsNullOrWhiteSpace(ipv6))
        {
            records.AddRange(hosts.Select(h => new DnsRecordHint(h, "AAAA", ipv6.Trim(), true)));
        }

        return records;
    }

    /// <summary>
    /// The steps "Set up the rest" queues, one job each, in this order: the engines that follow from the answers and are not there yet (MatDock first), the
    /// connection of the engines, the sign-in of the person who set up MatOS (<paramref name="handOver"/>: MatIdentity is part of it and does not know them yet;
    /// the line fails when it still does not, so it cannot go unnoticed), the records of an own domain, the free address, the check of the reachability and the
    /// self check last. <paramref name="installed"/> holds the catalog ids that are installed already (a failed install is not one: it is tried again).
    /// </summary>
    public static IReadOnlyList<PlannedStep> Steps(SetupChoices choices, IReadOnlySet<string> installed, bool handOver = false, IReadOnlySet<string>? already = null)
    {
        already ??= new HashSet<string>(StringComparer.Ordinal);
        var steps = new List<PlannedStep>();
        void Add(PlannedStep step)
        {
            if (!already.Contains(step.Key))
            {
                steps.Add(step);
            }
        }

        foreach (var engine in choices.Engines.Where(e => !installed.Contains(e)))
        {
            Add(new PlannedStep(EngineKey(engine), EngineKind, EngineLabel(engine), engine));
        }

        // The engines of the run (the lines of the first phase and the new ones) learn the address and the sign-in once the rest is done; so do engines that
        // were there before (taken over from MatDock).
        var runEngines = already.Concat(steps.Select(s => s.Key))
            .Where(k => k.StartsWith(EngineKind + ":", StringComparison.Ordinal))
            .Select(k => k[(EngineKind.Length + 1)..])
            .ToHashSet(StringComparer.Ordinal);
        var adopted = installed.Where(EngineIds.IsEngine).Where(e => !runEngines.Contains(e)).ToList();
        if (EngineIds.All.Any(installed.Contains) || already.Any(k => k.StartsWith(EngineKind + ":", StringComparison.Ordinal)))
        {
            Add(new PlannedStep(ConnectKey, ConnectKind, adopted.Count > 0 ? "Connect what was there already" : "Connect the engines to each other", null));
        }

        if (handOver)
        {
            Add(new PlannedStep(SignInKey, SignInKind, "Your sign-in for all apps", null));
        }

        // An own domain with a DNS account: Matddns writes its records, pointing where the person said (DnsIp). Only Matddns writes them
        // (AppJobs.DomainRecords), and only for an answer that chose it (EnginesFor): one that was there before does not make a fixed IP or records by hand
        // automatic.
        var engines = choices.Engines.Concat(installed.Where(EngineIds.IsEngine)).Concat(runEngines).ToHashSet();
        if (choices.Reach == Reach.Domain && choices.Ip is { } ip && choices.Engines.Contains(EngineIds.Matddns))
        {
            Add(new PlannedStep(DnsKey, DnsKind, ip.Sentence, null));
        }

        if (choices.Reach == Reach.Free)
        {
            Add(new PlannedStep(AddressKey, AddressKind, "Your free address", null));
        }

        // Whether the apps can be reached from outside. Only once Matcad is there (before, nothing answers on 80 and 443), and never at home.
        if (choices.Reach is Reach.Free or Reach.Domain && engines.Contains(EngineIds.Matcad))
        {
            Add(new PlannedStep(ReachKey, ReachKind, ReachLabel, null));
        }

        // Last, for every way: MatOS answers where the person opens it.
        Add(new PlannedStep(SelfCheckKey, SelfCheckKind, SelfCheckLabel(choices.Reach), null));
        return steps;
    }

    /// <summary>
    /// The address MatOS itself is opened at after the first start: <c>matos.&lt;free address&gt;</c> or <c>matos.&lt;own domain&gt;</c>, or null at home
    /// (or while the address is not known).
    /// </summary>
    public static string? SelfUrl(string reach, SystemConfig config) => reach switch
    {
        Reach.Free when config.Hosted is { } hosted => ProxyPublisher.UrlFor(ProxyPublisher.SelfHost(hosted.Address)),
        Reach.Domain when !string.IsNullOrWhiteSpace(config.BaseDomain) => ProxyPublisher.UrlFor(ProxyPublisher.SelfHost(config.BaseDomain)),
        _ => null,
    };

    /// <summary>The choices in one sentence, on the card of the test above the button "Set up the rest".</summary>
    public static string Summary(SetupChoices choices, string zone = HostedAddress.DefaultZone)
    {
        var what = EnginesSentence(choices.Engines);
        var where = choices.Reach switch
        {
            // The address people open: MatOS is a host below the free address (ProxyPublisher.SelfHost), the bare name has no route.
            Reach.Free when ServicesClient.Normalize(choices.Name) is { } name => $" and makes everything reachable from anywhere: you open MatOS at {ProxyPublisher.SelfHost($"{name}.{zone}")}",
            Reach.Domain when !string.IsNullOrWhiteSpace(choices.BaseDomain) => $" and puts your apps under {choices.BaseDomain.Trim().ToLowerInvariant()}",
            Reach.Home => " for use here at home",
            _ => string.Empty,
        };
        var sentence = what + where + ".";

        // An own domain: where its records point, in a second sentence. Only Matddns writes them; without it (a fixed address needs no address updater,
        // EnginesFor; records by hand have no DNS account) the person makes them at the DNS provider.
        if (choices.Reach != Reach.Domain || string.IsNullOrWhiteSpace(choices.BaseDomain))
        {
            return sentence;
        }

        if (choices.Ip is not { } ip)
        {
            return IsManual(choices.Provider) ? $"{sentence} {RecordsByHand(null)}" : sentence;
        }

        return choices.Engines.Contains(EngineIds.Matddns) ? $"{sentence} {ip.Sentence}." : $"{sentence} {RecordsByHand(ip.FixedIp)}";
    }

    /// <summary>The second sentence of <see cref="Summary"/> for an own domain without Matddns: nothing writes the records, the person creates them at the DNS provider.</summary>
    public static string RecordsByHand(string? ip) => string.IsNullOrWhiteSpace(ip)
        ? "Create the records of your domain at your DNS provider yourself."
        : $"Create the records of your domain at your DNS provider yourself, pointing to {ip}.";

    /// <summary>
    /// The first half of <see cref="Summary"/>: what MatOS installs, without a number (the person does not pick the engines; which ones follow from the
    /// answers, <see cref="EnginesFor"/>).
    /// </summary>
    public static string EnginesSentence(IEnumerable<string> engines)
        => EnginesOf(engines).Count == 1 ? "MatOS sets up its app manager" : "MatOS sets up its engines";

    [GeneratedRegex("^[A-Za-z0-9]([A-Za-z0-9.\\-]*[A-Za-z0-9])?$")]
    private static partial Regex HostPattern();
}
