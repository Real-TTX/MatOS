using System.Text;

namespace MatOS.Installer;

/// <summary>A program the installer runs: the file, its arguments (passed one by one, never joined into a shell line), what goes to its input, how long it may take.</summary>
public sealed record Command(string File, IReadOnlyList<string> Args, string? Stdin = null, TimeSpan? Timeout = null)
{
    /// <summary>Variables for the process (wsl.exe gets <c>WSL_UTF8=1</c>, so that its answers are UTF-8 and not UTF-16).</summary>
    public IReadOnlyDictionary<string, string> Environment { get; init; } = new Dictionary<string, string>();

    /// <summary>The command as a line for the log and the dry run (arguments with a space in quotes).</summary>
    public override string ToString()
    {
        var line = new StringBuilder(File);
        foreach (var arg in Args)
        {
            line.Append(' ').Append(arg.Length == 0 || arg.Any(char.IsWhiteSpace) ? $"\"{arg}\"" : arg);
        }

        return Stdin is null ? line.ToString() : line.Append(" < (").Append(Stdin.Length).Append(" characters)").ToString();
    }
}

/// <summary>What a command answered.</summary>
public sealed record CommandResult(int ExitCode, string Output, string Error)
{
    /// <summary>Exit code 0.</summary>
    public bool Ok => ExitCode == 0;

    /// <summary>The error output, else the output: what to tell when it failed (the last lines).</summary>
    public string Message
    {
        get
        {
            var text = string.IsNullOrWhiteSpace(Error) ? Output : Error;
            var lines = text.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            return string.Join(Environment.NewLine, lines.TakeLast(6));
        }
    }
}

/// <summary>The entry of MatOS in "Installed apps" (SETUP-04).</summary>
public sealed record UninstallEntry(string DisplayName, string Version, string Publisher, string Exe, string InstallLocation);

/// <summary>
/// Everything the installer does to the computer, behind one interface: the Windows implementation in src/MatOS.Installer, the dry run (<see cref="DryRunMachine"/>) and the fakes
/// of the tests. <see cref="InstallerRun"/> decides, this does.
/// </summary>
public interface IMachine
{
    /// <summary><c>C:\Program Files\MatOS</c>: the program (MatOS.exe), the compose file for an existing Docker.</summary>
    string ProgramFolder { get; }

    /// <summary><c>C:\ProgramData\MatOS</c>: the WSL distribution (wsl\), the logs, the downloads, the task definitions.</summary>
    string DataFolder { get; }

    /// <summary>The .wslconfig of the user who installs (<c>%UserProfile%\.wslconfig</c>).</summary>
    string WslConfigPath { get; }

    /// <summary>The SID of the user who installs: the tasks run as this user (the WSL distribution belongs to them).</summary>
    string UserSid { get; }

    /// <summary>Runs a program and waits for it (or its timeout: then exit code -1).</summary>
    Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken = default);

    /// <summary>Downloads a file and checks its SHA-256; a file that differs is deleted and the download fails (SETUP-06).</summary>
    Task DownloadAsync(Uri url, string path, string sha256, CancellationToken cancellationToken = default);

    /// <summary>Whether <c>http://localhost:&lt;port&gt;/healthz</c> answers <c>ok …</c>.</summary>
    Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken = default);

    /// <summary>Waits (the dry run and the tests do not).</summary>
    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default);

    /// <summary>The text of a file, or null when it does not exist.</summary>
    string? ReadText(string path);

    /// <summary>Writes a file (the folder is made); UTF-16 for the task definitions of schtasks, else UTF-8 without BOM.</summary>
    void WriteText(string path, string text, bool utf16 = false);

    /// <summary>Deletes a file or a folder; nothing when it does not exist.</summary>
    void DeletePath(string path);

    /// <summary>Copies this program to <c>ProgramFolder\MatOS.exe</c> (a running older copy is moved aside first).</summary>
    void InstallProgram();

    /// <summary>Deletes the program folder and the data folder once this process has ended (the uninstall that leaves nothing).</summary>
    void RemoveProgramLater();

    /// <summary>What an earlier install left, or null.</summary>
    InstallState? LoadState();

    /// <summary>Keeps the state.</summary>
    void SaveState(InstallState state);

    /// <summary>Deletes the state.</summary>
    void DeleteState();

    /// <summary>Writes the entry in Installed apps.</summary>
    void Register(UninstallEntry entry);

    /// <summary>Removes the entry in Installed apps.</summary>
    void Unregister();

    /// <summary>The Start menu entry "MatOS" (for every user): <c>MatOS.exe --open</c>.</summary>
    void CreateStartMenuEntry();

    /// <summary>Removes the Start menu entry.</summary>
    void DeleteStartMenuEntry();

    /// <summary>Starts Docker Desktop for the signed-in user (not elevated).</summary>
    void StartDockerDesktop();

    /// <summary>Opens an address in the default browser.</summary>
    void OpenBrowser(string url);

    /// <summary>A line of the log.</summary>
    void Log(string line);
}

/// <summary>Reads the facts of this computer (again: after WSL was switched on, the installer looks once more).</summary>
public interface IFactsReader
{
    /// <summary>The facts as they are now.</summary>
    Task<SystemFacts> ReadAsync(CancellationToken cancellationToken = default);
}
