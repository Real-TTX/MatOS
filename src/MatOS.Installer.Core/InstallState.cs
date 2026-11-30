namespace MatOS.Installer;

/// <summary>Where the Docker of MatOS comes from.</summary>
public enum DockerSource
{
    /// <summary>The Docker Engine in the WSL distribution MatOS, which the installer made (and may remove).</summary>
    Own,

    /// <summary>A Docker that was here before (Docker Desktop, another engine): used, never removed.</summary>
    Existing,
}

/// <summary>How the network reaches MatOS and its apps.</summary>
public enum LanMode
{
    /// <summary>Only this computer (localhost).</summary>
    Off,

    /// <summary>Windows 11 22H2+: WSL shares the network of Windows, a Hyper-V firewall rule lets the ports in.</summary>
    Mirrored,

    /// <summary>Windows 10: the ports of MatOS forwarded to the distribution (netsh portproxy) and a firewall rule; renewed at every start.</summary>
    PortProxy,

    /// <summary>The existing Docker publishes the ports itself (Docker Desktop).</summary>
    Docker,
}

/// <summary>
/// What an install leaves in the registry (<c>HKLM\SOFTWARE\MatOS</c>): the version, the choices, and what was changed, so that an update keeps the settings, a restart resumes and the
/// uninstall removes only what the installer made.
/// </summary>
public sealed record InstallState
{
    /// <summary>The version of the installer that installed (or last updated) MatOS.</summary>
    public string Version { get; init; } = "";

    /// <summary>Its channel.</summary>
    public string Channel { get; init; } = "";

    /// <summary>The port of MatOS on this computer.</summary>
    public int Port { get; init; } = InstallerArgs.DefaultPort;

    /// <summary>Where Docker comes from.</summary>
    public DockerSource Docker { get; init; } = DockerSource.Own;

    /// <summary>The docker.exe of an existing Docker.</summary>
    public string? DockerCli { get; init; }

    /// <summary>How the network reaches MatOS.</summary>
    public LanMode Lan { get; init; } = LanMode.Off;

    /// <summary>The installer set <c>networkingMode=mirrored</c> in the user's .wslconfig (the uninstall takes it back).</summary>
    public bool WslConfigChanged { get; init; }

    /// <summary>MatOS itself is installed; false after an uninstall that kept Docker ("Docker for MatOS").</summary>
    public bool MatOSInstalled { get; init; }

    /// <summary>The install waits for a restart and goes on after it.</summary>
    public bool ResumePending { get; init; }
}
