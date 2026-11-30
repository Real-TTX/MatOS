using System.Globalization;

namespace MatOS.Installer;

/// <summary>How a check came out.</summary>
public enum CheckState
{
    /// <summary>Fine.</summary>
    Ok,

    /// <summary>Fine, but worth knowing (a restart comes, little space, another port).</summary>
    Warning,

    /// <summary>The install cannot go on; the text says what to do.</summary>
    Failed,
}

/// <summary>A check of this computer, in plain words: the title and what it means.</summary>
public sealed record CheckResult(string Key, CheckState State, string Title, string Text);

/// <summary>What the installer decided from the facts: where Docker comes from, the port, how the network reaches MatOS.</summary>
/// <param name="Docker">The Docker of MatOS.</param>
/// <param name="Port">The port of MatOS on this computer.</param>
/// <param name="Lan">How the network reaches MatOS and its apps.</param>
/// <param name="PortTaken">The wanted port is used by another program and no other is free (the install cannot go on).</param>
public sealed record InstallChoices(DockerSource Docker, int Port, LanMode Lan, bool PortTaken = false);

/// <summary>
/// The checks before the install (Windows and its build, the architecture, virtualization, administrator rights, free space, the port, Docker, WSL): each in plain words, a failed one
/// with what to do. Pure: the facts are read by the program.
/// </summary>
public static class Checks
{
    /// <summary>The oldest Windows 10 that runs WSL 2 with <c>wsl --install</c>: version 2004.</summary>
    public const int MinimumBuild = 19041;

    /// <summary>Less than this on the drive of Windows: no install (Docker, the image of MatOS and the engines).</summary>
    public const long MinimumFreeBytes = 10L * 1024 * 1024 * 1024;

    /// <summary>Less than this: a warning (the apps and their backups need room).</summary>
    public const long ComfortableFreeBytes = 30L * 1024 * 1024 * 1024;

    /// <summary>How many ports after the wanted one are tried when it is used.</summary>
    public const int PortsToTry = 20;

    /// <summary>The choices for these facts and this command line; an earlier install keeps its own.</summary>
    public static InstallChoices Choose(SystemFacts facts, InstallerArgs args)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(args);
        var installed = facts.Installed;

        var docker = installed is not null ? installed.Docker
            : facts.DistroExists ? DockerSource.Own
            : facts.Docker.Kind is ExistingDockerKind.DockerDesktop or ExistingDockerKind.Other ? DockerSource.Existing
            : DockerSource.Own;

        var (port, taken) = installed is not null && args.Port is null ? (installed.Port, false) : ChoosePort(facts, args.Port);

        // after the restart the choices of before; else the switch of the Options step (an update passes what was chosen)
        var lan = installed is { ResumePending: true } ? installed.Lan
            : docker == DockerSource.Existing ? LanMode.Docker
            : !args.Lan ? LanMode.Off
            : facts.SupportsMirroredNetworking ? LanMode.Mirrored
            : LanMode.PortProxy;

