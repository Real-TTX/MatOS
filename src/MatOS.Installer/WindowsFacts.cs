using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MatOS.Installer;

/// <summary>
/// Reads the facts of this computer without changing anything: Windows (registry), the processor and virtualization (WMI), the features (WMI, with administrator rights DISM, which
/// knows "pending"), WSL (<c>wsl --version</c>, <c>wsl --list</c>), an existing Docker, the ports, an earlier install.
/// </summary>
internal sealed class WindowsFacts(IMachine machine, Logger log) : IFactsReader
{
    public async Task<SystemFacts> ReadAsync(CancellationToken cancellationToken = default)
    {
        var installed = machine.LoadState();
        var admin = WindowsMachine.IsAdmin;
        var build = Environment.OSVersion.Version.Build;
        using var nt = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        var name = nt?.GetValue("ProductName") as string ?? "Windows";
        if (build >= 22000)
        {
            // ProductName says "Windows 10" on Windows 11 too
            name = name.Replace("Windows 10", "Windows 11", StringComparison.Ordinal);
        }

        var systemDrive = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var wslVersion = await machine.RunAsync(Commands.WslVersion(), cancellationToken);
        var wslInstalled = wslVersion.Ok && Parsers.WslVersion(wslVersion.Output) is not null;
        var distros = wslInstalled ? Parsers.WslDistros((await machine.RunAsync(Commands.WslList(), cancellationToken)).Output) : [];
        var docker = installed?.Docker == DockerSource.Own ? ExistingDocker.None : await DockerAsync(cancellationToken);
        var busy = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Select(e => e.Port).ToHashSet();
        var matos = new HashSet<int>();
        foreach (var port in busy.Where(p => p is >= InstallerArgs.DefaultPort and < InstallerArgs.DefaultPort + Checks.PortsToTry || p == installed?.Port))
        {
            if (await machine.IsHealthyAsync(port, cancellationToken))
            {
                matos.Add(port);
            }
        }

        var facts = new SystemFacts
        {
            WindowsName = name,
            WindowsBuild = build,
            DisplayVersion = nt?.GetValue("DisplayVersion") as string,
            IsServer = string.Equals(nt?.GetValue("InstallationType") as string, "Server", StringComparison.OrdinalIgnoreCase),
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            IsAdmin = admin,
            HypervisorPresent = Wmi("Win32_ComputerSystem", "HypervisorPresent") is true,
            VirtualizationFirmwareEnabled = Wmi("Win32_Processor", "VirtualizationFirmwareEnabled") is true,
            SystemDrive = systemDrive.TrimEnd('\\'),
            FreeBytes = new DriveInfo(systemDrive).AvailableFreeSpace,
            WslFeature = await FeatureAsync("Microsoft-Windows-Subsystem-Linux", admin, cancellationToken),
            VirtualMachinePlatform = await FeatureAsync("VirtualMachinePlatform", admin, cancellationToken),
            WslInstalled = wslInstalled,
            WslVersion = Parsers.WslVersion(wslVersion.Output),
            DistroExists = distros.Contains(Commands.Distro, StringComparer.OrdinalIgnoreCase),
            Docker = docker,
            BusyPorts = busy,
            MatOSPorts = matos,
            Installed = installed,
        };
        log.Write($"facts: {facts with { BusyPorts = new HashSet<int>() }}; {busy.Count} ports in use; MatOS answers on {string.Join(',', matos)}");
        return facts;
    }

    private async Task<FeatureState> FeatureAsync(string feature, bool admin, CancellationToken cancellationToken)
    {
        var state = Parsers.WmiFeatureState(Wmi($"Win32_OptionalFeature WHERE Name='{feature}'", "InstallState") is uint value ? value : null);
        if (admin)
        {
            // only DISM knows "Enable Pending" (switched on, waiting for the restart)
            var dism = await machine.RunAsync(Commands.DismFeature(feature), cancellationToken);
            var fromDism = Parsers.DismFeatureState(dism.Output);
            if (fromDism != FeatureState.Unknown)
            {
                return fromDism;
            }
        }

        return state;
    }

    private async Task<ExistingDocker> DockerAsync(CancellationToken cancellationToken)
    {
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var desktop = File.Exists(Path.Combine(programFiles, "Docker", "Docker", "Docker Desktop.exe"));
        var cli = FindOnPath("docker.exe") ?? (File.Exists(Path.Combine(programFiles, "Docker", "Docker", "resources", "bin", "docker.exe"))
            ? Path.Combine(programFiles, "Docker", "Docker", "resources", "bin", "docker.exe")
            : null);
        if (cli is null)
        {
            return desktop ? new ExistingDocker(ExistingDockerKind.DockerDesktop, false, null, null) : ExistingDocker.None;
        }

        var version = await machine.RunAsync(Commands.DockerVersion(cli, TimeSpan.FromSeconds(20)), cancellationToken);
        var server = version.Ok ? Parsers.DockerVersion(version.Output) : null;
        return desktop ? new ExistingDocker(ExistingDockerKind.DockerDesktop, server is not null, server, cli)
            : server is not null ? new ExistingDocker(ExistingDockerKind.Other, true, server, cli)
            : ExistingDocker.None;
    }

    private static string? FindOnPath(string file) => (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
        .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .Select(folder => Path.Combine(folder, file))
        .FirstOrDefault(File.Exists);

    private object? Wmi(string from, string property)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT {property} FROM {from}");
            using var results = searcher.Get();
            foreach (var item in results)
            {
                using (item)
                {
                    return item[property];
                }
            }
        }
        catch (Exception exception) when (exception is ManagementException or COMException or UnauthorizedAccessException)
        {
            log.Write($"WMI {from}.{property}: {exception.Message}");
        }

        return null;
    }
}
