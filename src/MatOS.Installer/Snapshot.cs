using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Styling;
using Avalonia.Threading;
using MatDesktop;

namespace MatOS.Installer;

/// <summary>
/// <c>MatOS.Installer.exe --snapshot &lt;folder&gt;</c>: every page of the setup window as a picture, drawn without a screen (Avalonia's headless platform with Skia), in light and dark and
/// in German, from sample data (never from this computer), and nothing is installed: the work runs against the dry run.
/// </summary>
internal static class Snapshot
{
    public static int Run(string folder)
    {
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        SetupApp.Started = null;
        AppBuilder.Configure<SetupApp>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .SetupWithoutStarting();
        AvaloniaSynchronizationContext.InstallIfNeeded();
        MatWindow.DefaultIcon = null;

        var written = 0;
        try
        {
            foreach (var (language, theme) in new[] { ("en", "light"), ("en", "dark"), ("de", "light") })
            {
                Texts.Language = language;
                MatText.Language = language;
                Application.Current!.RequestedThemeVariant = theme == "dark" ? ThemeVariant.Dark : ThemeVariant.Light;
                written += Render(folder, $"{language}-{theme}");
            }
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine("Snapshot failed: " + exception);
            return 1;
        }

        Console.WriteLine($"{written} pictures in {folder}");
        return 0;
    }

    private static readonly InstallerInfo Info = new("0.1.120-20261130", "release");

    private static SystemFacts Facts(bool good = true) => new()
    {
        WindowsName = "Windows 11 Pro",
        DisplayVersion = "24H2",
        WindowsBuild = 26100,
        Architecture = "X64",
        IsAdmin = true,
        HypervisorPresent = good,
        VirtualizationFirmwareEnabled = good,
        SystemDrive = "C:",
        FreeBytes = good ? 182L * 1024 * 1024 * 1024 : 6L * 1024 * 1024 * 1024,
        WslFeature = FeatureState.Disabled,
        VirtualMachinePlatform = FeatureState.Disabled,
        BusyPorts = new HashSet<int> { 135, 445 },
    };

    private static int Render(string folder, string suffix)
    {
        var count = 0;
        void Shot(string name, Window window, Func<bool>? until = null)
        {
            if (!window.IsVisible)
            {
                window.Show();
            }

            Settle(until);
            var picture = window.CaptureRenderedFrame() ?? throw new InvalidOperationException(name + ": no picture was drawn");
            var file = Path.Combine(folder, $"{name}-{suffix}.png");
            picture.Save(file);
            var scroll = window.GetVisualDescendantsOf<ScrollViewer>().FirstOrDefault();
            var fits = scroll is null ? string.Empty : $" - content {scroll.Extent.Height:0} px in {scroll.Viewport.Height:0} px{(scroll.Extent.Height > scroll.Viewport.Height + 0.5 ? ", scrolls" : string.Empty)}";
            Console.WriteLine($"{Path.GetFileName(file)}: {picture.PixelSize.Width}x{picture.PixelSize.Height}{fits}");
            window.Close();
            Settle();
            count++;
        }

        var args = new InstallerArgs();

        // Welcome: the checks of a ready computer (WSL still to switch on), and of one that is not
        var view = SetupView.ForInstall(args, new SampleMachine(null), new SampleFacts(Facts()), Info, dockerDesktopInstalled: false);
        Shot("setup-welcome", view.Window, () => view.Window.PrimaryButton.IsEnabled);
        view = SetupView.ForInstall(args, new SampleMachine(null), new SampleFacts(Facts(good: false)), Info, dockerDesktopInstalled: false);
        Shot("setup-welcome-failed", view.Window, () => view.Window.GetVisualDescendantsOf<MatIcon>().Any(i => i.Icon == "x-circle"));

        view = SetupView.ForInstall(args, new SampleMachine(null), new SampleFacts(Facts()), Info, dockerDesktopInstalled: false);
        view.Window.Show();
        Settle(() => view.Window.PrimaryButton.IsEnabled);
        view.Window.GoTo(MatSetupStepKind.Options);
        Shot("setup-options", view.Window);

        // Progress: the work waits for MatOS to answer
        var ready = Facts() with { WslInstalled = true, WslVersion = "2.7.3.0", WslFeature = FeatureState.Enabled, VirtualMachinePlatform = FeatureState.Enabled };
        view = SetupView.ForInstall(args, new SampleMachine(null) { HoldHealth = true }, new SampleFacts(ready), Info, dockerDesktopInstalled: false);
        view.Window.Show();
        Settle(() => view.Window.PrimaryButton.IsEnabled);
        _ = view.Window.RunAsync();
        Shot("setup-progress", view.Window, () => view.Window.ProgressLines.Any(l => l.State == MatSetupStepState.Running && l.Step.Contains("8030", StringComparison.Ordinal)));

        // Finish: ready, and the restart WSL needs
        view = SetupView.ForInstall(args, new SampleMachine(null), new SampleFacts(ready), Info, dockerDesktopInstalled: false);
        view.Window.Show();
        Settle(() => view.Window.PrimaryButton.IsEnabled);
        _ = view.Window.RunAsync();
        Shot("setup-finish", view.Window, () => view.Window.CurrentStep.Kind == MatSetupStepKind.Finish);
        view = SetupView.ForInstall(args, new SampleMachine(null), new SampleFacts(Facts()), Info, dockerDesktopInstalled: false);
        view.Window.Show();
        Settle(() => view.Window.PrimaryButton.IsEnabled);
        _ = view.Window.RunAsync();
        Shot("setup-restart", view.Window, () => view.Window.CurrentStep.Kind == MatSetupStepKind.Finish);

        // An update of an older install, and the uninstall
        var installed = new InstallState { Version = "0.1.61-20261128", Channel = "release", Port = 8030, Docker = DockerSource.Own, Lan = LanMode.Mirrored, MatOSInstalled = true };
        view = SetupView.ForInstall(args, new SampleMachine(installed), new SampleFacts(ready with { DistroExists = true, Installed = installed }), Info, dockerDesktopInstalled: false);
        Shot("setup-update", view.Window, () => view.Window.PrimaryButton.IsEnabled);
        view = SetupView.ForUninstall(args with { Mode = InstallerMode.Uninstall }, new SampleMachine(installed with { Version = Info.Version }), new SampleFacts(ready), Info);
        Shot("uninstall", view.Window);
        return count;
    }