        return new InstallChoices(docker, port, lan, taken);
    }

    /// <summary>The port: the wanted one (or 8030) when it is free or a MatOS answers there, else the next free one; a port given on the command line is never changed.</summary>
    public static (int Port, bool Taken) ChoosePort(SystemFacts facts, int? wanted)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var start = wanted ?? InstallerArgs.DefaultPort;
        bool Free(int port) => !facts.BusyPorts.Contains(port) || facts.MatOSPorts.Contains(port);
        if (Free(start))
        {
            return (start, false);
        }

        if (wanted is not null)
        {
            return (start, true);
        }

        for (var port = start + 1; port <= Math.Min(65535, start + PortsToTry); port++)
        {
            if (Free(port))
            {
                return (port, false);
            }
        }

        return (start, true);
    }

    /// <summary>Every check, in the order the Welcome step shows them.</summary>
    public static IReadOnlyList<CheckResult> Evaluate(SystemFacts facts, InstallerArgs args, InstallChoices choices)
    {
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(choices);
        var own = choices.Docker == DockerSource.Own;
        var list = new List<CheckResult> { Windows(facts), Architecture(facts), Admin(facts, args) };
        if (own)
        {
            list.Add(Virtualization(facts));
        }

        list.Add(Disk(facts));
        list.Add(Port(facts, args, choices));
        list.Add(Docker(facts, choices));
        if (own)
        {
            list.Add(Wsl(facts));
        }

        list.Add(Network(choices));
        return list;
    }

    /// <summary>True when no check failed.</summary>
    public static bool CanInstall(IEnumerable<CheckResult> checks) => checks.All(c => c.State != CheckState.Failed);

    private static CheckResult Windows(SystemFacts facts)
    {
        var name = Texts.Format("check.windows.name", facts.WindowsName, facts.DisplayVersion ?? string.Empty, facts.WindowsBuild).Replace("  ", " ", StringComparison.Ordinal);
        if (facts.IsServer)
        {
            return new("windows", CheckState.Failed, name, Texts.Get("check.windows.server"));
        }

        return facts.WindowsBuild < MinimumBuild
            ? new("windows", CheckState.Failed, name, Texts.Format("check.windows.old", facts.WindowsBuild))
            : new("windows", CheckState.Ok, name, Texts.Get("check.windows.ok"));
    }

    private static CheckResult Architecture(SystemFacts facts) => facts.Architecture is "X64" or "Arm64"
        ? new("architecture", CheckState.Ok, Texts.Format("check.architecture.title", facts.Architecture == "X64" ? "x64" : "Arm64"), Texts.Get("check.architecture.ok"))
        : new("architecture", CheckState.Failed, Texts.Format("check.architecture.title", facts.Architecture), Texts.Get("check.architecture.failed"));

    private static CheckResult Admin(SystemFacts facts, InstallerArgs args) => facts.IsAdmin
        ? new("admin", CheckState.Ok, Texts.Get("check.admin.title"), Texts.Get("check.admin.ok"))
        : new("admin", args.DryRun ? CheckState.Warning : CheckState.Failed, Texts.Get("check.admin.title"), Texts.Get(args.DryRun ? "check.admin.dryRun" : "check.admin.failed"));

    private static CheckResult Virtualization(SystemFacts facts) => facts.HypervisorPresent || facts.VirtualizationFirmwareEnabled
        ? new("virtualization", CheckState.Ok, Texts.Get("check.virtualization.title"), Texts.Get("check.virtualization.ok"))
        : new("virtualization", CheckState.Failed, Texts.Get("check.virtualization.title"), Texts.Get("check.virtualization.failed"));

    private static CheckResult Disk(SystemFacts facts)
    {
        var free = (facts.FreeBytes / (1024d * 1024 * 1024)).ToString("0.#", Texts.Culture);
        var title = Texts.Format("check.disk.title", free, facts.SystemDrive);
        return facts.FreeBytes < MinimumFreeBytes ? new("disk", CheckState.Failed, title, Texts.Format("check.disk.failed", facts.SystemDrive))
            : facts.FreeBytes < ComfortableFreeBytes ? new("disk", CheckState.Warning, title, Texts.Get("check.disk.warning"))
            : new("disk", CheckState.Ok, title, Texts.Get("check.disk.ok"));
    }

    private static CheckResult Port(SystemFacts facts, InstallerArgs args, InstallChoices choices)
    {
        var wanted = args.Port ?? facts.Installed?.Port ?? InstallerArgs.DefaultPort;
        var port = choices.Port.ToString(CultureInfo.InvariantCulture);
        if (choices.PortTaken)
        {
            return new("port", CheckState.Failed, Texts.Format("check.port.title", port), Texts.Format("check.port.failed", port));
        }

        if (facts.MatOSPorts.Contains(choices.Port))
        {
            return new("port", CheckState.Ok, Texts.Format("check.port.title", port), Texts.Get("check.port.matos"));
        }

        return choices.Port != wanted
            ? new("port", CheckState.Warning, Texts.Format("check.port.title", port), Texts.Format("check.port.moved", wanted, port))
            : new("port", CheckState.Ok, Texts.Format("check.port.title", port), Texts.Format("check.port.ok", port));
    }

    private static CheckResult Docker(SystemFacts facts, InstallChoices choices)
    {
        if (choices.Docker == DockerSource.Own)
        {
            return facts.DistroExists
                ? new("docker", CheckState.Ok, Texts.Get("check.docker.title"), Texts.Get("check.docker.ownExists"))
                : new("docker", CheckState.Ok, Texts.Get("check.docker.title"), Texts.Format("check.docker.own", Rootfs.Version));
        }

        var name = facts.Docker.Kind == ExistingDockerKind.DockerDesktop ? "Docker Desktop" : "Docker";
        return facts.Docker.Running
            ? new("docker", CheckState.Ok, Texts.Get("check.docker.title"), Texts.Format("check.docker.existing", name, facts.Docker.Version ?? "?"))
            : new("docker", CheckState.Warning, Texts.Get("check.docker.title"), Texts.Format("check.docker.existingStopped", name));
    }

    private static CheckResult Wsl(SystemFacts facts)
    {
        if (facts.WslReady && !facts.RestartPending)
        {
            return new("wsl", CheckState.Ok, Texts.Get("check.wsl.title"), Texts.Format("check.wsl.ok", facts.WslVersion ?? "2"));
        }

        return facts.RestartPending
            ? new("wsl", CheckState.Warning, Texts.Get("check.wsl.title"), Texts.Get("check.wsl.pending"))
            : new("wsl", CheckState.Warning, Texts.Get("check.wsl.title"), Texts.Get("check.wsl.enable"));
    }

    private static CheckResult Network(InstallChoices choices) => new(
        "network",
        CheckState.Ok,
        Texts.Get("check.network.title"),
        choices.Lan switch
        {
            LanMode.Mirrored => Texts.Get("check.network.mirrored"),
            LanMode.PortProxy => Texts.Format("check.network.portProxy", string.Join(", ", Commands.ForwardedPorts(choices.Port))),
            LanMode.Docker => Texts.Get("check.network.docker"),
            _ => Texts.Get("check.network.off"),
        });
}
