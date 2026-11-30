using MatOS.Installer;

namespace MatOS.Installer.Tests;

public class InstallerRunTests
{
    private static (FakeMachine Machine, InstallerRun Run) Make(Func<int, SystemFacts>? facts = null)
    {
        var machine = new FakeMachine();
        machine.Answer = c => c.Args.Contains("ip") ? new CommandResult(0, "172.24.160.2\n", string.Empty) : null;
        var run = new InstallerRun(machine, new FakeFacts(facts ?? (_ => Sample.Facts)), Sample.Info, machine.Clock);
        return (machine, run);
    }

    [Fact]
    public async Task A_fresh_install_on_Windows_11_makes_the_distribution_installs_Docker_and_MatOS_and_registers_it()
    {
        var (machine, run) = Make();
        var lines = new Lines();
        var outcome = await run.InstallAsync(new InstallerArgs(), Sample.Facts, lines);

        Assert.Equal(InstallOutcome.Done, outcome);
        Assert.Contains("install program", machine.Actions);
        Assert.Contains(machine.Actions, a => a.StartsWith("download https://dl-cdn.alpinelinux.org/", StringComparison.Ordinal));
        // the order of the work
        var order = new[] { "--import MatOS", "cat > /usr/local/sbin/matos", "matos install", "matos start", "New-NetFirewallHyperVRule", "wsl.exe --shutdown", @"/Create /TN \MatOS\Start", "matos deploy 8030" }
            .Select(machine.IndexOf).ToList();
        Assert.All(order, i => Assert.True(i >= 0));
        Assert.Equal(order.Order(), order);
        Assert.False(machine.Ran("--install --no-distribution"));

        // the compose file goes in through the input, the port as an argument
        Assert.Equal(Commands.ComposeFile, machine.Commands.Single(c => c.Args.Contains("deploy")).Stdin);
        Assert.Contains("networkingMode=mirrored", machine.Files[machine.WslConfigPath], StringComparison.Ordinal);
        Assert.Contains("healthz 8030", machine.Actions);
        Assert.Contains("start menu entry", machine.Actions);
        Assert.Equal("MatOS", machine.Entry?.DisplayName);
        Assert.Equal(@"C:\Program Files\MatOS\MatOS.exe", machine.Entry?.Exe);
        Assert.Equal(new InstallState
        {
            Version = Sample.Info.Version,
            Channel = "release",
            Port = 8030,
            Docker = DockerSource.Own,
            Lan = LanMode.Mirrored,
            WslConfigChanged = true,
            MatOSInstalled = true,
        }, machine.State);

        // every line of the list was announced, ran and ended done
        var texts = lines.Reports.Select(r => r.Text).Distinct().ToList();
        Assert.All(texts, t => Assert.Equal(StepState.Done, lines.Reports.Last(r => r.Text == t).State));
        Assert.Equal(100, lines.Reports.Last().Percent);
    }

    [Fact]
    public async Task The_tasks_start_MatOS_exe_from_the_program_folder_as_the_user()
    {
        var (machine, run) = Make();
        await run.InstallAsync(new InstallerArgs(), Sample.Facts, new Lines());
        var start = machine.Files[@"C:\ProgramData\MatOS\tasks\start.xml"];
        Assert.Contains(@"<Command>C:\Program Files\MatOS\MatOS.exe</Command>", start, StringComparison.Ordinal);
        Assert.Contains("<UserId>S-1-5-21-1000</UserId>", start, StringComparison.Ordinal);
        Assert.Contains(@"write C:\ProgramData\MatOS\tasks\start.xml utf16", machine.Actions);
        Assert.True(machine.Ran(@"/Run /TN \MatOS\Start") && machine.Ran(@"/Run /TN ""\MatOS\Start at sign-in"""));
    }

    [Fact]
    public async Task A_distribution_that_exists_is_not_downloaded_again_and_a_mirrored_wslconfig_needs_no_WSL_restart()
    {
        var (machine, run) = Make();
        machine.Files[machine.WslConfigPath] = "[wsl2]\nnetworkingMode=mirrored\n";
        await run.InstallAsync(new InstallerArgs(), Sample.Facts with { DistroExists = true }, new Lines());
        Assert.DoesNotContain(machine.Actions, a => a.StartsWith("download", StringComparison.Ordinal));
        Assert.False(machine.Ran("--import"));
        Assert.False(machine.Ran("--shutdown"));
        Assert.False(machine.State!.WslConfigChanged);
        Assert.True(machine.Ran("matos install"));
    }

