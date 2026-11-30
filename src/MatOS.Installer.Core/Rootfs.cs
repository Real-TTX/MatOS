namespace MatOS.Installer;

/// <summary>
/// The Linux of the distribution MatOS: Alpine's minimal root file system, pinned to a release with its SHA-256 (SETUP-06: a file that differs is never used). Alpine's own
/// packages (Docker, Compose) come signed from its mirrors. A new Alpine release: the version and the two hashes of <c>latest-releases.yaml</c> of
/// https://dl-cdn.alpinelinux.org/alpine/latest-stable/releases/&lt;arch&gt;/ (docs/WINDOWS.md).
/// </summary>
public static class Rootfs
{
    /// <summary>The Alpine release.</summary>
    public const string Version = "3.24.4";

    /// <summary>The file for an architecture of Windows (<c>X64</c> or <c>Arm64</c>).</summary>
    public static (Uri Url, string Sha256, string File) For(string architecture)
    {
        var (arch, sha256) = architecture switch
        {
            "X64" => ("x86_64", "cdaa38cb8de3537967ee5b6c9b6cd00cc962da2b018e6eea48696bb274923012"),
            "Arm64" => ("aarch64", "4b14c18f7e90a063b61462ea1462a5732c154bf6adad594974fe6487cd98a8de"),
            _ => throw new NotSupportedException($"MatOS needs 64-bit Windows (x64 or Arm64), not {architecture}."),
        };
        var minor = string.Join('.', Version.Split('.').Take(2));
        var file = $"alpine-minirootfs-{Version}-{arch}.tar.gz";
        return (new Uri($"https://dl-cdn.alpinelinux.org/alpine/v{minor}/releases/{arch}/{file}"), sha256, file);
    }
}
