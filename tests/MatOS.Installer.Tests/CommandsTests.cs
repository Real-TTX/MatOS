using System.Diagnostics;
using System.Text.RegularExpressions;
using MatOS.Installer;

namespace MatOS.Installer.Tests;

public class CommandsTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "MatOS.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("MatOS.slnx not found above the test.");
    }

    [Fact]
    public void The_installer_deploys_exactly_the_release_compose_file()
    {
        var file = File.ReadAllText(Path.Combine(RepoRoot(), "docker-compose.yml")).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(file, Commands.ComposeFile);
        Assert.Contains("ghcr.io/real-ttx/matos", Commands.ComposeFile, StringComparison.Ordinal);
        Assert.Contains("/var/run/docker.sock:/var/run/docker.sock", Commands.ComposeFile, StringComparison.Ordinal);
        Assert.Contains("${MATOS_PORT:-8030}:8030", Commands.ComposeFile, StringComparison.Ordinal);
    }

    [Fact]
    public void The_script_of_the_distribution_is_POSIX_sh_with_LF()
    {
        var script = Commands.Script;
        Assert.StartsWith("#!/bin/sh\n", script, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", script, StringComparison.Ordinal);
        Assert.DoesNotContain("[[", script, StringComparison.Ordinal);
        foreach (var action in new[] { "install)", "start)", "keepalive)", "deploy)", "ip)", "remove)", "version)" })
        {
            Assert.Contains(action, script, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_script_parses_with_sh_where_there_is_one()
    {
        var sh = new[] { "/bin/sh", "/usr/bin/sh" }.FirstOrDefault(File.Exists);
        if (sh is null)
        {
            return; // Windows without a shell: the CI on Linux checks it
        }

        var file = Path.Combine(Path.GetTempPath(), $"matos-{Guid.NewGuid():N}.sh");
        File.WriteAllText(file, Commands.Script);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(sh, ["-n", file]) { RedirectStandardError = true })!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void Every_wsl_command_answers_in_UTF_8_and_runs_the_script_as_root_without_a_shell_line()
    {
        var deploy = Commands.Matos("deploy", ["8030"], "compose");
        Assert.Equal("wsl.exe", deploy.File);
        Assert.Equal("1", deploy.Environment["WSL_UTF8"]);
        Assert.Equal(["-d", "MatOS", "-u", "root", "--exec", "/usr/local/sbin/matos", "deploy", "8030"], deploy.Args);
        Assert.Equal("compose", deploy.Stdin);
        Assert.Equal("1", Commands.WslList().Environment["WSL_UTF8"]);
    }

    [Fact]
    public void The_script_is_written_into_the_distribution_from_the_input()
    {
        var write = Commands.WriteScript();
        Assert.Equal(Commands.Script, write.Stdin);
        Assert.Contains("--exec", write.Args);
        Assert.Contains(write.Args, a => a.Contains("cat > /usr/local/sbin/matos", StringComparison.Ordinal));
    }

    [Fact]
    public void The_distribution_is_imported_as_WSL_2()
        => Assert.Equal(["--import", "MatOS", @"C:\ProgramData\MatOS\wsl", @"C:\x.tar.gz", "--version", "2"], Commands.WslImport(@"C:\ProgramData\MatOS\wsl", @"C:\x.tar.gz").Args);

    [Fact]
    public void The_forwarded_ports_are_80_443_and_MatOS_without_doubles()
    {
        Assert.Equal([80, 443, 8030], Commands.ForwardedPorts(8030));
        Assert.Equal([80, 443], Commands.ForwardedPorts(443));
        Assert.Equal("80,443,8030,8100-8999", Commands.MirroredPorts(8030));
    }

    [Fact]
    public void The_Hyper_V_rule_is_for_WSL_and_replaces_an_older_one()
    {
        var script = Commands.HyperVRuleAdd(8030).Args[^1];
        Assert.Contains("{40E0AC32-46A5-438A-A0B2-2B479E8F2E90}", script, StringComparison.Ordinal);
        Assert.Contains("-LocalPorts 80,443,8030,8100-8999", script, StringComparison.Ordinal);
        Assert.True(script.IndexOf("Remove-NetFirewallHyperVRule", StringComparison.Ordinal) < script.IndexOf("New-NetFirewallHyperVRule", StringComparison.Ordinal));
    }

    [Fact]
    public void Port_forwarding_and_the_firewall_rule()
    {
        Assert.Equal(["interface", "portproxy", "add", "v4tov4", "listenport=443", "listenaddress=0.0.0.0", "connectport=443", "connectaddress=172.24.160.2"],
            Commands.PortProxyAdd(443, "172.24.160.2").Args);
        Assert.Contains("localport=80,443,8031", Commands.FirewallAdd(8031).Args);
    }

    [Fact]
    public void An_existing_Docker_gets_the_port_through_the_environment_not_an_env_file()
    {
        var up = Commands.DockerComposeUp("docker.exe", @"C:\Program Files\MatOS\docker-compose.yml", 8031);
        Assert.Equal(["compose", "-f", @"C:\Program Files\MatOS\docker-compose.yml", "up", "-d"], up.Args);
        Assert.Equal("8031", up.Environment["MATOS_PORT"]);
    }

    [Fact]
    public void A_command_line_for_the_log_quotes_what_has_a_space_and_never_shows_the_input()
    {
        var line = Commands.Matos("deploy", ["8030"], "secret: not here").ToString();
        Assert.DoesNotContain("not here", line, StringComparison.Ordinal);
        Assert.Contains("(16 characters)", line, StringComparison.Ordinal);
        Assert.Contains("\"C:\\Program Files\\x.xml\"", Commands.TaskCreate(@"\MatOS\Start", @"C:\Program Files\x.xml").ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Alpine_is_pinned_with_a_SHA_256_per_architecture()
    {
        var x64 = Rootfs.For("X64");
        var arm = Rootfs.For("Arm64");
        Assert.Equal($"https://dl-cdn.alpinelinux.org/alpine/v3.24/releases/x86_64/alpine-minirootfs-{Rootfs.Version}-x86_64.tar.gz", x64.Url.ToString());
        Assert.Contains("/aarch64/", arm.Url.ToString(), StringComparison.Ordinal);
        Assert.Matches(new Regex("^[0-9a-f]{64}$"), x64.Sha256);
        Assert.Matches(new Regex("^[0-9a-f]{64}$"), arm.Sha256);
        Assert.NotEqual(x64.Sha256, arm.Sha256);
        Assert.Throws<NotSupportedException>(() => Rootfs.For("X86"));
    }
}
