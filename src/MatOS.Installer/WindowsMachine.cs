using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32;

namespace MatOS.Installer;

/// <summary>What the installer does to Windows: processes, files, the registry (the state and Installed apps), the Start menu entry, the download, the browser.</summary>
internal sealed class WindowsMachine : IMachine
{
    private const string StateKey = @"SOFTWARE\MatOS";
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MatOS";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(10) };
    private static readonly HttpClient Health = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly Logger _log;

    static WindowsMachine() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public WindowsMachine(Logger log)
    {
        _log = log;
        ProgramFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "MatOS");
        DataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MatOS");
        WslConfigPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".wslconfig");
        UserSid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("The user of this process has no SID.");
    }

    public string ProgramFolder { get; }

    public string DataFolder { get; }

    public string WslConfigPath { get; }

    public string UserSid { get; }

    public static bool IsAdmin
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public async Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        // wsl.exe answers in UTF-8 (WSL_UTF8=1); the tools of Windows in the OEM code page of the console
        var utf8 = command.Environment.ContainsKey("WSL_UTF8");
        var encoding = utf8 ? new UTF8Encoding(false) : Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
        var info = new ProcessStartInfo(command.File)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = command.Stdin is not null,
            StandardOutputEncoding = encoding,
            StandardErrorEncoding = encoding,
        };
        if (command.Stdin is not null)
        {
            info.StandardInputEncoding = new UTF8Encoding(false);
        }

        foreach (var arg in command.Args)
        {
            info.ArgumentList.Add(arg);
        }

        foreach (var (name, value) in command.Environment)
        {
            info.Environment[name] = value;
        }

        _log.Write($"run: {command}");
        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception exception)
        {
            _log.Write($"  could not start: {exception.Message}");
            return new CommandResult(-2, string.Empty, exception.Message);
        }

        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        if (command.Stdin is not null)
        {
            await process.StandardInput.WriteAsync(command.Stdin.AsMemory(), cancellationToken);
            process.StandardInput.Close();
        }

        using var timeout = command.Timeout is { } limit ? new CancellationTokenSource(limit) : new CancellationTokenSource();
        using var both = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await process.WaitForExitAsync(both.Token);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // it ended just now
            }

            _log.Write(cancellationToken.IsCancellationRequested ? "  cancelled" : $"  no answer within {command.Timeout}");
            cancellationToken.ThrowIfCancellationRequested();
            return new CommandResult(-1, await SafeAsync(output), $"No answer within {command.Timeout?.TotalMinutes:0} minutes.");
        }

        var result = new CommandResult(process.ExitCode, Clean(await SafeAsync(output)), Clean(await SafeAsync(error)));
        _log.Write($"  exit {result.ExitCode}{(result.Ok ? string.Empty : ": " + result.Message.ReplaceLineEndings(" | "))}");
        return result;
    }

    public async Task DownloadAsync(Uri url, string path, string sha256, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var part = path + ".part";
        _log.Write($"download {url}");
        try
        {
            using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            await using (var file = File.Create(part))
            {
                await response.Content.CopyToAsync(file, cancellationToken);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or IOException)
        {
            File.Delete(part);
            throw new InstallerException(Texts.Format("error.download", exception.Message));
        }

        string actual;
        await using (var file = File.OpenRead(part))
        {
            actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, cancellationToken));
        }

        if (!actual.Equals(sha256, StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(part);
            _log.Write($"  SHA-256 {actual} differs from {sha256}");
            throw new InstallerException(Texts.Get("error.hash"));
        }

        File.Move(part, path, overwrite: true);
        _log.Write($"  SHA-256 {actual} as expected");
    }

    public async Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await Health.GetAsync(new Uri($"http://localhost:{port}/healthz"), cancellationToken);
            return response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync(cancellationToken)).StartsWith("ok", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default) => Task.Delay(delay, cancellationToken);

    public string? ReadText(string path) => File.Exists(path) ? File.ReadAllText(path) : null;

    public void WriteText(string path, string text, bool utf16 = false)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, utf16 ? new UnicodeEncoding(bigEndian: false, byteOrderMark: true) : new UTF8Encoding(false));
        _log.Write($"wrote {path}");
    }

    public void DeletePath(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
            _log.Write($"deleted {path}");
        }
        else if (File.Exists(path))
        {
            File.Delete(path);
            _log.Write($"deleted {path}");
        }
    }

    public void InstallProgram()
    {
        var source = Environment.ProcessPath ?? throw new InvalidOperationException("The path of this program is unknown.");
        var target = Path.Combine(ProgramFolder, "MatOS.exe");
        Directory.CreateDirectory(ProgramFolder);
        foreach (var old in Directory.GetFiles(ProgramFolder, "MatOS.exe.old-*"))
        {
            TryDelete(old);
        }

        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase))
        {
            _log.Write("the program runs from its folder already");
            return;
        }

        if (File.Exists(target) && !TryDelete(target))
        {
            // the start task runs the older copy: a running exe can be renamed, not overwritten
            File.Move(target, $"{target}.old-{DateTime.UtcNow:yyyyMMddHHmmss}");
        }

        File.Copy(source, target, overwrite: true);
        _log.Write($"copied {source} to {target}");
    }

    public void RemoveProgramLater()
    {
        // cmd waits a moment (this program ends), then deletes both folders
        var info = new ProcessStartInfo("cmd.exe")
        {
            Arguments = $"/d /c ping -n 4 127.0.0.1 >nul & rmdir /s /q \"{ProgramFolder}\" & rmdir /s /q \"{DataFolder}\"",
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetTempPath(),
        };
        Process.Start(info)?.Dispose();
        _log.Write($"{ProgramFolder} and {DataFolder} are deleted when the setup has ended");
    }

    public InstallState? LoadState()
    {
        using var key = Hklm().OpenSubKey(StateKey);
        if (key?.GetValue("Version") is not string version)
        {
            return null;
        }

        return new InstallState
        {
            Version = version,
            Channel = key.GetValue("Channel") as string ?? string.Empty,
            Port = key.GetValue("Port") is int port ? port : InstallerArgs.DefaultPort,
            Docker = Enum.TryParse<DockerSource>(key.GetValue("Docker") as string, out var docker) ? docker : DockerSource.Own,
            DockerCli = key.GetValue("DockerCli") as string,
            Lan = Enum.TryParse<LanMode>(key.GetValue("Lan") as string, out var lan) ? lan : LanMode.Off,
            WslConfigChanged = key.GetValue("WslConfigChanged") is 1,
            MatOSInstalled = key.GetValue("MatOSInstalled") is 1,
            ResumePending = key.GetValue("ResumePending") is 1,
        };
    }

    public void SaveState(InstallState state)
    {
        using var key = Hklm().CreateSubKey(StateKey);
        key.SetValue("Version", state.Version);
        key.SetValue("Channel", state.Channel);
        key.SetValue("Port", state.Port, RegistryValueKind.DWord);
        key.SetValue("Docker", state.Docker.ToString());
        if (state.DockerCli is { } cli)
        {
            key.SetValue("DockerCli", cli);
        }
        else
        {
            key.DeleteValue("DockerCli", throwOnMissingValue: false);
        }

        key.SetValue("Lan", state.Lan.ToString());
        key.SetValue("WslConfigChanged", state.WslConfigChanged ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("MatOSInstalled", state.MatOSInstalled ? 1 : 0, RegistryValueKind.DWord);
        key.SetValue("ResumePending", state.ResumePending ? 1 : 0, RegistryValueKind.DWord);
        _log.Write($"state: {state}");
    }

    public void DeleteState()
    {
        Hklm().DeleteSubKeyTree(StateKey, throwOnMissingSubKey: false);
        _log.Write("state deleted");
    }

    public void Register(UninstallEntry entry)
    {
        using var key = Hklm().CreateSubKey(UninstallKey);
        key.SetValue("DisplayName", entry.DisplayName);
        key.SetValue("DisplayVersion", entry.Version);
        key.SetValue("Publisher", entry.Publisher);
        key.SetValue("DisplayIcon", $"{entry.Exe},0");
        key.SetValue("UninstallString", $"\"{entry.Exe}\" --uninstall");
        key.SetValue("QuietUninstallString", $"\"{entry.Exe}\" --uninstall --quiet");
        key.SetValue("InstallLocation", entry.InstallLocation);
        key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture));
        key.SetValue("URLInfoAbout", "https://github.com/Real-TTX/MatOS");
        key.SetValue("NoModify", 1, RegistryValueKind.DWord);
        key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
        if (File.Exists(entry.Exe))
        {
            key.SetValue("EstimatedSize", (int)(new FileInfo(entry.Exe).Length / 1024), RegistryValueKind.DWord);
        }

        _log.Write($"registered \"{entry.DisplayName}\" {entry.Version} in Installed apps");
    }

    public void Unregister()
    {
        Hklm().DeleteSubKeyTree(UninstallKey, throwOnMissingSubKey: false);
        _log.Write("removed from Installed apps");
    }

    public void CreateStartMenuEntry()
    {
        var exe = Path.Combine(ProgramFolder, "MatOS.exe");
        Shortcut.Create(StartMenuEntry, exe, "--open", Texts.IsGerman ? "MatOS im Browser öffnen" : "Open MatOS in the browser", exe);
        _log.Write($"Start menu entry {StartMenuEntry}");
    }

    public void DeleteStartMenuEntry() => DeletePath(StartMenuEntry);

    public void StartDockerDesktop()
    {
        var desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "Docker Desktop.exe");
        // through explorer: Docker Desktop starts for the signed-in user, not with the rights of the setup
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { desktop }, UseShellExecute = false })?.Dispose();
        _log.Write("started Docker Desktop");
    }

    public void OpenBrowser(string url)
    {
        // through explorer: the browser opens for the signed-in user, not with the rights of the setup
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { url }, UseShellExecute = false })?.Dispose();
        _log.Write($"opened {url}");
    }

    public void Log(string line) => _log.Write(line);

    private static string StartMenuEntry => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), "MatOS.lnk");

    private static RegistryKey Hklm() => RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

    private static string Clean(string text) => text.Replace("\0", string.Empty, StringComparison.Ordinal);

    private static async Task<string> SafeAsync(Task<string> read)
    {
        try
        {
            return await read;
        }
        catch (Exception exception) when (exception is IOException or OperationCanceledException or InvalidOperationException)
        {
            return string.Empty;
        }
    }

    private bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _log.Write($"could not delete {path}: {exception.Message}");
            return false;
        }
    }
}

/// <summary>The log of the setup (<c>C:\ProgramData\MatOS\logs\setup.log</c>) or of the start task (<c>service.log</c>); a line per action, never a secret.</summary>
internal sealed class Logger(string file, bool echo)
{
    private readonly Lock _gate = new();

    public string File => file;

    public void Write(string line)
    {
        var text = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 2 * 1024 * 1024)
                {
                    System.IO.File.Move(file, file + ".1", overwrite: true);
                }

                System.IO.File.AppendAllText(file, text + Environment.NewLine);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // a log that cannot be written stops nothing
            }
        }

        if (echo)
        {
            Console.WriteLine(text);
        }
    }
}
