using System.Globalization;
using System.Reflection;

namespace MatOS.Installer;

/// <summary>The state of a line of the progress list.</summary>
public enum StepState
{
    /// <summary>Not started.</summary>
    Waiting,

    /// <summary>Running now.</summary>
    Running,

    /// <summary>Done.</summary>
    Done,

    /// <summary>Failed.</summary>
    Failed,
}

/// <summary>A line of the progress list (a line with the same text is updated) and how far the whole is (0..100).</summary>
public sealed record StepReport(string Text, StepState State, double? Percent = null);

/// <summary>How an install ended.</summary>
public enum InstallOutcome
{
    /// <summary>MatOS answers.</summary>
    Done,

    /// <summary>WSL needs a restart of Windows; the setup goes on at the next sign-in.</summary>
    RestartRequired,
}

/// <summary>The version of this installer and its channel (SETUP-07).</summary>
public sealed record InstallerInfo(string Version, string Channel)
{
    /// <summary>The informational version of the assembly (<c>0.1.42-20261010</c>, <c>nightly-42-20261010</c>, <c>local-20261010</c>) and its channel.</summary>
    public static InstallerInfo Of(Assembly assembly)
    {
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "local";
        return new InstallerInfo(version, ChannelOf(version));
    }

    /// <summary>The channel a version belongs to.</summary>
    public static string ChannelOf(string version) =>
        version.StartsWith("nightly", StringComparison.OrdinalIgnoreCase) ? "nightly"
        : version.StartsWith("local", StringComparison.OrdinalIgnoreCase) ? "local"
        : "release";

    /// <summary>
    /// True when <paramref name="installed"/> is an older build of the same channel than <paramref name="current"/> (then the window is an update that asks nothing); two versions of
    /// different channels, a local build or the same version are not: the window asks again (a repair).
    /// </summary>
    public static bool IsOlder(string? installed, string current)
    {
        static (string Channel, System.Version? Number) Parse(string? version)
        {
            var text = (version ?? string.Empty).Trim();
            var channel = ChannelOf(text);
            var number = channel switch
            {
                "nightly" => text.Split('-') is [_, var build, ..] && int.TryParse(build, out var n) ? new System.Version(0, 0, n) : null,
                "release" => System.Version.TryParse(text.Split('-')[0], out var v) ? v : null,
                _ => null,
            };
            return (channel, number);
        }

        var (oldChannel, oldNumber) = Parse(installed);
        var (newChannel, newNumber) = Parse(current);
        return oldChannel == newChannel && oldNumber is not null && newNumber is not null && oldNumber < newNumber;
    }
}

/// <summary>A failure with a sentence for the person (shown on Finish, written to the error output of a quiet run).</summary>
public sealed class InstallerException(string message) : Exception(message);

/// <summary>
/// The work of the installer (docs/WINDOWS.md): install (and update, and resume after the restart), uninstall, the start task and the Start menu entry. It decides; <see cref="IMachine"/>
/// does. Every step reports a line of the progress list and fails with a sentence that says what went wrong.
/// </summary>
public sealed class InstallerRun(IMachine machine, IFactsReader factsReader, InstallerInfo info, TimeProvider? clock = null)
{
    /// <summary>How long the install waits for <c>/healthz</c> (the first pull of the image takes a while).</summary>
    public static readonly TimeSpan HealthTimeout = TimeSpan.FromMinutes(10);

    /// <summary>How long an existing Docker Desktop may take to start.</summary>
    public static readonly TimeSpan DockerDesktopTimeout = TimeSpan.FromMinutes(5);

    private DateTimeOffset Now => (clock ?? TimeProvider.System).GetUtcNow();

    private string ProgramExe => WindowsPath.Combine(machine.ProgramFolder, "MatOS.exe");

    private string DistroFolder => WindowsPath.Combine(machine.DataFolder, "wsl");

    private string DownloadFolder => WindowsPath.Combine(machine.DataFolder, "downloads");

