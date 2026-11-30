using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace MatOS.Installer;

/// <summary>
/// The Windows installer of MatOS (docs/WINDOWS.md). One exe for every start:
///   MatOS-Setup.exe                     the setup window (install, update, repair); asks for administrator rights once, when it starts
///   MatOS-Setup.exe --quiet [--port N] [--no-lan]     the same without a window (SETUP-05): exit code 0 done, 3010 restart needed (it goes on after the next sign-in),
///                                                     2 a check failed, 1 failed, 64 a wrong argument, 1223 no administrator rights given
///   MatOS-Setup.exe --dry-run [--quiet] looks at this computer and shows every step it would do, changes nothing (no administrator rights)
///   MatOS.exe --uninstall [--quiet] [--delete-data] [--remove-docker]   the uninstall (Installed apps runs it)
///   MatOS.exe --service                 the start task: Docker in the distribution MatOS running and kept so
///   MatOS.exe --open                    the Start menu entry: MatOS started if needed, then opened in the browser
///   MatOS.exe --resume [--quiet]        the task after the restart WSL needed
///   MatOS.exe --snapshot &lt;folder&gt;      the setup window as pictures, drawn without a screen from sample data
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] argv)
    {
        if (argv is ["--snapshot", var folder])
        {
            AttachToParentConsole();
            return Snapshot.Run(folder);
        }

        var quietish = argv.Any(a => a.TrimStart('-', '/').ToLowerInvariant() is "quiet" or "q" or "silent" or "dry-run" or "whatif");
        if (quietish)
        {
            AttachToParentConsole();
        }

        InstallerArgs args;
        try
        {
            args = InstallerArgs.Parse(argv);
        }
        catch (InstallerArgsException exception)
        {
            Console.Error.WriteLine(exception.Message);
            if (!quietish)
            {
                MessageBox(exception.Message);
            }

            return 64;
        }

        var info = InstallerInfo.Of(typeof(Program).Assembly);
        var logs = args.DryRun
            ? Path.Combine(Path.GetTempPath(), "MatOS-dry-run.log")
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "MatOS", "logs",
                args.Mode switch { InstallerMode.Service => "service.log", InstallerMode.Open => "open.log", _ => "setup.log" });
        var log = new Logger(logs, echo: false);
        log.Write($"MatOS Setup {info.Version} ({info.Channel}): {string.Join(' ', argv)}");

        try
        {
            switch (args.Mode)
            {
                case InstallerMode.Service:
                    new InstallerRun(new WindowsMachine(log), new WindowsFacts(new WindowsMachine(log), log), info).ServiceAsync().GetAwaiter().GetResult();
                    return 0;
                case InstallerMode.Open:
                    new InstallerRun(new WindowsMachine(log), new WindowsFacts(new WindowsMachine(log), log), info).OpenAsync().GetAwaiter().GetResult();
                    return 0;
            }

            if (!args.DryRun && !WindowsMachine.IsAdmin)
            {
                return Elevate(argv, args.Quiet, log);
            }

            return args.Quiet ? Quiet(args, info, log) : Window(args, info, log);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            log.Write($"failed: {exception}");
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static int Window(InstallerArgs args, InstallerInfo info, Logger log)
    {
        var real = new WindowsMachine(log);
        var facts = new WindowsFacts(real, log);
        IMachine machine = args.DryRun ? DryRun(real, line => log.Write(line)) : real;
        var dockerDesktop = File.Exists(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Docker", "Docker", "Docker Desktop.exe"));
        return SetupApp.Run((_, desktop) =>
        {
            var view = args.Mode == InstallerMode.Uninstall
                ? SetupView.ForUninstall(args, machine, facts, info)
                : SetupView.ForInstall(args, machine, facts, info, dockerDesktop);
            view.Window.Finished += (_, _) =>
            {
                log.Write($"window closed: exit code {view.ExitCode}{(view.Window.Error is { } error ? ", " + error : string.Empty)}");
                desktop.Shutdown(view.ExitCode);
            };
            view.Window.Show();
        });
    }

    private static int Quiet(InstallerArgs args, InstallerInfo info, Logger log)
    {
        var real = new WindowsMachine(log);
        var reader = new WindowsFacts(real, log);
        IMachine machine = args.DryRun ? DryRun(real, Console.WriteLine) : real;
        var progress = new ConsoleProgress();
        Console.WriteLine($"MatOS Setup {info.Version} ({info.Channel}){(args.DryRun ? " - dry run, nothing is changed" : string.Empty)}");
        try
        {
            if (args.Mode == InstallerMode.Uninstall)
            {
                new InstallerRun(machine, reader, info).UninstallAsync(args, progress).GetAwaiter().GetResult();
                Console.WriteLine(Texts.Get("ui.finish.uninstall"));
                return 0;
            }

            var facts = reader.ReadAsync().GetAwaiter().GetResult();
            var choices = Checks.Choose(facts, args);
            var checks = Checks.Evaluate(facts, args, choices);
            foreach (var check in checks)
            {
                Console.WriteLine($"[{check.State.ToString().ToLowerInvariant()}] {check.Title} - {check.Text}");
            }

            if (!Checks.CanInstall(checks))
            {
                Console.Error.WriteLine(Texts.Get("error.checks"));
                return 2;
            }

            var outcome = new InstallerRun(machine, args.DryRun ? new DryRunFacts(facts) : reader, info).InstallAsync(args, facts, progress).GetAwaiter().GetResult();
            if (outcome == InstallOutcome.RestartRequired)
            {
                Console.WriteLine(Texts.Get("ui.finish.restart"));
                return 3010;
            }

            Console.WriteLine(Texts.Format("ui.finish", InstallerRun.Url(choices.Port)));
            return 0;
        }
        catch (InstallerException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
    }

    private static DryRunMachine DryRun(WindowsMachine real, Action<string> write) =>
        new(real.ProgramFolder, real.DataFolder, real.WslConfigPath, real.UserSid, write, real.ReadText) { State = real.LoadState() };

    // The setup asks for administrator rights once, when it starts (SETUP-03): the same exe again, elevated, and its exit code.
    private static int Elevate(string[] argv, bool quiet, Logger log)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            Arguments = string.Join(' ', argv.Select(Quote)),
        };
        try
        {
            using var process = Process.Start(info)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            log.Write("administrator rights were not given");
            Console.Error.WriteLine(Texts.Get("ui.elevationDenied"));
            if (!quiet)
            {
                MessageBox(Texts.Get("ui.elevationDenied"));
            }

            return 1223;
        }
    }

    private static string Quote(string arg) => arg.Length > 0 && !arg.Any(c => char.IsWhiteSpace(c) || c == '"') ? arg : "\"" + arg.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    // A windowed exe started in a terminal writes there (the output of --quiet and --dry-run); output into a pipe or a file has somewhere to go already.
    private static void AttachToParentConsole()
    {
        if (!Console.IsOutputRedirected && AttachConsole(-1))
        {
            var output = new StreamWriter(Console.OpenStandardOutput(), Console.OutputEncoding) { AutoFlush = true };
            Console.SetOut(output);
            Console.SetError(output);
            Console.WriteLine();
        }
    }

    private static void MessageBox(string text) => MessageBoxW(IntPtr.Zero, text, "MatOS Setup", 0x10);

    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hwnd, string text, string caption, uint type);

    /// <summary>The lines of the work on the console: one line when a step starts, ends or fails.</summary>
    private sealed class ConsoleProgress : IProgress<StepReport>
    {
        public void Report(StepReport value)
        {
            var mark = value.State switch
            {
                StepState.Running => "...",
                StepState.Done => "done",
                StepState.Failed => "FAILED",
                _ => null,
            };
            if (mark is not null)
            {
                Console.WriteLine($"[{mark}] {value.Text}");
            }
        }
    }
}
