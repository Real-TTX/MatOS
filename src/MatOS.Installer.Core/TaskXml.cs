using System.Security;

namespace MatOS.Installer;

/// <summary>
/// The definitions of the scheduled tasks, as Task Scheduler's XML (schtasks /Create /XML). All of them run <c>MatOS.exe</c> as the user who installed (the WSL distribution is theirs)
/// with the highest rights, without a time limit.
/// </summary>
public static class TaskXml
{
    /// <summary>
    /// <c>\MatOS\Start</c>: at the start of Windows, before anyone signs in (logon type S4U: no password is kept), <c>MatOS.exe --service</c>; started again a minute after it stops.
    /// </summary>
    public static string Start(string exe, string userSid) => Task(
        "Starts the Docker of MatOS (the WSL distribution MatOS) when Windows starts, and keeps it running.",
        "<BootTrigger><Enabled>true</Enabled><Delay>PT30S</Delay></BootTrigger>",
        userSid, "S4U", exe, "--service");

    /// <summary><c>\MatOS\Start at sign-in</c>: the same at the sign-in of the user, for a Windows where the start before sign-in does not reach WSL.</summary>
    public static string SignIn(string exe, string userSid) => Task(
        "Starts the Docker of MatOS when its user signs in, if it does not run yet.",
        $"<LogonTrigger><Enabled>true</Enabled><UserId>{Escape(userSid)}</UserId><Delay>PT15S</Delay></LogonTrigger>",
        userSid, "InteractiveToken", exe, "--service");

    /// <summary><c>\MatOS\Resume setup</c>: at the next sign-in after the restart WSL needed, the setup goes on (<c>--resume</c>, <c>--quiet</c> for an unattended install).</summary>
    public static string Resume(string exe, string userSid, bool quiet) => Task(
        "Goes on with the setup of MatOS after the restart that WSL needed.",
        $"<LogonTrigger><Enabled>true</Enabled><UserId>{Escape(userSid)}</UserId></LogonTrigger>",
        userSid, "InteractiveToken", exe, quiet ? "--resume --quiet" : "--resume");

    private static string Task(string description, string trigger, string userSid, string logonType, string exe, string arguments) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.4" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>MatOS</Author>
            <Description>{Escape(description)}</Description>
          </RegistrationInfo>
          <Triggers>
            {trigger}
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>{Escape(userSid)}</UserId>
              <LogonType>{logonType}</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>true</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <IdleSettings>
              <StopOnIdleEnd>false</StopOnIdleEnd>
              <RestartOnIdle>false</RestartOnIdle>
            </IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <WakeToRun>false</WakeToRun>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>5</Priority>
            <RestartOnFailure>
              <Interval>PT1M</Interval>
              <Count>999</Count>
            </RestartOnFailure>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{Escape(exe)}</Command>
              <Arguments>{Escape(arguments)}</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

    private static string Escape(string text) => SecurityElement.Escape(text) ?? string.Empty;
}