    private string TaskFolder => WindowsPath.Combine(machine.DataFolder, "tasks");

    /// <summary>The entry in Installed apps.</summary>
    public UninstallEntry Entry(bool dockerOnly) => new(
        dockerOnly ? Texts.Get("entry.dockerOnly") : "MatOS",
        info.Version,
        "Matthias Schmoldt",
        ProgramExe,
        machine.ProgramFolder);

    /// <summary>
    /// Installs MatOS (an install that is there is updated or repaired: the same steps, each one does only what is missing). Returns <see cref="InstallOutcome.RestartRequired"/> when
    /// WSL needs a restart: the state is kept and the task "Resume setup" goes on at the next sign-in.
    /// </summary>
    public async Task<InstallOutcome> InstallAsync(InstallerArgs args, SystemFacts facts, IProgress<StepReport> progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(progress);
        var choices = Checks.Choose(facts, args);
        var checks = Checks.Evaluate(facts, args, choices);
        machine.Log($"install {info.Version} ({info.Channel}): docker {choices.Docker}, port {choices.Port}, network {choices.Lan}, resume {facts.Installed?.ResumePending == true}");
        foreach (var check in checks)
        {
            machine.Log($"check {check.Key}: {check.State} - {check.Title}: {check.Text}");
        }

        if (!Checks.CanInstall(checks))
        {
            throw new InstallerException(Texts.Get("error.checks") + Environment.NewLine + string.Join(Environment.NewLine,
                checks.Where(c => c.State == CheckState.Failed).Select(c => $"{c.Title} - {c.Text}")));
        }

        var resumed = facts.Installed?.ResumePending == true;
        var state = new InstallState
        {
            Version = info.Version,
            Channel = info.Channel,
            Port = choices.Port,
            Docker = choices.Docker,
            DockerCli = choices.Docker == DockerSource.Existing ? facts.Docker.Cli ?? facts.Installed?.DockerCli : null,
            Lan = choices.Lan,
            WslConfigChanged = facts.Installed?.WslConfigChanged ?? false,
            MatOSInstalled = facts.Installed?.MatOSInstalled ?? false,
        };
        var own = choices.Docker == DockerSource.Own;

        var steps = new List<(string Text, Func<Task<bool>> Work)>
        {
            (Texts.Get("step.program"), () => Done(machine.InstallProgram)),
        };
        if (own)
        {
            if (!facts.WslReady || facts.RestartPending)
            {
                steps.Add((Texts.Get("step.wsl"), () => EnableWslAsync(state, args.Quiet, resumed, cancellationToken)));
            }

            if (!facts.DistroExists)
            {
                var rootfs = Rootfs.For(facts.Architecture);
                var file = WindowsPath.Combine(DownloadFolder, rootfs.File);
                steps.Add((Texts.Format("step.download", Rootfs.Version), () => Done(() => machine.DownloadAsync(rootfs.Url, file, rootfs.Sha256, cancellationToken))));
                steps.Add((Texts.Get("step.distro"), () => Done(() => ImportAsync(file, cancellationToken))));
            }

            steps.Add((Texts.Get("step.docker"), () => Done(() => InstallDockerAsync(cancellationToken))));
            steps.Add((Texts.Get("step.dockerStart"), () => Done(() => MustAsync(Commands.Matos("start", timeout: TimeSpan.FromMinutes(3)), "error.dockerStart", cancellationToken))));
            if (choices.Lan != LanMode.Off)
            {
                steps.Add((Texts.Get("step.network"), () => Done(async () => state = await NetworkAsync(state, cancellationToken))));
            }

            steps.Add((Texts.Get("step.autostart"), () => Done(() => AutostartAsync(cancellationToken))));
        }
        else
        {
            steps.Add((Texts.Get("step.dockerExisting"), () => Done(() => StartExistingAsync(facts.Docker, cancellationToken))));
        }

        steps.Add((Texts.Get("step.matos"), () => Done(() => DeployAsync(state, cancellationToken))));
        steps.Add((Texts.Format("step.wait", choices.Port), () => Done(() => WaitHealthyAsync(choices.Port, cancellationToken))));
        steps.Add((Texts.Get("step.finish"), () => Done(() => FinishAsync(state, cancellationToken))));

        foreach (var step in steps)
        {
            progress.Report(new StepReport(step.Text, StepState.Waiting));
        }

        machine.SaveState(state);
        for (var i = 0; i < steps.Count; i++)
        {
            var (text, work) = steps[i];
            progress.Report(new StepReport(text, StepState.Running, 100d * i / steps.Count));
            machine.Log($"step: {text}");
            bool goOn;
            try
            {
                goOn = await work();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                machine.Log($"failed: {text}: {exception}");
                progress.Report(new StepReport(text, StepState.Failed));
                throw;
            }

            if (!goOn)
            {
                progress.Report(new StepReport(text, StepState.Done));
                progress.Report(new StepReport(Texts.Get("step.restart"), StepState.Waiting, 100d * (i + 1) / steps.Count));
                machine.Log("a restart of Windows is needed; the setup goes on at the next sign-in");
                return InstallOutcome.RestartRequired;
            }

            progress.Report(new StepReport(text, StepState.Done, 100d * (i + 1) / steps.Count));
        }

        machine.Log("install done");
        return InstallOutcome.Done;
    }

