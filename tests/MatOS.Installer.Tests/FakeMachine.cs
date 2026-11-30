using MatOS.Installer;

namespace MatOS.Installer.Tests;

/// <summary>A computer for the tests: it records every command and action, answers commands through <see cref="Answer"/>, and moves its clock on every wait.</summary>
internal sealed class FakeMachine : IMachine
{
    public List<Command> Commands { get; } = [];

    public List<string> Actions { get; } = [];

    public Dictionary<string, string> Files { get; } = new(StringComparer.OrdinalIgnoreCase);

    public InstallState? State { get; set; }

    public UninstallEntry? Entry { get; private set; }

    public bool Healthy { get; set; } = true;

    public FakeClock Clock { get; } = new();

    /// <summary>The answer to a command; null: exit code 0 and nothing said.</summary>
    public Func<Command, CommandResult?> Answer { get; set; } = _ => null;

    public string ProgramFolder => @"C:\Program Files\MatOS";

    public string DataFolder => @"C:\ProgramData\MatOS";

    public string WslConfigPath => @"C:\Users\Anna\.wslconfig";

    public string UserSid => "S-1-5-21-1000";

    public IEnumerable<string> Lines => Commands.Select(c => c.ToString());

    public bool Ran(string part) => Lines.Any(l => l.Contains(part, StringComparison.Ordinal));

    public int IndexOf(string part) => Lines.ToList().FindIndex(l => l.Contains(part, StringComparison.Ordinal));

    public Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken = default)
    {
        Commands.Add(command);
        if (command.Args.Contains("keepalive"))
        {
            // the start task's keepalive "runs" until the test stops the service
            KeepAlive?.Invoke();
        }

        return Task.FromResult(Answer(command) ?? new CommandResult(0, string.Empty, string.Empty));
    }

    public Action? KeepAlive { get; set; }

    public Task DownloadAsync(Uri url, string path, string sha256, CancellationToken cancellationToken = default)
    {
        Actions.Add($"download {url} {sha256}");
        return Task.CompletedTask;
    }

    public Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken = default)
    {
        Actions.Add($"healthz {port}");
        return Task.FromResult(Healthy);
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default)
    {
        Clock.Advance(delay);
        return Task.CompletedTask;
    }

    public string? ReadText(string path) => Files.TryGetValue(path, out var text) ? text : null;

    public void WriteText(string path, string text, bool utf16 = false)
    {
        Files[path] = text;
        Actions.Add($"write {path}{(utf16 ? " utf16" : string.Empty)}");
    }

    public void DeletePath(string path)
    {
        Files.Remove(path);
        Actions.Add($"delete {path}");
    }

    public void InstallProgram() => Actions.Add("install program");

    public void RemoveProgramLater() => Actions.Add("remove program later");

    public InstallState? LoadState() => State;

    public void SaveState(InstallState state)
    {
        State = state;
        Actions.Add("save state");
    }

    public void DeleteState()
    {
        State = null;
        Actions.Add("delete state");
    }

    public void Register(UninstallEntry entry)
    {
        Entry = entry;
        Actions.Add($"register {entry.DisplayName}");
    }

    public void Unregister()
    {
        Entry = null;
        Actions.Add("unregister");
    }

    public void CreateStartMenuEntry() => Actions.Add("start menu entry");

    public void DeleteStartMenuEntry() => Actions.Add("delete start menu entry");

    public void StartDockerDesktop() => Actions.Add("start docker desktop");

    public void OpenBrowser(string url) => Actions.Add($"open {url}");

    public void Log(string line)
    {
    }
}

/// <summary>A clock the fake machine moves on every wait.</summary>
internal sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>Facts that change after "switch on WSL" as a test says.</summary>
internal sealed class FakeFacts(Func<int, SystemFacts> read) : IFactsReader
{
    private int _reads;

    public Task<SystemFacts> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(read(++_reads));
}

/// <summary>Collects the lines of the progress list.</summary>
internal sealed class Lines : IProgress<StepReport>
{
    public List<StepReport> Reports { get; } = [];

    public void Report(StepReport value) => Reports.Add(value);
}

internal static class Sample
{
    public static readonly InstallerInfo Info = new("0.1.120-20261130", "release");

    /// <summary>Windows 11 23H2, ready for WSL 2, no Docker, nothing installed.</summary>
    public static SystemFacts Facts => new()
    {
        WindowsName = "Windows 11 Pro",
        DisplayVersion = "23H2",
        WindowsBuild = 22631,
        Architecture = "X64",
        IsAdmin = true,
        HypervisorPresent = true,
        VirtualizationFirmwareEnabled = false,
        FreeBytes = 200L * 1024 * 1024 * 1024,
        WslFeature = FeatureState.Enabled,
        VirtualMachinePlatform = FeatureState.Enabled,
        WslInstalled = true,
        WslVersion = "2.7.3.0",
        BusyPorts = new HashSet<int> { 135, 445 },
    };

    public static SystemFacts NoWsl => Facts with
    {
        WslFeature = FeatureState.Disabled,
        VirtualMachinePlatform = FeatureState.Disabled,
        WslInstalled = false,
        WslVersion = null,
        HypervisorPresent = false,
        VirtualizationFirmwareEnabled = true,
    };
}
