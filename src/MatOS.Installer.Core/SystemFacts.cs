namespace MatOS.Installer;

/// <summary>The state of an optional feature of Windows (DISM's words).</summary>
public enum FeatureState
{
    /// <summary>Not known (not asked, or not answered).</summary>
    Unknown,

    /// <summary>On.</summary>
    Enabled,

    /// <summary>Switched on, but only after a restart.</summary>
    EnablePending,

    /// <summary>Off.</summary>
    Disabled,
}

/// <summary>The kind of a Docker that is already on this computer.</summary>
public enum ExistingDockerKind
{
    /// <summary>None.</summary>
    None,

    /// <summary>Docker Desktop (installed; maybe not running).</summary>
    DockerDesktop,

    /// <summary>Another engine whose <c>docker</c> answers on Windows (Rancher Desktop, a remote context).</summary>
    Other,

    /// <summary>The Docker of MatOS: the WSL distribution MatOS of an earlier install.</summary>
    Own,
}

/// <summary>A Docker that is already here.</summary>
/// <param name="Kind">What it is.</param>
/// <param name="Running">Whether its engine answers now.</param>
/// <param name="Version">The version of the engine, when it answers.</param>
/// <param name="Cli">The <c>docker.exe</c> to use (not for <see cref="ExistingDockerKind.Own"/>).</param>
public sealed record ExistingDocker(ExistingDockerKind Kind, bool Running, string? Version, string? Cli)
{
    /// <summary>No Docker.</summary>
    public static readonly ExistingDocker None = new(ExistingDockerKind.None, false, null, null);
}

/// <summary>What the installer found on this computer before it changes anything; read by the program (WMI, the registry, a few commands), judged by <see cref="Checks"/>.</summary>
public sealed record SystemFacts
{
    /// <summary>The name of Windows as people know it: <c>Windows 11 Pro</c>.</summary>
    public string WindowsName { get; init; } = "Windows";

    /// <summary>The build number (19041 is Windows 10 2004, 22000 Windows 11, 22621 Windows 11 22H2).</summary>
    public int WindowsBuild { get; init; }

    /// <summary>The release as Windows names it (<c>23H2</c>), if known.</summary>
    public string? DisplayVersion { get; init; }

    /// <summary>A server edition of Windows.</summary>
    public bool IsServer { get; init; }

    /// <summary>The architecture of Windows: <c>X64</c>, <c>Arm64</c>, <c>X86</c>.</summary>
    public string Architecture { get; init; } = "X64";

    /// <summary>The installer runs with administrator rights.</summary>
    public bool IsAdmin { get; init; }

    /// <summary>A hypervisor runs (Hyper-V, WSL 2 or Docker Desktop already use virtualization).</summary>
    public bool HypervisorPresent { get; init; }

    /// <summary>The firmware has virtualization (VT-x, AMD-V) switched on; false is not trustworthy while a hypervisor runs.</summary>
    public bool VirtualizationFirmwareEnabled { get; init; }

    /// <summary>The drive of Windows (<c>C:</c>).</summary>
    public string SystemDrive { get; init; } = "C:";

    /// <summary>The free bytes on the drive of Windows (where the WSL distribution goes).</summary>
    public long FreeBytes { get; init; }

    /// <summary>The feature "Windows Subsystem for Linux".</summary>
    public FeatureState WslFeature { get; init; }

    /// <summary>The feature "Virtual Machine Platform" (WSL 2 needs it).</summary>
    public FeatureState VirtualMachinePlatform { get; init; }

    /// <summary>The WSL of the Store (it knows <c>wsl --version</c>), which the installer needs; the WSL that came with older Windows does not answer it.</summary>
    public bool WslInstalled { get; init; }

    /// <summary>The version of WSL, when it answers.</summary>
    public string? WslVersion { get; init; }

    /// <summary>The WSL distribution MatOS exists.</summary>
    public bool DistroExists { get; init; }

    /// <summary>A Docker that is already here.</summary>
    public ExistingDocker Docker { get; init; } = ExistingDocker.None;

    /// <summary>The TCP ports something on this computer listens on.</summary>
    public IReadOnlySet<int> BusyPorts { get; init; } = new HashSet<int>();

    /// <summary>The ports on which a MatOS answers <c>/healthz</c> already.</summary>
    public IReadOnlySet<int> MatOSPorts { get; init; } = new HashSet<int>();

    /// <summary>What an earlier install left in the registry, or null.</summary>
    public InstallState? Installed { get; init; }

    /// <summary>Windows 11 22H2 or newer: WSL can share the network of Windows ("mirrored"), so every port of Docker is reachable from the network.</summary>
    public bool SupportsMirroredNetworking => WindowsBuild >= 22621;

    /// <summary>WSL 2 is ready to use: the Store's WSL and the Virtual Machine Platform on.</summary>
    public bool WslReady => WslInstalled && VirtualMachinePlatform == FeatureState.Enabled;

    /// <summary>A restart is still needed for a feature that was switched on.</summary>
    public bool RestartPending => WslFeature == FeatureState.EnablePending || VirtualMachinePlatform == FeatureState.EnablePending;
}