    [Fact]
    public async Task WSL_that_needs_a_restart_ends_the_run_and_sets_up_the_resume()
    {
        var (machine, run) = Make(_ => Sample.NoWsl with { VirtualMachinePlatform = FeatureState.EnablePending, WslInstalled = true });
        var lines = new Lines();
        var outcome = await run.InstallAsync(new InstallerArgs { Quiet = true }, Sample.NoWsl, lines);

        Assert.Equal(InstallOutcome.RestartRequired, outcome);
        Assert.True(machine.Ran("wsl.exe --install --no-distribution"));
        Assert.True(machine.Ran(@"/Create /TN ""\MatOS\Resume setup"""));
        Assert.Contains("--resume --quiet", machine.Files[@"C:\ProgramData\MatOS\tasks\resume.xml"], StringComparison.Ordinal);
        Assert.True(machine.State!.ResumePending);
        Assert.False(machine.State.MatOSInstalled);
        Assert.False(machine.Ran("--import"));
        Assert.Equal(Texts.Get("step.restart"), lines.Reports.Last().Text);
    }

    [Fact]
    public async Task After_the_restart_the_install_goes_on_and_removes_the_resume_task()
    {
        var before = new InstallState { Version = Sample.Info.Version, Channel = "release", Port = 8030, Docker = DockerSource.Own, Lan = LanMode.Off, ResumePending = true };
        var (machine, run) = Make();
        machine.State = before;
        var facts = Sample.Facts with { Installed = before };
        var outcome = await run.InstallAsync(new InstallerArgs { Mode = InstallerMode.Resume }, facts, new Lines());
        Assert.Equal(InstallOutcome.Done, outcome);
        Assert.True(machine.Ran(@"/Delete /TN ""\MatOS\Resume setup"" /F"));
        Assert.False(machine.State!.ResumePending);
        Assert.Equal(LanMode.Off, machine.State.Lan);
        Assert.False(machine.Ran("New-NetFirewallHyperVRule"));
    }

