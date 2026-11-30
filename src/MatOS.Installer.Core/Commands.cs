namespace MatOS.Installer;

/// <summary>The commands the installer runs, built in one place (and tested): wsl.exe, the script in the distribution, DISM, schtasks, netsh, PowerShell, docker.</summary>
public static class Commands
{
    /// <summary>The name of the WSL distribution of MatOS.</summary>
    public const string Distro = "MatOS";

    /// <summary>Where the script lives in the distribution.</summary>
    public const string ScriptPath = "/usr/local/sbin/matos";

    /// <summary>The folder of the scheduled tasks.</summary>
    public const string TaskFolder = @"\MatOS\";

    /// <summary>The task that starts Docker with Windows, before anyone signs in.</summary>
    public const string StartTask = TaskFolder + "Start";

    /// <summary>The same at the sign-in of the user who installed: where the start before sign-in is not possible, this one starts it.</summary>
    public const string SignInTask = TaskFolder + "Start at sign-in";

    /// <summary>The task that goes on with the setup after the restart WSL needed.</summary>
    public const string ResumeTask = TaskFolder + "Resume setup";

    /// <summary>The name of the firewall rules (Windows firewall and Hyper-V firewall).</summary>
    public const string FirewallRule = "MatOS";

    /// <summary>The creator id of WSL for the Hyper-V firewall (Microsoft's documentation of WSL's mirrored networking).</summary>
    public const string WslVmCreatorId = "{40E0AC32-46A5-438A-A0B2-2B479E8F2E90}";

    /// <summary>The ports Windows 10 forwards to the distribution: Matcad's HTTP and HTTPS and MatOS itself (an app on a port of its own needs mirrored networking).</summary>
    public static IReadOnlyList<int> ForwardedPorts(int port) => new[] { 80, 443, port }.Distinct().ToList();

    /// <summary>The ports the Hyper-V firewall lets in: those, and the range MatOS gives apps without a domain (MatOS:HostPortRangeStart/End).</summary>
    public static string MirroredPorts(int port) => string.Join(',', ForwardedPorts(port).Select(p => p.ToString(System.Globalization.CultureInfo.InvariantCulture))) + ",8100-8999";

    private static readonly IReadOnlyDictionary<string, string> Utf8 = new Dictionary<string, string> { ["WSL_UTF8"] = "1" };

    /// <summary><c>wsl.exe …</c> with UTF-8 answers.</summary>
    public static Command Wsl(IReadOnlyList<string> args, string? stdin = null, TimeSpan? timeout = null)
        => new("wsl.exe", args, stdin, timeout) { Environment = Utf8 };

    /// <summary><c>wsl --version</c>: answers only with the WSL of the Store.</summary>
    public static Command WslVersion() => Wsl(["--version"], timeout: TimeSpan.FromSeconds(30));

    /// <summary><c>wsl --list --quiet</c>: the names of the distributions.</summary>
    public static Command WslList() => Wsl(["--list", "--quiet"], timeout: TimeSpan.FromSeconds(30));

    /// <summary><c>wsl --install --no-distribution</c>: WSL and the Virtual Machine Platform, no Linux of the Store.</summary>
    public static Command WslInstall() => Wsl(["--install", "--no-distribution"], timeout: TimeSpan.FromMinutes(30));

    /// <summary><c>wsl --update</c>: the WSL of the Store.</summary>
    public static Command WslUpdate() => Wsl(["--update"], timeout: TimeSpan.FromMinutes(15));

    /// <summary><c>wsl --import MatOS &lt;folder&gt; &lt;rootfs&gt; --version 2</c>.</summary>
    public static Command WslImport(string folder, string rootfs) => Wsl(["--import", Distro, folder, rootfs, "--version", "2"], timeout: TimeSpan.FromMinutes(10));

    /// <summary><c>wsl --unregister MatOS</c>: the distribution with everything in it.</summary>
    public static Command WslUnregister() => Wsl(["--unregister", Distro], timeout: TimeSpan.FromMinutes(5));

    /// <summary><c>wsl --shutdown</c>: every distribution stops (a change of .wslconfig needs it).</summary>
    public static Command WslShutdown() => Wsl(["--shutdown"], timeout: TimeSpan.FromMinutes(2));

    /// <summary>Writes the script into the distribution (from the input, so that no path of Windows is involved).</summary>
    public static Command WriteScript() => Wsl(
        ["-d", Distro, "-u", "root", "--exec", "/bin/sh", "-c", $"mkdir -p /usr/local/sbin && cat > {ScriptPath} && chmod 755 {ScriptPath}"],
        Script,
        TimeSpan.FromMinutes(1));

    /// <summary>An action of the script in the distribution: <c>matos install | start | keepalive | deploy | ip | remove | version</c>.</summary>
    public static Command Matos(string action, IReadOnlyList<string>? args = null, string? stdin = null, TimeSpan? timeout = null)
        => Wsl(["-d", Distro, "-u", "root", "--exec", ScriptPath, action, .. args ?? []], stdin, timeout);

    /// <summary>DISM switches a feature on, without a restart (exit code 3010: a restart is needed).</summary>
    public static Command DismEnable(string feature)
        => new("dism.exe", ["/online", "/enable-feature", $"/featurename:{feature}", "/all", "/norestart"], Timeout: TimeSpan.FromMinutes(20));

    /// <summary>DISM tells the state of a feature (in English, for <see cref="Parsers.DismFeatureState"/>).</summary>
    public static Command DismFeature(string feature)
        => new("dism.exe", ["/online", "/english", "/get-featureinfo", $"/featurename:{feature}"], Timeout: TimeSpan.FromMinutes(2));

