using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using MatDesktop;

namespace MatOS.Installer;

/// <summary>
/// The setup of MatOS in MatDesktop's setup window (SETUP-01, SETUP-02): one window for installing, updating and removing, 600 × 560, the version in the footer (SETUP-07).
///   Setup:     Welcome (what happens, and the checks of this computer: a failed one in plain words, Install stays off) -> Options (reachable from the network) -> Progress -> Finish
///   Update:    the installed and the new version, nothing asked -> Progress -> Finish
///   Resume:    after the restart WSL needed: straight to Progress
///   Uninstall: what goes, "Also delete the data of MatOS" (off), "Also remove Docker" (off) -> Progress -> Finish
/// The window only asks and shows; the work is <see cref="InstallerRun"/>.
/// </summary>
internal sealed class SetupView
{
    private readonly StackPanel _checks = new() { Spacing = 6 };
    private readonly StackPanel _finishExtra = new() { Spacing = 12 };
    private readonly ToggleSwitch _removeDocker = new() { IsChecked = false, OnContent = string.Empty, OffContent = string.Empty };
    private SystemFacts? _facts;
    private bool _ready;

    private SetupView(IMachine machine)
    {
        Machine = machine;
    }

    public MatSetupWindow Window { get; private set; } = null!;

    public IMachine Machine { get; }

    /// <summary>The exit code of the program after the window: 0 done, 3010 a restart is needed, 1 failed, 1602 cancelled.</summary>
    public int ExitCode => Window.Succeeded ? (Outcome == InstallOutcome.RestartRequired ? 3010 : 0) : Window.Error is null ? 1602 : 1;

    public InstallOutcome? Outcome { get; private set; }

    public string? Url { get; private set; }

