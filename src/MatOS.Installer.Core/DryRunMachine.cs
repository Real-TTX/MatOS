namespace MatOS.Installer;

/// <summary>
/// The dry run (<c>--dry-run</c>): the installer goes through every step with the facts of this computer, but nothing is changed. Every action becomes a line "would …"; commands answer
/// as if they had worked (the distribution's address, an empty Docker), MatOS answers at once and no time is waited. The file reads go to the real files (only reading).
/// </summary>
public sealed class DryRunMachine(string programFolder, string dataFolder, string wslConfigPath, string userSid, Action<string> write, Func<string, string?>? read = null) : IMachine
{
    /// <summary>Every line the dry run wrote, in order.</summary>
    public List<string> Lines { get; } = [];

    /// <summary>The state of an install that is there (read from the real registry), so that an uninstall dry run shows what it would remove.</summary>
    public InstallState? State { get; init; }

    /// <inheritdoc />
    public string ProgramFolder => programFolder;

    /// <inheritdoc />
    public string DataFolder => dataFolder;

    /// <inheritdoc />
    public string WslConfigPath => wslConfigPath;

    /// <inheritdoc />
    public string UserSid => userSid;

    /// <inheritdoc />
    public Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        Would($"run: {command}");
        var answer = command.Args.Contains("ip") ? "172.24.160.2"
            : command.Args.Contains("--list") ? string.Empty
            : command.Args.Contains(Commands.DockerVersionFormat) ? "29.0.0 linux"
            : string.Empty;

        // "docker container inspect matos": no container yet, so the dry run shows how it would be made
        var exit = command.Args.Count > 1 && command.Args[0] == "container" && command.Args[1] == "inspect" ? 1 : 0;
        return Task.FromResult(new CommandResult(exit, answer, string.Empty));
    }

    /// <inheritdoc />
    public Task DownloadAsync(Uri url, string path, string sha256, CancellationToken cancellationToken = default)
    {
        Would($"download {url} to {path} and check SHA-256 {sha256}");
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken = default)
    {
        Would($"wait until {InstallerRun.Url(port)}healthz answers");
        return Task.FromResult(true);
    }

    /// <inheritdoc />
    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <inheritdoc />
    public string? ReadText(string path) => read?.Invoke(path);

    /// <inheritdoc />
    public void WriteText(string path, string text, bool utf16 = false) => Would($"write {path} ({text.Length} characters{(utf16 ? ", UTF-16" : string.Empty)})");

    /// <inheritdoc />
    public void DeletePath(string path) => Would($"delete {path} (if it exists)");

    /// <inheritdoc />
    public void InstallProgram() => Would($"copy this program to {WindowsPath.Combine(programFolder, "MatOS.exe")}");

    /// <inheritdoc />
    public void RemoveProgramLater() => Would($"delete {programFolder} and {dataFolder} after the uninstall");

    /// <inheritdoc />
    public InstallState? LoadState() => State;

    /// <inheritdoc />
    public void SaveState(InstallState state) => Would($"keep the state in HKLM\\SOFTWARE\\MatOS: {state}");

    /// <inheritdoc />
    public void DeleteState() => Would("delete HKLM\\SOFTWARE\\MatOS");

    /// <inheritdoc />
    public void Register(UninstallEntry entry) => Would($"register \"{entry.DisplayName}\" {entry.Version} in Installed apps");

    /// <inheritdoc />
    public void Unregister() => Would("remove the entry in Installed apps");

    /// <inheritdoc />
    public void CreateStartMenuEntry() => Would("create the Start menu entry \"MatOS\"");

    /// <inheritdoc />
    public void DeleteStartMenuEntry() => Would("delete the Start menu entry \"MatOS\"");

    /// <inheritdoc />
    public void StartDockerDesktop() => Would("start Docker Desktop");

    /// <inheritdoc />
    public void OpenBrowser(string url) => Would($"open {url}");

    /// <inheritdoc />
    public void Log(string line) => Lines.Add("  " + line);

    private void Would(string line)
    {
        Lines.Add("would " + line);
        write("would " + line);
    }
}

/// <summary>The facts of the dry run: the real ones first, and after "switch on WSL" WSL as if it had needed no restart, so that the dry run shows every step.</summary>
public sealed class DryRunFacts(SystemFacts facts) : IFactsReader
{
    /// <inheritdoc />
    public Task<SystemFacts> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(facts with
    {
        WslInstalled = true,
        WslFeature = FeatureState.Enabled,
        VirtualMachinePlatform = FeatureState.Enabled,
    });
}