    /// <summary>
    /// Removes MatOS: its container (and its data volume when asked), the Start menu entry, the entry in Installed apps and the program. Docker stays unless asked: then the
    /// distribution MatOS goes with every app in it, the tasks and the network rules. An existing Docker (Docker Desktop) is never removed.
    /// </summary>
    public async Task UninstallAsync(InstallerArgs args, IProgress<StepReport> progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(progress);
        var state = machine.LoadState();
        var own = state is null || state.Docker == DockerSource.Own;
        var removeDocker = own && args.RemoveDocker;
        machine.Log($"uninstall: state {(state is null ? "none" : $"{state.Docker}/{state.Lan}/MatOS {state.MatOSInstalled}")}, delete data {args.DeleteData}, remove docker {removeDocker}");

        var steps = new List<(string Text, Func<Task> Work)>();
        if (state is null || state.MatOSInstalled || args.DeleteData)
        {
            steps.Add((Texts.Get(args.DeleteData ? "uninstall.matosData" : "uninstall.matos"), () => RemoveMatOSAsync(state, args.DeleteData, removeDocker, cancellationToken)));
        }

        if (removeDocker)
        {
            steps.Add((Texts.Get("uninstall.autostart"), () => RemoveTasksAsync(cancellationToken)));
            if (state is { Lan: LanMode.Mirrored or LanMode.PortProxy } || state?.WslConfigChanged == true)
            {
                steps.Add((Texts.Get("uninstall.network"), () => RemoveNetworkAsync(state!, cancellationToken)));
            }

            steps.Add((Texts.Get("uninstall.docker"), () => RemoveDistroAsync(cancellationToken)));
        }

        steps.Add((Texts.Get(own && !removeDocker ? "uninstall.programKeepDocker" : "uninstall.program"), () => RemoveProgramAsync(state, own && !removeDocker, cancellationToken)));

        foreach (var step in steps)
        {
            progress.Report(new StepReport(step.Text, StepState.Waiting));
        }

        for (var i = 0; i < steps.Count; i++)
        {
            var (text, work) = steps[i];
            progress.Report(new StepReport(text, StepState.Running, 100d * i / steps.Count));
            machine.Log($"step: {text}");
            try
            {
                await work();
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                machine.Log($"failed: {text}: {exception}");
                progress.Report(new StepReport(text, StepState.Failed));
                throw;
            }

            progress.Report(new StepReport(text, StepState.Done, 100d * (i + 1) / steps.Count));
        }

        machine.Log("uninstall done");
    }