    /// <summary>The window of an install, an update or the resume after the restart. <paramref name="factsReader"/> reads this computer (in the background, when the window opens).</summary>
    public static SetupView ForInstall(InstallerArgs args, IMachine machine, IFactsReader factsReader, InstallerInfo info, bool dockerDesktopInstalled)
    {
        var view = new SetupView(machine);
        var installed = machine.LoadState();
        var resume = args.Mode == InstallerMode.Resume || installed?.ResumePending == true;
        var update = !resume && installed is { MatOSInstalled: true } && InstallerInfo.IsOlder(installed.Version, info.Version);
        var repair = !resume && !update && installed is { MatOSInstalled: true };
        var existingDocker = installed is not null ? installed.Docker == DockerSource.Existing : dockerDesktopInstalled;
        var mode = update ? MatSetupMode.Update : MatSetupMode.Setup;

        var welcome = new StackPanel { Spacing = 0 };
        if (args.DryRun)
        {
            welcome.Children.Add(new Notice(Texts.Get("ui.dryRun"), "Warning"));
        }

        if (update)
        {
            welcome.Children.Add(new Notice(Texts.Get("ui.update")));
        }

        welcome.Children.Add(new TextBlock { Text = Texts.Get("ui.checks"), Margin = new Thickness(0, 4, 0, 8) }.Themed("MatText.FieldLabel"));
        welcome.Children.Add(view._checks);
        view._checks.Children.Add(new TextBlock { Text = "…" }.Themed("MatText.Muted"));

        var steps = new List<MatSetupStep>
        {
            MatSetupStep.Welcome(
                Texts.Get(resume ? "check.wsl.pending" : repair ? "ui.welcome.repair" : existingDocker ? "ui.welcome.existing" : "ui.welcome"),
                welcome),
        };
        var lanOn = installed is null || installed.Lan != LanMode.Off;
        if (mode == MatSetupMode.Setup && !resume && !existingDocker)
        {
            var mirrored = Environment.OSVersion.Version.Build >= 22621;
            steps.Add(MatSetupStep.WithOptions(null, new MatSetupOption("lan", Texts.Get("ui.option.lan"), Texts.Get(mirrored ? "ui.option.lan.mirrored" : "ui.option.lan.portProxy"), lanOn)));
        }

        var finish = MatSetupStep.Finish(string.Empty, offersStart: true, content: view._finishExtra);
        view.Window = new MatSetupWindow(new MatSetup("MatOS", info.Version, info.Channel, mode, steps, async run =>
        {
            var facts = view._facts ?? throw new InstallerException(Texts.Get("error.checks"));
            var lan = run.Options.TryGetValue("lan", out var on) ? on : lanOn;
            var work = new InstallerRun(machine, args.DryRun ? new DryRunFacts(facts) : factsReader, info);
            var progress = new WindowProgress(run.Progress);
            var outcome = await Task.Run(() => work.InstallAsync(args with { Lan = lan }, facts, progress));
            view.Outcome = outcome;
            var port = Checks.Choose(facts, args with { Lan = lan }).Port;
            view.Url = InstallerRun.Url(port);
            if (outcome == InstallOutcome.RestartRequired)
            {
                finish.Text = Texts.Get("ui.finish.restart");
                finish.OffersStart = false;
                var restart = new Button { Content = Texts.Get("ui.restartNow"), HorizontalAlignment = HorizontalAlignment.Left }.Themed("MatButton.Primary");
                restart.Click += (_, _) => view.Restart(args.DryRun);
                view._finishExtra.Children.Add(restart);
            }
            else
            {
                finish.Text = Texts.Format("ui.finish", view.Url);
            }
        })
        {
            Logo = Logo.Picture(),
            InstalledVersion = installed?.Version,
            Finish = finish,
        });

        view.HoldInstallUntilReady();
        view.Window.Opened += async (_, _) =>
        {
            await view.ReadFactsAsync(factsReader, args);
            if (resume && view._ready)
            {
                await view.Window.RunAsync();
            }
        };
        // MatDesktop titles a Finish that worked "MatOS is ready": after a run that needs the restart it says what comes instead
        view.Window.PrimaryButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == ContentControl.ContentProperty && view.Outcome == InstallOutcome.RestartRequired && view.Window.CurrentStep.Kind == MatSetupStepKind.Finish)
            {
                var ready = MatText.Format("setup.finish.setup", "MatOS");
                foreach (var title in view.Window.GetLogicalDescendants().OfType<TextBlock>().Where(t => t.Text == ready))
                {
                    title.Text = Texts.Get("ui.finish.restartTitle");
                }
            }
        };
        view.Window.Finished += (_, _) =>
        {
            if (view.Window.StartNow && view.Url is { } url)
            {
                machine.OpenBrowser(url);
            }
        };
        return view;
    }

    /// <summary>The window of the uninstall.</summary>
    public static SetupView ForUninstall(InstallerArgs args, IMachine machine, IFactsReader factsReader, InstallerInfo info)
    {
        var view = new SetupView(machine);
        var state = machine.LoadState();
        var own = state is null || state.Docker == DockerSource.Own;
        var dockerOnly = state is { MatOSInstalled: false } && own;
        var step = MatSetupStep.Uninstall(Texts.Get(dockerOnly ? "ui.uninstall.dockerOnly" : "ui.uninstall"));
        if (state is { Docker: DockerSource.Own })
        {
            Avalonia.Automation.AutomationProperties.SetName(view._removeDocker, Texts.Get("ui.removeDocker"));
            step.Content = new Border
            {
                Padding = new Thickness(0, 12, 0, 0),
                Child = new Border
                {
                    Padding = new Thickness(16, 0),
                    Child = new MatSettingRow
                    {
                        Title = Texts.Get("ui.removeDocker"),
                        Description = Texts.Get("ui.removeDocker.text"),
                        Content = view._removeDocker,
                        BorderThickness = new Thickness(0),
                    },
                }.Themed("MatCard"),
            };
        }

        var finish = MatSetupStep.Finish(string.Empty, offersStart: false);
        view.Window = new MatSetupWindow(new MatSetup("MatOS", state?.Version is { Length: > 0 } version ? version : info.Version, state?.Channel is { Length: > 0 } channel ? channel : info.Channel,
            MatSetupMode.Uninstall, [step], async run =>
            {
                var removeDocker = view._removeDocker.IsChecked == true;
                var work = new InstallerRun(machine, factsReader, info);
                await Task.Run(() => work.UninstallAsync(args with { DeleteData = run.DeleteData, RemoveDocker = removeDocker }, new WindowProgress(run.Progress)));
                finish.Text = Texts.Get(own && !removeDocker ? "ui.finish.uninstallKeep" : "ui.finish.uninstall");
            })
        {
            Logo = Logo.Picture(),
            Finish = finish,
            DeleteDataText = Texts.Get("ui.deleteData"),
            DeleteDataDescription = Texts.Get("ui.deleteData.text"),
        });
        return view;
    }

    /// <summary>Reads the facts (in the background), shows the checks, and lets Install on only when none failed.</summary>
    public async Task ReadFactsAsync(IFactsReader factsReader, InstallerArgs args)
    {
        SystemFacts facts;
        try
        {
            facts = await Task.Run(() => factsReader.ReadAsync());
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Machine.Log($"reading the facts failed: {exception}");
            _checks.Children.Clear();
            _checks.Children.Add(new Notice(exception.Message, "Danger"));
            return;
        }

        _facts = facts;
        var checks = Checks.Evaluate(facts, args, Checks.Choose(facts, args));
        _checks.Children.Clear();
        // what is fine in two columns (the title says it), what is not with its sentence across the width
        var fine = new Avalonia.Controls.Primitives.UniformGrid { Columns = 2 };
        foreach (var check in checks.Where(c => c.State == CheckState.Ok))
        {
            fine.Children.Add(CheckRow(check));
        }

        _checks.Children.Add(fine);
        foreach (var check in checks.Where(c => c.State != CheckState.Ok))
        {
            _checks.Children.Add(CheckRow(check));
        }

        _ready = Checks.CanInstall(checks);
        if (!_ready)
        {
            _checks.Children.Add(new TextBlock { Text = Texts.Get("ui.checks.failed"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) }
                .Use(TextBlock.ForegroundProperty, "Mat.DangerText"));
        }

        Window.PrimaryButton.IsEnabled = _ready;
    }

    // MatSetupWindow turns the primary button on with every step it shows; on Welcome it stays off until the checks allow the install
    private void HoldInstallUntilReady()
    {
        Window.PrimaryButton.IsEnabled = false;
        Window.PrimaryButton.PropertyChanged += (_, e) =>
        {
            if (e.Property == Avalonia.Input.InputElement.IsEnabledProperty && e.NewValue is true && !_ready && Window.CurrentStep.Kind == MatSetupStepKind.Welcome)
            {
                Dispatcher.UIThread.Post(() => Window.PrimaryButton.IsEnabled = _ready);
            }
        };
    }

    private void Restart(bool dryRun)
    {
        Machine.Log("restart of Windows asked for");
        if (!dryRun)
        {
            Process.Start(new ProcessStartInfo("shutdown.exe") { ArgumentList = { "/r", "/t", "5" }, UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }

        Window.Close();
    }

    // A check: the mark of its state and its title; what it means under it when it is not simply fine (a failed check says what to do).
    private static Control CheckRow(CheckResult check)
    {
        var (icon, brush) = check.State switch
        {
            CheckState.Failed => ("x-circle", "Mat.DangerText"),
            CheckState.Warning => ("alert", "Mat.WarningText"),
            _ => ("check-circle", "Mat.SuccessText"),
        };
        var mark = new MatIcon { Icon = icon, Size = 16, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top }.Use(MatIcon.ForegroundProperty, brush);
        var lines = new StackPanel { Spacing = 2 };
        lines.Children.Add(new TextBlock { Text = check.Title, TextWrapping = TextWrapping.Wrap, FontWeight = check.State == CheckState.Ok ? FontWeight.Normal : FontWeight.SemiBold });
        if (check.State != CheckState.Ok)
        {
            lines.Children.Add(new TextBlock { Text = check.Text, TextWrapping = TextWrapping.Wrap, FontSize = MatTokens.Type.FsSm }.Themed("MatText.Muted"));
        }

        var row = new DockPanel { Margin = new Thickness(0, 0, 12, check.State == CheckState.Ok ? 6 : 0) };
        DockPanel.SetDock(mark, Dock.Left);
        row.Children.Add(mark);
        row.Children.Add(lines);
        ToolTip.SetTip(row, check.Text);
        Avalonia.Automation.AutomationProperties.SetName(row, $"{check.Title}: {check.Text}");
        return row;
    }

    /// <summary>The lines of the work in the window's progress list.</summary>
    private sealed class WindowProgress(IProgress<MatSetupReport> window) : IProgress<StepReport>
    {
        public void Report(StepReport value) => window.Report(new MatSetupReport(value.Text, value.State switch
        {
            StepState.Running => MatSetupStepState.Running,
            StepState.Done => MatSetupStepState.Done,
            StepState.Failed => MatSetupStepState.Failed,
            _ => MatSetupStepState.Waiting,
        }, value.Percent));
    }
}

/// <summary>A note in a tinted box with an icon (the dry run, an update): MatUi's alert.</summary>
internal sealed class Notice : Border
{
    public Notice(string text, string state = "Info")
    {
        var icon = new MatIcon
        {
            Icon = state switch { "Success" => "check-circle", "Warning" => "alert", "Danger" => "x-circle", _ => "info" },
            Size = 18,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 1, 10, 0),
        }.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        var body = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap }.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        var dock = new DockPanel();
        DockPanel.SetDock(icon, Dock.Left);
        dock.Children.Add(icon);
        dock.Children.Add(body);
        Child = dock;
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        Margin = new Thickness(0, 0, 0, 12);
        this.Use(CornerRadiusProperty, "Mat.Radius");
        this.Use(BackgroundProperty, $"Mat.{state}Bg");
    }
}
