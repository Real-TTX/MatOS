using MatOS.Installer;

namespace MatOS.Installer.Tests;

public class ChecksTests
{
    private static IReadOnlyList<CheckResult> Evaluate(SystemFacts facts, InstallerArgs? args = null)
    {
        args ??= new InstallerArgs();
        return Checks.Evaluate(facts, args, Checks.Choose(facts, args));
    }

    private static CheckState StateOf(IReadOnlyList<CheckResult> checks, string key) => checks.Single(c => c.Key == key).State;

    [Fact]
    public void A_ready_Windows_11_can_install_and_every_check_says_something()
    {
        var checks = Evaluate(Sample.Facts);
        Assert.True(Checks.CanInstall(checks));
        Assert.Equal(["windows", "architecture", "admin", "virtualization", "disk", "port", "docker", "wsl", "network"], checks.Select(c => c.Key));
        Assert.All(checks, c => Assert.False(string.IsNullOrWhiteSpace(c.Title)));
        Assert.All(checks, c => Assert.False(string.IsNullOrWhiteSpace(c.Text)));
    }

    [Theory]
    [InlineData(19040, CheckState.Failed)]
    [InlineData(19041, CheckState.Ok)]
    [InlineData(19045, CheckState.Ok)]
    [InlineData(26100, CheckState.Ok)]
    public void Windows_10_needs_build_19041(int build, CheckState expected)
        => Assert.Equal(expected, StateOf(Evaluate(Sample.Facts with { WindowsBuild = build }), "windows"));

    [Fact]
    public void Windows_Server_is_refused_with_what_to_do_instead()
    {
        var check = Evaluate(Sample.Facts with { IsServer = true }).Single(c => c.Key == "windows");
        Assert.Equal(CheckState.Failed, check.State);
        Assert.Equal(Texts.Get("check.windows.server"), check.Text);
    }

    [Theory]
    [InlineData("X64", CheckState.Ok)]
    [InlineData("Arm64", CheckState.Ok)]
    [InlineData("X86", CheckState.Failed)]
    public void Only_64_bit_Windows(string architecture, CheckState expected)
        => Assert.Equal(expected, StateOf(Evaluate(Sample.Facts with { Architecture = architecture }), "architecture"));

    [Fact]
    public void Without_administrator_rights_the_install_stops_but_the_dry_run_only_warns()
    {
        Assert.Equal(CheckState.Failed, StateOf(Evaluate(Sample.Facts with { IsAdmin = false }), "admin"));
        Assert.Equal(CheckState.Warning, StateOf(Evaluate(Sample.Facts with { IsAdmin = false }, new InstallerArgs { DryRun = true }), "admin"));
    }

    [Theory]
    [InlineData(true, false, CheckState.Ok)]
    [InlineData(false, true, CheckState.Ok)]
    [InlineData(false, false, CheckState.Failed)]
    public void Virtualization_is_on_when_a_hypervisor_runs_or_the_firmware_says_so(bool hypervisor, bool firmware, CheckState expected)
        => Assert.Equal(expected, StateOf(Evaluate(Sample.Facts with { HypervisorPresent = hypervisor, VirtualizationFirmwareEnabled = firmware }), "virtualization"));

    [Fact]
    public void An_existing_Docker_needs_no_virtualization_check_and_no_WSL()
    {
        var facts = Sample.Facts with
        {
            HypervisorPresent = false,
            Docker = new ExistingDocker(ExistingDockerKind.DockerDesktop, true, "29.0.1", @"C:\Program Files\Docker\Docker\resources\bin\docker.exe"),
        };
        var checks = Evaluate(facts);
        Assert.DoesNotContain(checks, c => c.Key is "virtualization" or "wsl");
        Assert.True(Checks.CanInstall(checks));
    }

    [Theory]
    [InlineData(9, CheckState.Failed)]
    [InlineData(10, CheckState.Warning)]
    [InlineData(29, CheckState.Warning)]
    [InlineData(30, CheckState.Ok)]
    public void Free_space(int gigabytes, CheckState expected)
        => Assert.Equal(expected, StateOf(Evaluate(Sample.Facts with { FreeBytes = gigabytes * 1024L * 1024 * 1024 }), "disk"));

