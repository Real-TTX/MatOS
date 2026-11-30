using System.Text.RegularExpressions;

namespace MatOS.Installer;

/// <summary>What the installer reads from the answers of Windows' tools (every one has a test).</summary>
public static partial class Parsers
{
    /// <summary>The state of a feature in the English answer of <c>dism /online /english /get-featureinfo</c> (<c>State : Enable Pending</c>).</summary>
    public static FeatureState DismFeatureState(string output)
    {
        var match = StateLine().Match(output ?? string.Empty);
        if (!match.Success)
        {
            return FeatureState.Unknown;
        }

        return match.Groups[1].Value.Trim().ToLowerInvariant() switch
        {
            "enabled" => FeatureState.Enabled,
            "enable pending" => FeatureState.EnablePending,
            "disabled" or "disabled with payload removed" or "disable pending" => FeatureState.Disabled,
            _ => FeatureState.Unknown,
        };
    }

    /// <summary>The state of a feature by <c>Win32_OptionalFeature.InstallState</c> (1 on, 2 off, 3 absent): without administrator rights, no "pending".</summary>
    public static FeatureState WmiFeatureState(uint? installState) => installState switch
    {
        1 => FeatureState.Enabled,
        2 or 3 => FeatureState.Disabled,
        _ => FeatureState.Unknown,
    };

    /// <summary>
    /// The names of <c>wsl --list --quiet</c>. With <c>WSL_UTF8=1</c> the answer is UTF-8; an older WSL answers in UTF-16 anyway, which reads as a NUL after every letter: those
    /// are dropped.
    /// </summary>
    public static IReadOnlyList<string> WslDistros(string output) => (output ?? string.Empty)
        .Replace("\0", string.Empty, StringComparison.Ordinal)
        .Replace("﻿", string.Empty, StringComparison.Ordinal)
        .Split('\n')
        .Select(line => line.Trim().TrimStart('*').Trim())
        .Where(line => line.Length > 0)
        .ToList();

    /// <summary>The version of WSL in the first line of <c>wsl --version</c> (<c>WSL-Version: 2.7.3.0</c>, <c>WSL version: 2.7.3.0</c>), or null.</summary>
    public static string? WslVersion(string output)
    {
        var text = (output ?? string.Empty).Replace("\0", string.Empty, StringComparison.Ordinal);
        var match = WslVersionLine().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>An IPv4 address (the answer of <c>matos ip</c>), or null.</summary>
    public static string? IPv4(string output)
    {
        var text = (output ?? string.Empty).Trim();
        return System.Net.IPAddress.TryParse(text, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork && text.Count(c => c == '.') == 3
            ? text
            : null;
    }

    /// <summary>
    /// The version of a Docker Engine that runs Linux containers (<c>docker version --format "{{.Server.Version}} {{.Server.Os}}"</c>: <c>29.0.1 linux</c>), or null: no answer, or
    /// an engine of Windows containers (Docker Desktop switched to them, Docker on Windows Server), which cannot run MatOS.
    /// </summary>
    public static string? DockerVersion(string output)
    {
        var line = (output ?? string.Empty).Trim().Split('\n', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault()?.Trim();
        if (line is not { Length: > 0 } || !char.IsDigit(line[0]))
        {
            return null;
        }

        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 1 || parts[1].Equals("linux", StringComparison.OrdinalIgnoreCase) ? parts[0] : null;
    }

    [GeneratedRegex(@"^\s*State\s*:\s*(.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex StateLine();

    [GeneratedRegex(@"WSL[^:\r\n]*:\s*(\d+(?:\.\d+){1,3})", RegexOptions.IgnoreCase)]
    private static partial Regex WslVersionLine();
}