    [Fact]
    public async Task WSL_that_is_still_not_ready_after_the_restart_fails_with_what_to_do()
    {
        var before = new InstallState { Version = Sample.Info.Version, Port = 8030, Docker = DockerSource.Own, Lan = LanMode.Mirrored, ResumePending = true };
        var (machine, run) = Make(_ => Sample.NoWsl with { Installed = before });
        machine.State = before;
        var exception = await Assert.ThrowsAsync<InstallerException>(() => run.InstallAsync(new InstallerArgs(), Sample.NoWsl with { Installed = before }, new Lines()));
        Assert.Contains("wsl --install --no-distribution", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_older_wsl_exe_falls_back_to_DISM_and_wsl_update_when_no_restart_is_needed()
    {
        var reads = 0;
        var (machine, run) = Make(read => ++reads == 1
            ? Sample.Facts with { WslInstalled = false }
            : Sample.Facts);
        machine.Answer = c => c.Args.Contains("--no-distribution") ? new CommandResult(1, string.Empty, "Invalid command line argument: --no-distribution")
            : c.File == "dism.exe" ? new CommandResult(3010, string.Empty, string.Empty)
            : null;
        var outcome = await run.InstallAsync(new InstallerArgs(), Sample.Facts with { WslInstalled = false }, new Lines());
        Assert.Equal(InstallOutcome.Done, outcome);
        Assert.True(machine.Ran("/featurename:Microsoft-Windows-Subsystem-Linux"));
        Assert.True(machine.Ran("/featurename:VirtualMachinePlatform"));
        Assert.True(machine.Ran("wsl.exe --update"));
    }

    [Fact]
    public async Task Windows_10_forwards_80_443_and_the_port_and_opens_the_firewall()
    {
        var (machine, run) = Make();
        await run.InstallAsync(new InstallerArgs(), Sample.Facts with { WindowsBuild = 19045, WindowsName = "Windows 10 Pro" }, new Lines());
        Assert.Equal(LanMode.PortProxy, machine.State!.Lan);
        Assert.True(machine.Ran("advfirewall firewall add rule name=MatOS"));
        foreach (var port in new[] { 80, 443, 8030 })
        {
            Assert.True(machine.Ran($"portproxy add v4tov4 listenport={port} listenaddress=0.0.0.0 connectport={port} connectaddress=172.24.160.2"));
        }

        Assert.False(machine.Files.ContainsKey(machine.WslConfigPath));
    }

    [Fact]
    public async Task An_existing_Docker_Desktop_is_started_and_used_and_nothing_of_WSL_is_touched()
    {
        var desktop = new ExistingDocker(ExistingDockerKind.DockerDesktop, false, null, @"C:\Program Files\Docker\Docker\resources\bin\docker.exe");
        var (machine, run) = Make();
        var versionCalls = 0;
        machine.Answer = c => c.Args.Contains(Commands.DockerVersionFormat) ? (++versionCalls < 3 ? new CommandResult(1, string.Empty, "error during connect") : new CommandResult(0, "29.0.1 linux\n", string.Empty))
            : c.Args is ["container", "inspect", ..] ? new CommandResult(1, string.Empty, "No such container: matos")
            : null;
        await run.InstallAsync(new InstallerArgs(), Sample.NoWsl with { Docker = desktop }, new Lines());

        Assert.Contains("start docker desktop", machine.Actions);
        Assert.DoesNotContain(machine.Commands, c => c.File == "wsl.exe");
        Assert.DoesNotContain(machine.Commands, c => c.File == "schtasks.exe" && c.Args.Contains("/Create"));
        var up = machine.Commands.Single(c => c.Args.Contains("compose"));
        Assert.Equal("8030", up.Environment["MATOS_PORT"]);
        Assert.Equal(Commands.ComposeFile, machine.Files[@"C:\Program Files\MatOS\docker-compose.yml"]);
        Assert.Equal(DockerSource.Existing, machine.State!.Docker);
        Assert.Equal(LanMode.Docker, machine.State.Lan);
    }

    [Fact]
    public async Task An_existing_container_of_MatOS_is_only_started_never_made_again()
    {
        var docker = new ExistingDocker(ExistingDockerKind.DockerDesktop, true, "29.0.1", "docker.exe");
        var (machine, run) = Make();
        await run.InstallAsync(new InstallerArgs(), Sample.Facts with { Docker = docker }, new Lines());
        Assert.True(machine.Ran("docker.exe start matos"));
        Assert.False(machine.Ran("compose"));
    }

    [Fact]
    public async Task A_failed_check_stops_before_anything_is_done()
    {
        var (machine, run) = Make();
        var exception = await Assert.ThrowsAsync<InstallerException>(() => run.InstallAsync(new InstallerArgs(), Sample.Facts with { FreeBytes = 1024 }, new Lines()));
        Assert.Contains(Texts.Format("check.disk.failed", "C:"), exception.Message, StringComparison.Ordinal);
        Assert.Empty(machine.Commands);
        Assert.Empty(machine.Actions);
    }

    [Fact]
    public async Task A_command_that_fails_marks_its_line_and_says_what_went_wrong()
    {
        var (machine, run) = Make();
        machine.Answer = c => c.Args.Contains("install") && c.Args.Contains("--exec") ? new CommandResult(1, string.Empty, "ERROR: unable to select packages:\n  docker (no such package)") : null;
        var lines = new Lines();
        var exception = await Assert.ThrowsAsync<InstallerException>(() => run.InstallAsync(new InstallerArgs(), Sample.Facts, lines));
        Assert.Contains("docker (no such package)", exception.Message, StringComparison.Ordinal);
        Assert.Equal(new StepReport(Texts.Get("step.docker"), StepState.Failed), lines.Reports.Last());
        Assert.False(machine.Ran("matos deploy"));
    }

    [Fact]
    public async Task MatOS_that_does_not_answer_fails_after_the_time_with_its_address()
    {
        var (machine, run) = Make();
        machine.Healthy = false;
        var exception = await Assert.ThrowsAsync<InstallerException>(() => run.InstallAsync(new InstallerArgs(), Sample.Facts with { DistroExists = true }, new Lines()));
        Assert.Contains("http://localhost:8030/", exception.Message, StringComparison.Ordinal);
        Assert.Null(machine.Entry);
    }

    [Fact]
    public async Task The_uninstall_keeps_the_data_and_Docker_and_leaves_Docker_for_MatOS()
    {
        var (machine, run) = Make();
        machine.State = new InstallState { Version = "v", Port = 8030, Docker = DockerSource.Own, Lan = LanMode.Mirrored, WslConfigChanged = true, MatOSInstalled = true };
        machine.Answer = c => c.Args.Contains("--list") ? new CommandResult(0, "docker-desktop\nMatOS\n", string.Empty) : null;
        await run.UninstallAsync(new InstallerArgs { Mode = InstallerMode.Uninstall }, new Lines());

        Assert.True(machine.Ran("--exec /usr/local/sbin/matos remove"));
        Assert.False(machine.Ran("--data"));
        Assert.False(machine.Ran("--unregister"));
        Assert.False(machine.Ran("Remove-NetFirewallHyperVRule"));
        Assert.Contains("delete start menu entry", machine.Actions);
        Assert.Equal(Texts.Get("entry.dockerOnly"), machine.Entry?.DisplayName);
        Assert.False(machine.State!.MatOSInstalled);
        Assert.DoesNotContain("remove program later", machine.Actions);
    }

    [Fact]
    public async Task The_uninstall_with_Docker_removes_the_distribution_the_tasks_the_rules_and_the_wslconfig_line()
    {
        var (machine, run) = Make();
        machine.State = new InstallState { Version = "v", Port = 8030, Docker = DockerSource.Own, Lan = LanMode.Mirrored, WslConfigChanged = true, MatOSInstalled = true };
        machine.Files[machine.WslConfigPath] = WslConfigFile.WithMirrored("[wsl2]\nmemory=4GB\n").Text;
        machine.Answer = c => c.Args.Contains("--list") ? new CommandResult(0, "MatOS\n", string.Empty) : null;
        await run.UninstallAsync(new InstallerArgs { Mode = InstallerMode.Uninstall, RemoveDocker = true, DeleteData = true }, new Lines());

        Assert.False(machine.Ran("matos remove"));
        Assert.True(machine.Ran(@"/Delete /TN \MatOS\Start /F"));
        Assert.True(machine.Ran("Remove-NetFirewallHyperVRule"));
        Assert.True(machine.Ran("wsl.exe --unregister MatOS"));
        Assert.Equal("[wsl2]\r\nmemory=4GB\r\n", machine.Files[machine.WslConfigPath]);
        Assert.Null(machine.Entry);
        Assert.Null(machine.State);
        Assert.Contains("unregister", machine.Actions);
        Assert.Contains("remove program later", machine.Actions);
    }

    [Fact]
    public async Task The_uninstall_from_an_existing_Docker_removes_the_container_and_with_the_tick_its_volume_never_Docker()
    {
        var (machine, run) = Make();
        machine.State = new InstallState { Version = "v", Port = 8030, Docker = DockerSource.Existing, DockerCli = "docker.exe", Lan = LanMode.Docker, MatOSInstalled = true };
        await run.UninstallAsync(new InstallerArgs { Mode = InstallerMode.Uninstall, DeleteData = true, RemoveDocker = true }, new Lines());
        Assert.True(machine.Ran("docker.exe rm -f matos"));
        Assert.True(machine.Ran("docker.exe volume rm matos_matos-data"));
        Assert.DoesNotContain(machine.Commands, c => c.File == "wsl.exe");
        Assert.Null(machine.Entry);
    }

    [Fact]
    public async Task The_start_task_starts_Docker_forwards_the_ports_of_this_start_and_keeps_the_distribution_running()
    {
        var (machine, run) = Make();
        machine.State = new InstallState { Version = "v", Port = 8030, Docker = DockerSource.Own, Lan = LanMode.PortProxy, MatOSInstalled = true };
        using var stop = new CancellationTokenSource();
        machine.KeepAlive = stop.Cancel;
        await run.ServiceAsync(stop.Token);
        Assert.True(machine.IndexOf("matos start") < machine.IndexOf("matos ip"));
        Assert.True(machine.Ran("connectport=443 connectaddress=172.24.160.2"));
        Assert.True(machine.Ran("matos keepalive"));
        Assert.Null(machine.Commands.Single(c => c.Args.Contains("keepalive")).Timeout);
    }

    [Fact]
    public async Task The_start_task_does_nothing_with_an_existing_Docker()
    {
        var (machine, run) = Make();
        machine.State = new InstallState { Version = "v", Docker = DockerSource.Existing, MatOSInstalled = true };
        await run.ServiceAsync();
        Assert.Empty(machine.Commands);
    }

    [Fact]
    public async Task The_Start_menu_entry_opens_MatOS_at_once_when_it_answers_else_starts_Docker_first()
    {
        var (machine, run) = Make();
        machine.State = new InstallState { Version = "v", Port = 8031, Docker = DockerSource.Own, MatOSInstalled = true };
        Assert.Equal("http://localhost:8031/", await run.OpenAsync());
        Assert.Empty(machine.Commands);
        Assert.Contains("open http://localhost:8031/", machine.Actions);

        machine.Healthy = false;
        await run.OpenAsync();
        Assert.True(machine.Ran("matos start"));
    }

    [Fact]
    public async Task The_dry_run_goes_through_every_step_and_only_says_what_it_would_do()
    {
        var written = new List<string>();
        var dry = new DryRunMachine(@"C:\Program Files\MatOS", @"C:\ProgramData\MatOS", @"C:\Users\Anna\.wslconfig", "S-1-5-21-1000", written.Add);
        var run = new InstallerRun(dry, new DryRunFacts(Sample.NoWsl), Sample.Info);
        var outcome = await run.InstallAsync(new InstallerArgs { DryRun = true }, Sample.NoWsl with { IsAdmin = false }, new Lines());
        Assert.Equal(InstallOutcome.Done, outcome);
        Assert.All(written, line => Assert.StartsWith("would ", line, StringComparison.Ordinal));
        Assert.Contains(written, l => l.Contains("--install --no-distribution", StringComparison.Ordinal));
        Assert.Contains(written, l => l.Contains("--import MatOS", StringComparison.Ordinal));
        Assert.Contains(written, l => l.Contains("matos deploy 8030", StringComparison.Ordinal));
        Assert.Contains(written, l => l.Contains("register \"MatOS\"", StringComparison.Ordinal));
    }
}
