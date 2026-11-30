using System.Text;
using System.Xml.Linq;
using MatOS.Installer;

namespace MatOS.Installer.Tests;

public class ParsingTests
{
    [Theory]
    [InlineData("Feature Name : VirtualMachinePlatform\r\nDisplay Name : Virtual Machine Platform\r\nRestart Required : Possible\r\nState : Enabled\r\n", FeatureState.Enabled)]
    [InlineData("Feature Name : VirtualMachinePlatform\r\nState : Enable Pending\r\n", FeatureState.EnablePending)]
    [InlineData("State : Disabled\r\n", FeatureState.Disabled)]
    [InlineData("State : Disabled with Payload Removed\r\n", FeatureState.Disabled)]
    [InlineData("Error: 740\r\nElevated permissions are required to run DISM.\r\n", FeatureState.Unknown)]
    [InlineData("", FeatureState.Unknown)]
    public void DISM_feature_state(string output, FeatureState expected) => Assert.Equal(expected, Parsers.DismFeatureState(output));

    [Fact]
    public void DISM_state_is_not_confused_with_the_restart_line()
        => Assert.Equal(FeatureState.Enabled, Parsers.DismFeatureState("Restart Required : Possible\nState : Enabled\nDescription : x"));

    [Theory]
    [InlineData(1u, FeatureState.Enabled)]
    [InlineData(2u, FeatureState.Disabled)]
    [InlineData(3u, FeatureState.Disabled)]
    [InlineData(4u, FeatureState.Unknown)]
    [InlineData(null, FeatureState.Unknown)]
    public void WMI_feature_state(uint? installState, FeatureState expected) => Assert.Equal(expected, Parsers.WmiFeatureState(installState));

    [Fact]
    public void The_list_of_distributions_in_UTF_8()
        => Assert.Equal(["docker-desktop", "MatOS"], Parsers.WslDistros("docker-desktop\nMatOS\n"));

    [Fact]
    public void The_list_of_distributions_from_an_older_WSL_in_UTF_16()
    {
        // read as UTF-8, UTF-16 LE leaves a NUL after every letter and a BOM in front
        var utf16 = Encoding.Unicode.GetString(Encoding.Unicode.GetPreamble()) + "Ubuntu\r\nMatOS\r\n";
        var asRead = Encoding.Latin1.GetString(Encoding.Unicode.GetBytes(utf16)).Replace("\u00FF\u00FE", "\uFEFF", StringComparison.Ordinal);
        Assert.Equal(["Ubuntu", "MatOS"], Parsers.WslDistros(asRead));
    }

    [Theory]
    [InlineData("WSL-Version: 2.7.3.0\nKernelversion: 6.6.114.1-1\n", "2.7.3.0")]
    [InlineData("WSL version: 2.4.13.0\nKernel version: 5.15.167.4-1\n", "2.4.13.0")]
    [InlineData("Copyright (c) Microsoft Corporation. All rights reserved.\n\nUsage: wsl.exe [Argument]\n", null)]
    public void The_version_of_WSL(string output, string? expected) => Assert.Equal(expected, Parsers.WslVersion(output));

    [Theory]
    [InlineData("172.24.160.2\n", "172.24.160.2")]
    [InlineData("", null)]
    [InlineData("fe80::1", null)]
    [InlineData("10.0.0", null)]
    public void The_address_of_the_distribution(string output, string? expected) => Assert.Equal(expected, Parsers.IPv4(output));

    [Theory]
    [InlineData("29.9.3\n", "29.9.3")]
    [InlineData("29.9.3 linux\n", "29.9.3")]
    [InlineData("28.0.4 windows\n", null)]
    [InlineData("", null)]
    [InlineData("Cannot connect to the Docker daemon at unix:///var/run/docker.sock.", null)]
    public void The_version_of_Docker(string output, string? expected) => Assert.Equal(expected, Parsers.DockerVersion(output));

    [Fact]
    public void Mirrored_networking_is_added_to_a_new_wslconfig()
    {
        var (text, changed) = WslConfigFile.WithMirrored(null);
        Assert.True(changed);
        Assert.Contains("[wsl2]", text, StringComparison.Ordinal);
        Assert.Contains("networkingMode=mirrored", text, StringComparison.Ordinal);
        Assert.Null(WslConfigFile.WithoutMirrored(text));
    }