    /// <summary>
    /// The start task (<c>--service</c>): Docker in the distribution started, the ports of Windows 10 forwarded to its address of this start, and the distribution kept running
    /// (<c>matos keepalive</c> holds a wsl.exe open). Returns when cancelled; nothing to do without the Docker of MatOS.
    /// </summary>
    public async Task ServiceAsync(CancellationToken cancellationToken = default)
    {
        var state = machine.LoadState();
        if (state is not { Docker: DockerSource.Own })
        {
            machine.Log("service: no Docker of MatOS here, nothing to do");
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            var start = await machine.RunAsync(Commands.Matos("start", timeout: TimeSpan.FromMinutes(3)), cancellationToken);
            machine.Log(start.Ok ? "service: docker runs" : $"service: docker did not start ({start.ExitCode}): {start.Message}");
            if (state.Lan == LanMode.PortProxy)
            {
                try
                {
                    await ForwardPortsAsync(state.Port, cancellationToken);
                }
                catch (InstallerException exception)
                {
                    machine.Log($"service: {exception.Message}");
                }
            }

            var keep = await machine.RunAsync(Commands.Matos("keepalive"), cancellationToken);
            machine.Log($"service: keepalive ended ({keep.ExitCode}): {keep.Message}");
            await machine.DelayAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
    }

    /// <summary>The Start menu entry (<c>--open</c>): Docker started if it does not run, a moment for MatOS to answer, then MatOS in the browser. Returns the address.</summary>
    public async Task<string> OpenAsync(CancellationToken cancellationToken = default)
    {
        var state = machine.LoadState();
        var port = state?.Port ?? InstallerArgs.DefaultPort;
        if (!await machine.IsHealthyAsync(port, cancellationToken))
        {
            if (state is { Docker: DockerSource.Own })
            {
                await machine.RunAsync(Commands.Matos("start", timeout: TimeSpan.FromMinutes(3)), cancellationToken);
            }

            var deadline = Now.AddSeconds(90);
            while (Now < deadline && !await machine.IsHealthyAsync(port, cancellationToken))
            {
                await machine.DelayAsync(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }

        var url = Url(port);
        machine.OpenBrowser(url);
        return url;
    }

    /// <summary>The address of MatOS on this computer.</summary>
    public static string Url(int port) => $"http://localhost:{port.ToString(CultureInfo.InvariantCulture)}/";

    // ---- install ---------------------------------------------------------------------------------------------

    private static async Task<bool> Done(Func<Task> work)
    {
        await work();
        return true;
    }

    private static Task<bool> Done(Action work)
    {
        work();
        return Task.FromResult(true);
    }

    private async Task<bool> EnableWslAsync(InstallState state, bool quiet, bool resumed, CancellationToken cancellationToken)
    {
        var install = await machine.RunAsync(Commands.WslInstall(), cancellationToken);
        machine.Log($"wsl --install: {install.ExitCode} {install.Message}");
        if (!install.Ok)
        {
            // an older Windows 10 whose wsl.exe does not know --no-distribution: the two features by DISM (3010: on after a restart)
            foreach (var feature in new[] { "Microsoft-Windows-Subsystem-Linux", "VirtualMachinePlatform" })
            {
                var dism = await machine.RunAsync(Commands.DismEnable(feature), cancellationToken);
                machine.Log($"dism {feature}: {dism.ExitCode}");
                if (dism.ExitCode is not (0 or 3010))
                {
                    throw new InstallerException(Texts.Format("error.wsl", dism.Message));
                }
            }
        }

        var now = await factsReader.ReadAsync(cancellationToken);
        if (!now.WslInstalled && !now.RestartPending && now.VirtualMachinePlatform == FeatureState.Enabled)
        {
            var update = await machine.RunAsync(Commands.WslUpdate(), cancellationToken);
            machine.Log($"wsl --update: {update.ExitCode} {update.Message}");
            now = await factsReader.ReadAsync(cancellationToken);
        }

        if (now.WslReady && !now.RestartPending)
        {
            return true;
        }

        if (resumed)
        {
            throw new InstallerException(Texts.Format("error.wslAfterRestart", install.Message));
        }

        machine.WriteText(WindowsPath.Combine(TaskFolder, "resume.xml"), TaskXml.Resume(ProgramExe, machine.UserSid, quiet), utf16: true);
        await MustAsync(Commands.TaskCreate(Commands.ResumeTask, WindowsPath.Combine(TaskFolder, "resume.xml")), "error.autostart", cancellationToken);
        machine.SaveState(state with { ResumePending = true });
        return false;
    }

    private async Task ImportAsync(string rootfs, CancellationToken cancellationToken)
    {
        // a folder of an earlier attempt whose distribution is not registered (wsl --import wants an empty one)
        machine.DeletePath(DistroFolder);
        await MustAsync(Commands.WslImport(DistroFolder, rootfs), "error.import", cancellationToken);
        machine.DeletePath(DownloadFolder);
    }

    private async Task InstallDockerAsync(CancellationToken cancellationToken)
    {
        await MustAsync(Commands.WriteScript(), "error.docker", cancellationToken);
        await MustAsync(Commands.Matos("install", timeout: TimeSpan.FromMinutes(15)), "error.docker", cancellationToken);
    }

    private async Task<InstallState> NetworkAsync(InstallState state, CancellationToken cancellationToken)
    {
        if (state.Lan == LanMode.Mirrored)
        {
            var (text, changed) = WslConfigFile.WithMirrored(machine.ReadText(machine.WslConfigPath));
            await MustAsync(Commands.HyperVRuleAdd(state.Port), "error.network", cancellationToken);
            if (changed)
            {
                machine.WriteText(machine.WslConfigPath, text);
                state = state with { WslConfigChanged = true };
                machine.SaveState(state);
                // the networking mode changes when WSL starts again
                await MustAsync(Commands.WslShutdown(), "error.network", cancellationToken);
                await MustAsync(Commands.Matos("start", timeout: TimeSpan.FromMinutes(3)), "error.dockerStart", cancellationToken);
            }

            return state;
        }

        await machine.RunAsync(Commands.FirewallDelete(), cancellationToken);
        await MustAsync(Commands.FirewallAdd(state.Port), "error.network", cancellationToken);
        await ForwardPortsAsync(state.Port, cancellationToken);
        return state;
    }

    private async Task ForwardPortsAsync(int port, CancellationToken cancellationToken)
    {
        var ip = await machine.RunAsync(Commands.Matos("ip", timeout: TimeSpan.FromMinutes(1)), cancellationToken);
        var address = Parsers.IPv4(ip.Output) ?? throw new InstallerException(Texts.Format("error.network", ip.Message));
        foreach (var forwarded in Commands.ForwardedPorts(port))
        {
            await machine.RunAsync(Commands.PortProxyDelete(forwarded), cancellationToken);
            await MustAsync(Commands.PortProxyAdd(forwarded, address), "error.network", cancellationToken);
        }

        machine.Log($"ports {string.Join(',', Commands.ForwardedPorts(port))} forwarded to {address}");
    }

    private async Task AutostartAsync(CancellationToken cancellationToken)
    {
        var start = WindowsPath.Combine(TaskFolder, "start.xml");
        var signIn = WindowsPath.Combine(TaskFolder, "start-at-sign-in.xml");
        machine.WriteText(start, TaskXml.Start(ProgramExe, machine.UserSid), utf16: true);
        machine.WriteText(signIn, TaskXml.SignIn(ProgramExe, machine.UserSid), utf16: true);
        await MustAsync(Commands.TaskCreate(Commands.StartTask, start), "error.autostart", cancellationToken);
        await MustAsync(Commands.TaskCreate(Commands.SignInTask, signIn), "error.autostart", cancellationToken);
        foreach (var task in new[] { Commands.StartTask, Commands.SignInTask })
        {
            // an older MatOS.exe of the task stops, the new one starts now (and keeps the distribution running)
            await machine.RunAsync(Commands.TaskEnd(task), cancellationToken);
            var run = await machine.RunAsync(Commands.TaskRun(task), cancellationToken);
            machine.Log($"task {task} started: {run.ExitCode} {run.Message}");
        }
    }

    private async Task StartExistingAsync(ExistingDocker docker, CancellationToken cancellationToken)
    {
        if (docker.Running)
        {
            return;
        }

        if (docker.Kind != ExistingDockerKind.DockerDesktop || docker.Cli is null)
        {
            throw new InstallerException(Texts.Get("error.dockerExisting"));
        }

        machine.StartDockerDesktop();
        var deadline = Now + DockerDesktopTimeout;
        while (Now < deadline)
        {
            var version = await machine.RunAsync(Commands.DockerVersion(docker.Cli, TimeSpan.FromSeconds(30)), cancellationToken);
            if (version.Ok && Parsers.DockerVersion(version.Output) is not null)
            {
                return;
            }

            await machine.DelayAsync(TimeSpan.FromSeconds(5), cancellationToken);
        }

        throw new InstallerException(Texts.Get("error.dockerExisting"));
    }

    private async Task DeployAsync(InstallState state, CancellationToken cancellationToken)
    {
        var port = state.Port.ToString(CultureInfo.InvariantCulture);
        if (state.Docker == DockerSource.Own)
        {
            await MustAsync(Commands.Matos("deploy", [port], Commands.ComposeFile, TimeSpan.FromMinutes(30)), "error.deploy", cancellationToken);
            return;
        }

        var cli = state.DockerCli ?? throw new InstallerException(Texts.Get("error.dockerExisting"));
        var compose = WindowsPath.Combine(machine.ProgramFolder, "docker-compose.yml");
        machine.WriteText(compose, Commands.ComposeFile);
        var exists = await machine.RunAsync(Commands.Docker(cli, ["container", "inspect", "matos", "--format", "{{.Name}}"]), cancellationToken);
        await MustAsync(exists.Ok ? Commands.Docker(cli, ["start", "matos"]) : Commands.DockerComposeUp(cli, compose, state.Port), "error.deploy", cancellationToken);
    }

    private async Task WaitHealthyAsync(int port, CancellationToken cancellationToken)
    {
        var deadline = Now + HealthTimeout;
        while (true)
        {
            if (await machine.IsHealthyAsync(port, cancellationToken))
            {
                return;
            }

            if (Now >= deadline)
            {
                throw new InstallerException(Texts.Format("error.health", Url(port), (int)HealthTimeout.TotalMinutes));
            }

            await machine.DelayAsync(TimeSpan.FromSeconds(3), cancellationToken);
        }
    }

    private async Task FinishAsync(InstallState state, CancellationToken cancellationToken)
    {
        machine.CreateStartMenuEntry();
        machine.Register(Entry(dockerOnly: false));
        machine.SaveState(state with { MatOSInstalled = true, ResumePending = false });
        await machine.RunAsync(Commands.TaskDelete(Commands.ResumeTask), cancellationToken);
        machine.DeletePath(WindowsPath.Combine(TaskFolder, "resume.xml"));
        machine.DeletePath(DownloadFolder);
    }

    // ---- uninstall -------------------------------------------------------------------------------------------

    private async Task RemoveMatOSAsync(InstallState? state, bool deleteData, bool removeDocker, CancellationToken cancellationToken)
    {
        if (state?.Docker == DockerSource.Existing)
        {
            var cli = state.DockerCli ?? "docker";
            await machine.RunAsync(Commands.Docker(cli, ["rm", "-f", "matos"]), cancellationToken);
            await machine.RunAsync(Commands.Docker(cli, ["network", "rm", "matos_default"]), cancellationToken);
            if (deleteData)
            {
                await machine.RunAsync(Commands.Docker(cli, ["volume", "rm", "matos_matos-data"]), cancellationToken);
            }

            return;
        }

        if (removeDocker)
        {
            // the distribution goes with everything in it
            return;
        }

        var list = await machine.RunAsync(Commands.WslList(), cancellationToken);
        if (!Parsers.WslDistros(list.Output).Contains(Commands.Distro, StringComparer.OrdinalIgnoreCase))
        {
            machine.Log("the distribution MatOS is not there: no container to remove");
            return;
        }

        await MustAsync(Commands.Matos("remove", deleteData ? ["--data"] : [], timeout: TimeSpan.FromMinutes(3)), "error.uninstallMatos", cancellationToken);
    }

    private async Task RemoveTasksAsync(CancellationToken cancellationToken)
    {
        foreach (var task in new[] { Commands.StartTask, Commands.SignInTask, Commands.ResumeTask })
        {
            await machine.RunAsync(Commands.TaskEnd(task), cancellationToken);
            await machine.RunAsync(Commands.TaskDelete(task), cancellationToken);
        }

        machine.DeletePath(TaskFolder);
    }

    private async Task RemoveNetworkAsync(InstallState state, CancellationToken cancellationToken)
    {
        if (state.Lan == LanMode.Mirrored)
        {
            await machine.RunAsync(Commands.HyperVRuleDelete(), cancellationToken);
        }

        if (state.Lan == LanMode.PortProxy)
        {
            foreach (var port in Commands.ForwardedPorts(state.Port))
            {
                await machine.RunAsync(Commands.PortProxyDelete(port), cancellationToken);
            }

            await machine.RunAsync(Commands.FirewallDelete(), cancellationToken);
        }

        if (state.WslConfigChanged)
        {
            var text = WslConfigFile.WithoutMirrored(machine.ReadText(machine.WslConfigPath));
            if (text is null)
            {
                machine.DeletePath(machine.WslConfigPath);
            }
            else
            {
                machine.WriteText(machine.WslConfigPath, text);
            }
        }
    }

    private async Task RemoveDistroAsync(CancellationToken cancellationToken)
    {
        var list = await machine.RunAsync(Commands.WslList(), cancellationToken);
        if (Parsers.WslDistros(list.Output).Contains(Commands.Distro, StringComparer.OrdinalIgnoreCase))
        {
            await MustAsync(Commands.WslUnregister(), "error.unregister", cancellationToken);
        }

        machine.DeletePath(DistroFolder);
    }

    private async Task RemoveProgramAsync(InstallState? state, bool keepDocker, CancellationToken cancellationToken)
    {
        machine.DeleteStartMenuEntry();
        await machine.RunAsync(Commands.TaskDelete(Commands.ResumeTask), cancellationToken);
        if (keepDocker && state is not null)
        {
            // Docker keeps running with Windows (its start task needs MatOS.exe): the entry becomes "Docker for MatOS", whose uninstall removes it later
            machine.SaveState(state with { MatOSInstalled = false, ResumePending = false });
            machine.Register(Entry(dockerOnly: true));
            return;
        }

        machine.Unregister();
        machine.DeleteState();
        machine.DeletePath(DownloadFolder);
        machine.RemoveProgramLater();
    }

    private async Task MustAsync(Command command, string errorKey, CancellationToken cancellationToken)
    {
        var result = await machine.RunAsync(command, cancellationToken);
        if (!result.Ok)
        {
            machine.Log($"{command} failed ({result.ExitCode}): {result.Output} {result.Error}");
            throw new InstallerException(Texts.Format(errorKey, result.Message.Length > 0 ? result.Message : $"exit code {result.ExitCode}"));
        }
    }
}
