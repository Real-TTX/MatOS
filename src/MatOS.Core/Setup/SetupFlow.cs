using MatOS.Core.Configuration;

namespace MatOS.Core.Setup;

/// <summary>
/// Where the first start goes on (docs/ARCHITECTURE.md "The first start"): the screen that follows from what is stored, so every page of it, the old wizard and
/// the widget Setup send the person to the same place, and a second tab or the back button cannot start a second run.
/// </summary>
public static class SetupFlow
{
    /// <summary>The screen of the engines: leaving it queues MatDock and MatSMTP (phase 1).</summary>
    public const string EnginesPage = "/Setup/Engines";

    /// <summary>The screen of the way to the apps (phase 1 until the way is confirmed).</summary>
    public const string ChoosePage = "/Setup/Choose";

    /// <summary>The progress screen (phase 2; it offers the next screen itself).</summary>
    public const string ProgressPage = "/Setup/Progress";

    /// <summary>The screen of the sign-in in MatIdentity (after the progress; it waits for the line "signin").</summary>
    public const string AccountPage = "/Setup/Account";

    /// <summary>The screen of the mail (the last one; it waits for MatSMTP).</summary>
    public const string MailPage = "/Setup/Mail";

    /// <summary>
    /// Where the assistant ends: the home screen, on the same address (127.0.0.1 since Welcome), which opens the list "Getting started" in a window
    /// (<c>?start=1</c>, js/os.js). A query and not a hash: it survives the return address of a sign-in.
    /// </summary>
    public static string DesktopUrl() => "/?start=1";

    /// <summary>
    /// The screen the first start goes on at: the home screen for a MatOS set up before the runs existed (the old wizard, no run), the engines while there is
    /// no run, the choices while the run is in phase 1, else the progress screen.
    /// </summary>
    public static string NextPage(SystemConfig config) => config.Setup switch
    {
        null when config.WizardCompleted => "/",
        null => EnginesPage,
        { } run when !SetupPlan.Continued(run) => ChoosePage,
        _ => ProgressPage,
    };

    /// <summary>The entry of the menus, *Setup assistant* (owner, 2026-12-07: the menu started the old wizard).</summary>
    public const string ResumePage = "/Setup/Resume";

    /// <summary>The list *Getting started*, where a MatOS set up before the runs of the first start goes on.</summary>
    public const string StartPage = "/Start";

    /// <summary>
    /// Where *Setup assistant* of the menus leads, at any time after the first start: the screen the first start stands at (<see cref="NextPage"/>: the
    /// progress screen with every line, Try again and the way on to the account and the mail), or *Getting started* for a MatOS set up before the runs (it has
    /// no lines to show). The domain, the DNS account and the engines are changed in the settings; the first start is never begun again beside its run.
    /// </summary>
    public static string ResumeTarget(SystemConfig config)
        => NextPage(config) is var next && next == "/" ? StartPage : next;

    /// <summary>
    /// What the first start stores as <see cref="SystemConfig.LocalName"/>: <c>127.0.0.1</c>, where its browser is, before MatIdentity and the apps are installed.
    /// A MatIdentity that is there already (<paramref name="identityIsThere"/>, installed or being installed) keeps its name: its address is the issuer of every
    /// sign-in, and nothing here deploys it again.
    /// </summary>
    public static string? LocalNameOf(string? stored, bool identityIsThere)
        => stored ?? (identityIsThere ? null : SystemConfig.Loopback);

    /// <summary>
    /// The same page at <c>127.0.0.1</c> when the browser came as <c>localhost</c> (<c>http://127.0.0.1:8030/Setup</c>), else null. Docker Desktop may stop
    /// answering <c>localhost</c> once MatOS joined its network, and a cookie made for <c>localhost</c> is not sent to <c>127.0.0.1</c>: the first start moves
    /// there before the account exists. The web project passes the parts of the request (<c>SetupRequests.LoopbackOf</c>).
    /// </summary>
    public static string? LoopbackOf(string scheme, string host, int? port, string path)
        => string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            ? $"{scheme}://{SystemConfig.Loopback}{(port is { } p ? $":{p}" : string.Empty)}{path}"
            : null;

    /// <summary>
    /// The sign-in at <c>127.0.0.1</c> when the browser came as <c>localhost</c> (a shortcut, the installer) and MatIdentity (<paramref name="authority"/>) is at
    /// <c>127.0.0.1</c>, else null: for the browser the two names are two sites, and an app in the window of MatOS would not see that the person is signed in.
    /// </summary>
    public static string? SignInLoopbackOf(string? authority, string scheme, string host, int? port, string path)
        => Uri.TryCreate(authority, UriKind.Absolute, out var signIn) && signIn.Host == SystemConfig.Loopback ? LoopbackOf(scheme, host, port, path) : null;
}
