namespace MatOS.Installer;

/// <summary>What a start of the installer is for.</summary>
public enum InstallerMode
{
    /// <summary>Install MatOS (or update it, or repair it: the same window, SETUP-01).</summary>
    Install,

    /// <summary>Remove MatOS (SETUP-04).</summary>
    Uninstall,

    /// <summary>Go on after the restart that WSL needed (the task "Resume setup" starts it at the next sign-in).</summary>
    Resume,

    /// <summary>The start task: Docker in the distribution MatOS running, the ports of the network forwarded, and kept so.</summary>
    Service,

    /// <summary>The Start menu entry: MatOS started if it is not, then opened in the browser.</summary>
    Open,
}

/// <summary>
/// The command line of the installer (SETUP-05): <c>MatOS-Setup.exe [--quiet] [--dry-run] [--port 8030] [--no-lan]</c>, <c>--uninstall [--quiet] [--delete-data] [--remove-docker]</c>,
/// and the starts the installer gives itself: <c>--resume</c>, <c>--service</c>, <c>--open</c>.
/// </summary>
public sealed record InstallerArgs
{
    /// <summary>The port MatOS answers on when nothing else is asked.</summary>
    public const int DefaultPort = 8030;

    /// <summary>What this start is for.</summary>
    public InstallerMode Mode { get; init; } = InstallerMode.Install;

    /// <summary>No window: the values come from the command line, the result is the exit code (SETUP-05).</summary>
    public bool Quiet { get; init; }

    /// <summary>Looks at this computer and shows what would be done, but changes nothing (no administrator rights needed).</summary>
    public bool DryRun { get; init; }

    /// <summary>The port of MatOS on this computer; null takes 8030, or the next free one.</summary>
    public int? Port { get; init; }

    /// <summary>MatOS and its apps reachable from other devices of the network (on by default).</summary>
    public bool Lan { get; init; } = true;

    /// <summary>The uninstall also deletes the data of MatOS (off by default, SETUP-04).</summary>
    public bool DeleteData { get; init; }

    /// <summary>The uninstall also removes the Docker of MatOS: the WSL distribution with every app in it (off by default).</summary>
    public bool RemoveDocker { get; init; }

    /// <summary>Reads the command line; an unknown or incomplete argument is an error with a sentence for the person.</summary>
    public static InstallerArgs Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        var result = new InstallerArgs();
        var modes = 0;
        for (var i = 0; i < args.Count; i++)
        {
            var arg = args[i].Trim();
            var name = arg.StartsWith('/') ? "--" + arg[1..] : arg;
            switch (name.ToLowerInvariant())
            {
                case "--quiet" or "-q" or "--silent":
                    result = result with { Quiet = true };
                    break;
                case "--dry-run" or "--whatif":
                    result = result with { DryRun = true };
                    break;
                case "--no-lan":
                    result = result with { Lan = false };
                    break;
                case "--delete-data":
                    result = result with { DeleteData = true };
                    break;
                case "--remove-docker":
                    result = result with { RemoveDocker = true };
                    break;
                case "--port":
                    if (i + 1 >= args.Count || !int.TryParse(args[i + 1], out var port) || port is < 1 or > 65535)
                    {
                        throw new InstallerArgsException("--port needs a number between 1 and 65535, for example --port 8030.");
                    }

                    result = result with { Port = port };
                    i++;
                    break;
                case "--uninstall":
                    result = result with { Mode = InstallerMode.Uninstall };
                    modes++;
                    break;
                case "--resume":
                    result = result with { Mode = InstallerMode.Resume };
                    modes++;
                    break;
                case "--service":
                    result = result with { Mode = InstallerMode.Service };
                    modes++;
                    break;
                case "--open":
                    result = result with { Mode = InstallerMode.Open };
                    modes++;
                    break;
                case "--install":
                    modes++;
                    break;
                default:
                    throw new InstallerArgsException($"Unknown argument '{arg}'. {Usage}");
            }
        }

        if (modes > 1)
        {
            throw new InstallerArgsException($"Only one of --install, --uninstall, --resume, --service and --open. {Usage}");
        }

        return result;
    }

    /// <summary>The short help.</summary>
    public const string Usage =
        "Usage: MatOS-Setup.exe [--quiet] [--dry-run] [--port 8030] [--no-lan] | --uninstall [--quiet] [--delete-data] [--remove-docker]";
}

/// <summary>A command line the installer cannot use (exit code 64).</summary>
public sealed class InstallerArgsException(string message) : Exception(message);