    // Lets the layout, the drawing and the work in the background happen, as a screen's ticks would.
    private static void Settle(Func<bool>? until = null)
    {
        for (var i = 0; i < 400; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            if (i >= 6 && (until is null || until()))
            {
                break;
            }

            Thread.Sleep(5);
        }

        Dispatcher.UIThread.RunJobs();
    }

    private static IEnumerable<T> GetVisualDescendantsOf<T>(this Visual root)
        where T : Visual
    {
        foreach (var child in Avalonia.VisualTree.VisualExtensions.GetVisualChildren(root))
        {
            if (child is T match)
            {
                yield return match;
            }

            foreach (var deeper in child.GetVisualDescendantsOf<T>())
            {
                yield return deeper;
            }
        }
    }

    private sealed class SampleFacts(SystemFacts facts) : IFactsReader
    {
        public Task<SystemFacts> ReadAsync(CancellationToken cancellationToken = default) => Task.FromResult(facts);
    }

    // The dry run with sample folders; HoldHealth: MatOS never answers (the picture of Progress).
    private sealed class SampleMachine(InstallState? state) : IMachine
    {
        private readonly DryRunMachine _dry = new(@"C:\Program Files\MatOS", @"C:\ProgramData\MatOS", @"C:\Users\Anna\.wslconfig", "S-1-5-21-1000", _ => { }) { State = state };

        public bool HoldHealth { get; init; }

        public string ProgramFolder => _dry.ProgramFolder;

        public string DataFolder => _dry.DataFolder;

        public string WslConfigPath => _dry.WslConfigPath;

        public string UserSid => _dry.UserSid;

        public Task<CommandResult> RunAsync(Command command, CancellationToken cancellationToken = default) => _dry.RunAsync(command, cancellationToken);

        public Task DownloadAsync(Uri url, string path, string sha256, CancellationToken cancellationToken = default) => _dry.DownloadAsync(url, path, sha256, cancellationToken);

        public Task<bool> IsHealthyAsync(int port, CancellationToken cancellationToken = default)
            => HoldHealth ? new TaskCompletionSource<bool>().Task : _dry.IsHealthyAsync(port, cancellationToken);

        public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public string? ReadText(string path) => null;

        public void WriteText(string path, string text, bool utf16 = false) => _dry.WriteText(path, text, utf16);

        public void DeletePath(string path) => _dry.DeletePath(path);

        public void InstallProgram() => _dry.InstallProgram();

        public void RemoveProgramLater() => _dry.RemoveProgramLater();

        public InstallState? LoadState() => _dry.LoadState();

        public void SaveState(InstallState state) => _dry.SaveState(state);

        public void DeleteState() => _dry.DeleteState();

        public void Register(UninstallEntry entry) => _dry.Register(entry);

        public void Unregister() => _dry.Unregister();

        public void CreateStartMenuEntry() => _dry.CreateStartMenuEntry();

        public void DeleteStartMenuEntry() => _dry.DeleteStartMenuEntry();

        public void StartDockerDesktop() => _dry.StartDockerDesktop();

        public void OpenBrowser(string url) => _dry.OpenBrowser(url);

        public void Log(string line) => _dry.Log(line);
    }
}