    /// <summary>Registers a task from its XML (written as UTF-16).</summary>
    public static Command TaskCreate(string name, string xmlPath) => new("schtasks.exe", ["/Create", "/TN", name, "/XML", xmlPath, "/F"], Timeout: TimeSpan.FromMinutes(1));

    /// <summary>Starts a task now.</summary>
    public static Command TaskRun(string name) => new("schtasks.exe", ["/Run", "/TN", name], Timeout: TimeSpan.FromMinutes(1));

    /// <summary>Stops the running instance of a task.</summary>
    public static Command TaskEnd(string name) => new("schtasks.exe", ["/End", "/TN", name], Timeout: TimeSpan.FromMinutes(1));

    /// <summary>Deletes a task.</summary>
    public static Command TaskDelete(string name) => new("schtasks.exe", ["/Delete", "/TN", name, "/F"], Timeout: TimeSpan.FromMinutes(1));

    /// <summary>Forwards a port of every address of Windows to the distribution (Windows 10).</summary>
    public static Command PortProxyAdd(int port, string address) => new("netsh.exe",
        ["interface", "portproxy", "add", "v4tov4", $"listenport={port}", "listenaddress=0.0.0.0", $"connectport={port}", $"connectaddress={address}"],
        Timeout: TimeSpan.FromMinutes(1));

    /// <summary>Removes a forwarded port.</summary>
    public static Command PortProxyDelete(int port) => new("netsh.exe",
        ["interface", "portproxy", "delete", "v4tov4", $"listenport={port}", "listenaddress=0.0.0.0"], Timeout: TimeSpan.FromMinutes(1));

    /// <summary>The Windows firewall lets the forwarded ports in.</summary>
    public static Command FirewallAdd(int port) => new("netsh.exe",
        ["advfirewall", "firewall", "add", "rule", $"name={FirewallRule}", "dir=in", "action=allow", "protocol=TCP",
            $"localport={string.Join(',', ForwardedPorts(port))}"],
        Timeout: TimeSpan.FromMinutes(1));

    /// <summary>Removes the firewall rule.</summary>
    public static Command FirewallDelete() => new("netsh.exe", ["advfirewall", "firewall", "delete", "rule", $"name={FirewallRule}"], Timeout: TimeSpan.FromMinutes(1));

    /// <summary>The Hyper-V firewall lets the ports of MatOS into WSL (mirrored networking; Windows 11 22H2+).</summary>
    public static Command HyperVRuleAdd(int port) => PowerShell(
        $"Remove-NetFirewallHyperVRule -Name '{FirewallRule}' -ErrorAction SilentlyContinue; " +
        $"New-NetFirewallHyperVRule -Name '{FirewallRule}' -DisplayName 'MatOS' -Direction Inbound -VMCreatorId '{WslVmCreatorId}' " +
        $"-Protocol TCP -LocalPorts {MirroredPorts(port)} -Action Allow | Out-Null");

    /// <summary>Removes the Hyper-V firewall rule.</summary>
    public static Command HyperVRuleDelete() => PowerShell($"Remove-NetFirewallHyperVRule -Name '{FirewallRule}' -ErrorAction SilentlyContinue");

    /// <summary>A short PowerShell command (its own words; nothing of the person goes into it).</summary>
    public static Command PowerShell(string script)
        => new("powershell.exe", ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", script], Timeout: TimeSpan.FromMinutes(2));

    /// <summary>What <see cref="DockerVersion"/> asks: the version of the engine and the kind of its containers (MatOS needs Linux containers).</summary>
    public const string DockerVersionFormat = "{{.Server.Version}} {{.Server.Os}}";

    /// <summary><c>docker version</c> of an existing Docker, read by <see cref="Parsers.DockerVersion"/>.</summary>
    public static Command DockerVersion(string cli, TimeSpan timeout) => Docker(cli, ["version", "--format", DockerVersionFormat], timeout);

    /// <summary>The existing Docker's CLI.</summary>
    public static Command Docker(string cli, IReadOnlyList<string> args, TimeSpan? timeout = null) => new(cli, args, Timeout: timeout ?? TimeSpan.FromMinutes(2));

    /// <summary><c>docker compose -f … up -d</c> for an existing Docker, with the port.</summary>
    public static Command DockerComposeUp(string cli, string composeFile, int port)
        => new(cli, ["compose", "-f", composeFile, "up", "-d"], Timeout: TimeSpan.FromMinutes(20))
        {
            Environment = new Dictionary<string, string> { ["MATOS_PORT"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        };

    /// <summary>The script inside the distribution (Resources/matos.sh), with LF.</summary>
    public static string Script => Resource("matos.sh");

    /// <summary>The release stack (docker-compose.yml of the repository), with LF.</summary>
    public static string ComposeFile => Resource("docker-compose.yml");

    private static string Resource(string name)
    {
        using var stream = typeof(Commands).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The resource {name} is missing from {typeof(Commands).Assembly.GetName().Name}.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r\n", "\n", StringComparison.Ordinal);
    }
}

/// <summary>Paths of Windows put together with <c>\</c> wherever the code runs (the installer runs on Windows; its tests run on Linux too).</summary>
public static class WindowsPath
{
    /// <summary>The parts joined with one <c>\</c> between them.</summary>
    public static string Combine(params string[] parts) => string.Join('\\', parts.Select((part, i) => i == 0 ? part.TrimEnd('\\', '/') : part.Trim('\\', '/')));
}
