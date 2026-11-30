using System.Text.RegularExpressions;
using MatOS.Installer;

namespace MatOS.Installer.Tests;

public partial class ArgsAndTextsTests
{
    [Fact]
    public void No_arguments_is_the_install_with_the_network_on()
    {
        var args = InstallerArgs.Parse([]);
        Assert.Equal(InstallerMode.Install, args.Mode);
        Assert.False(args.Quiet);
        Assert.False(args.DryRun);
        Assert.True(args.Lan);
        Assert.Null(args.Port);
    }

    [Fact]
    public void An_unattended_install()
    {
        var args = InstallerArgs.Parse(["--quiet", "--port", "8031", "--no-lan"]);
        Assert.True(args.Quiet);
        Assert.Equal(8031, args.Port);
        Assert.False(args.Lan);
    }

    [Fact]
    public void The_uninstall_keeps_the_data_and_Docker_unless_asked()
    {
        var args = InstallerArgs.Parse(["--uninstall"]);
        Assert.Equal(InstallerMode.Uninstall, args.Mode);
        Assert.False(args.DeleteData);
        Assert.False(args.RemoveDocker);
        var all = InstallerArgs.Parse(["/uninstall", "/quiet", "--delete-data", "--remove-docker"]);
        Assert.True(all.Quiet && all.DeleteData && all.RemoveDocker);
    }

    [Theory]
    [InlineData("--service", InstallerMode.Service)]
    [InlineData("--open", InstallerMode.Open)]
    [InlineData("--resume", InstallerMode.Resume)]
    [InlineData("--install", InstallerMode.Install)]
    public void The_starts_the_installer_gives_itself(string arg, InstallerMode mode) => Assert.Equal(mode, InstallerArgs.Parse([arg]).Mode);

    [Theory]
    [InlineData("--port")]
    [InlineData("--port", "0")]
    [InlineData("--port", "65536")]
    [InlineData("--port", "eighty")]
    [InlineData("--frobnicate")]
    [InlineData("--uninstall", "--service")]
    public void A_wrong_command_line_says_what_is_wrong(params string[] argv)
    {
        var exception = Assert.Throws<InstallerArgsException>(() => InstallerArgs.Parse(argv));
        Assert.False(string.IsNullOrWhiteSpace(exception.Message));
    }

    [Fact]
    public void English_and_German_have_the_same_texts_with_the_same_placeholders()
    {
        Assert.Equal(Texts.English.Keys.Order(), Texts.German.Keys.Order());
        foreach (var (key, english) in Texts.English)
        {
            Assert.True(Placeholders(english).SequenceEqual(Placeholders(Texts.German[key])), $"{key}: the placeholders differ");
            Assert.False(string.IsNullOrWhiteSpace(Texts.German[key]), key);
        }
    }

    [Fact]
    public void Every_text_the_code_asks_for_exists_and_every_text_is_used()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "MatOS.slnx")))
        {
            root = root.Parent;
        }

        Assert.NotNull(root);
        var sources = new[] { "src/MatOS.Installer.Core", "src/MatOS.Installer" }
            .SelectMany(folder => Directory.GetFiles(Path.Combine(root.FullName, folder), "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}MatDesktop{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !file.EndsWith("Texts.cs", StringComparison.Ordinal))
            .Select(File.ReadAllText)
            .ToList();
        var used = sources.SelectMany(source => TextKey().Matches(source).Select(m => m.Groups[1].Value)).ToHashSet();
        Assert.NotEmpty(used);
        foreach (var key in used)
        {
            Assert.True(Texts.English.ContainsKey(key), $"the text {key} is missing");
        }

        foreach (var key in Texts.English.Keys)
        {
            Assert.True(used.Contains(key), $"the text {key} is never used");
        }
    }

    private static IEnumerable<string> Placeholders(string text) => Regex.Matches(text, @"\{\d+\}").Select(m => m.Value).Order();

    [GeneratedRegex("\"((?:check|step|uninstall|error|ui|entry)\\.[A-Za-z.]+)\"")]
    private static partial Regex TextKey();
}