    [Fact]
    public void A_used_port_moves_MatOS_to_the_next_free_one()
    {
        var facts = Sample.Facts with { BusyPorts = new HashSet<int> { 8030, 8031 } };
        Assert.Equal(8032, Checks.Choose(facts, new InstallerArgs()).Port);
        Assert.Equal(CheckState.Warning, StateOf(Evaluate(facts), "port"));
    }

    [Fact]
    public void A_port_given_on_the_command_line_is_never_moved()
    {
        var facts = Sample.Facts with { BusyPorts = new HashSet<int> { 9000 } };
        var choices = Checks.Choose(facts, new InstallerArgs { Port = 9000 });
        Assert.Equal(9000, choices.Port);
        Assert.True(choices.PortTaken);
        Assert.Equal(CheckState.Failed, StateOf(Evaluate(facts, new InstallerArgs { Port = 9000 }), "port"));
    }

    [Fact]
    public void A_port_where_MatOS_answers_already_is_kept()
    {
        var facts = Sample.Facts with { BusyPorts = new HashSet<int> { 8030 }, MatOSPorts = new HashSet<int> { 8030 } };
        Assert.Equal(8030, Checks.Choose(facts, new InstallerArgs()).Port);
        Assert.Equal(CheckState.Ok, StateOf(Evaluate(facts), "port"));
    }

    [Fact]
    public void An_earlier_install_keeps_its_port_and_its_Docker()
    {
        var facts = Sample.Facts with
        {
            BusyPorts = new HashSet<int> { 8041 },
            Docker = new ExistingDocker(ExistingDockerKind.DockerDesktop, true, "29.0.1", "docker.exe"),
            Installed = new InstallState { Version = "0.1.61-20261128", Port = 8041, Docker = DockerSource.Own, Lan = LanMode.Mirrored, MatOSInstalled = true },
            MatOSPorts = new HashSet<int> { 8041 },
        };
        var choices = Checks.Choose(facts, new InstallerArgs());
        Assert.Equal(8041, choices.Port);
        Assert.Equal(DockerSource.Own, choices.Docker);
    }

    [Fact]
    public void Docker_Desktop_or_another_engine_is_used_the_distribution_of_MatOS_wins()
    {
        var desktop = new ExistingDocker(ExistingDockerKind.DockerDesktop, false, null, "docker.exe");
        Assert.Equal(DockerSource.Existing, Checks.Choose(Sample.Facts with { Docker = desktop }, new InstallerArgs()).Docker);
        Assert.Equal(DockerSource.Existing, Checks.Choose(Sample.Facts with { Docker = new ExistingDocker(ExistingDockerKind.Other, true, "28.1", "docker.exe") }, new InstallerArgs()).Docker);
        Assert.Equal(DockerSource.Own, Checks.Choose(Sample.Facts with { Docker = desktop, DistroExists = true }, new InstallerArgs()).Docker);
        Assert.Equal(DockerSource.Own, Checks.Choose(Sample.Facts, new InstallerArgs()).Docker);
    }

    [Theory]
    [InlineData(22631, true, LanMode.Mirrored)]
    [InlineData(22621, true, LanMode.Mirrored)]
    [InlineData(22000, true, LanMode.PortProxy)]
    [InlineData(19045, true, LanMode.PortProxy)]
    [InlineData(22631, false, LanMode.Off)]
    public void The_network_is_mirrored_on_Windows_11_22H2_else_forwarded(int build, bool lan, LanMode expected)
        => Assert.Equal(expected, Checks.Choose(Sample.Facts with { WindowsBuild = build }, new InstallerArgs { Lan = lan }).Lan);

    [Fact]
    public void After_the_restart_the_choices_of_before_are_kept()
    {
        var facts = Sample.Facts with { Installed = new InstallState { Version = "x", Port = 8030, Docker = DockerSource.Own, Lan = LanMode.Off, ResumePending = true } };
        Assert.Equal(LanMode.Off, Checks.Choose(facts, new InstallerArgs { Lan = true }).Lan);
    }

    [Fact]
    public void WSL_that_waits_for_a_restart_or_is_off_is_a_warning_not_a_failure()
    {
        Assert.Equal(CheckState.Warning, StateOf(Evaluate(Sample.NoWsl), "wsl"));
        Assert.Equal(CheckState.Warning, StateOf(Evaluate(Sample.Facts with { VirtualMachinePlatform = FeatureState.EnablePending }), "wsl"));
        Assert.True(Checks.CanInstall(Evaluate(Sample.NoWsl)));
    }
}