    [Fact]
    public void Mirrored_networking_keeps_everything_else_of_the_wslconfig_and_goes_back_exactly()
    {
        const string original = "[wsl2]\r\nmemory=8GB\r\nnetworkingMode=nat\r\n\r\n[experimental]\r\nsparseVhd=true\r\n";
        var (text, changed) = WslConfigFile.WithMirrored(original);
        Assert.True(changed);
        Assert.Contains("memory=8GB", text, StringComparison.Ordinal);
        Assert.Contains("sparseVhd=true", text, StringComparison.Ordinal);
        Assert.Contains("networkingMode=mirrored", text, StringComparison.Ordinal);
        Assert.DoesNotContain("networkingMode=nat", text, StringComparison.Ordinal);

        // taking it back removes what the installer set (the person's nat is not restored: mirrored was set on purpose and the line is gone)
        var back = WslConfigFile.WithoutMirrored(text)!;
        Assert.Contains("memory=8GB", back, StringComparison.Ordinal);
        Assert.Contains("[experimental]", back, StringComparison.Ordinal);
        Assert.DoesNotContain("networkingMode", back, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wslconfig_that_is_mirrored_already_is_not_touched_and_never_taken_back()
    {
        const string original = "[wsl2]\nnetworkingMode = Mirrored\n";
        var (text, changed) = WslConfigFile.WithMirrored(original);
        Assert.False(changed);
        Assert.Equal(original, text);
        Assert.Equal(original, WslConfigFile.WithoutMirrored(original));
    }

    [Fact]
    public void A_wslconfig_without_the_section_gets_it_at_the_end()
    {
        var (text, _) = WslConfigFile.WithMirrored("[experimental]\nautoMemoryReclaim=gradual\n");
        Assert.True(text.IndexOf("[experimental]", StringComparison.Ordinal) < text.IndexOf("[wsl2]", StringComparison.Ordinal));
        Assert.Equal("[experimental]\r\nautoMemoryReclaim=gradual\r\n", WslConfigFile.WithoutMirrored(text));
    }

    [Fact]
    public void The_start_task_runs_before_sign_in_as_the_user_without_a_time_limit()
    {
        var xml = XDocument.Parse(TaskXml.Start(@"C:\Program Files\MatOS\MatOS.exe", "S-1-5-21-1000"));
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.NotNull(xml.Descendants(ns + "BootTrigger").SingleOrDefault());
        Assert.Equal("S4U", xml.Descendants(ns + "LogonType").Single().Value);
        Assert.Equal("S-1-5-21-1000", xml.Descendants(ns + "Principal").Single().Element(ns + "UserId")!.Value);
        Assert.Equal("HighestAvailable", xml.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("PT0S", xml.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal(@"C:\Program Files\MatOS\MatOS.exe", xml.Descendants(ns + "Command").Single().Value);
        Assert.Equal("--service", xml.Descendants(ns + "Arguments").Single().Value);
    }

    [Fact]
    public void The_sign_in_and_resume_tasks_run_at_the_sign_in_of_that_user()
    {
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var signIn = XDocument.Parse(TaskXml.SignIn(@"C:\Program Files\MatOS\MatOS.exe", "S-1-5-21-1000"));
        Assert.Equal("S-1-5-21-1000", signIn.Descendants(ns + "LogonTrigger").Single().Element(ns + "UserId")!.Value);
        Assert.Equal("InteractiveToken", signIn.Descendants(ns + "LogonType").Single().Value);
        var resume = XDocument.Parse(TaskXml.Resume(@"C:\Program Files\MatOS\MatOS.exe", "S-1-5-21-1000", quiet: true));
        Assert.Equal("--resume --quiet", resume.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal("--resume", XDocument.Parse(TaskXml.Resume("x.exe", "S-1", quiet: false)).Descendants(ns + "Arguments").Single().Value);
    }

    [Fact]
    public void Task_values_are_escaped()
    {
        var xml = XDocument.Parse(TaskXml.Start(@"C:\A & B <x>\MatOS.exe", "S-1"));
        Assert.Equal(@"C:\A & B <x>\MatOS.exe", xml.Descendants().Single(e => e.Name.LocalName == "Command").Value);
    }

    [Theory]
    [InlineData("0.1.61-20261128", "0.1.120-20261130", true)]
    [InlineData("0.1.120-20261130", "0.1.120-20261130", false)]
    [InlineData("0.2.1-20261201", "0.1.120-20261130", false)]
    [InlineData("nightly-40-20261120", "nightly-41-20261121", true)]
    [InlineData("nightly-40-20261120", "0.1.120-20261130", false)]
    [InlineData("local-20261130", "local-20261201", false)]
    [InlineData(null, "0.1.120-20261130", false)]
    public void An_update_is_a_newer_build_of_the_same_channel(string? installed, string current, bool expected)
        => Assert.Equal(expected, InstallerInfo.IsOlder(installed, current));

    [Theory]
    [InlineData("0.1.120-20261130", "release")]
    [InlineData("nightly-41-20261121", "nightly")]
    [InlineData("local-20261130", "local")]
    public void The_channel_of_a_version(string version, string channel) => Assert.Equal(channel, InstallerInfo.ChannelOf(version));
}
