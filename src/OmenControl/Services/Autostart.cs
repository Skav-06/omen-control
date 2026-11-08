using System.Diagnostics;
using System.IO;

namespace OmenControl.Services;

/// <summary>
/// Start at logon via a Task Scheduler task with highest privileges, so the elevated app starts without a UAC
/// prompt. The task launches the app hidden in the tray (--tray).
/// </summary>
public static class Autostart
{
    const string TaskName = "OmenControl";

    public static bool IsEnabled() => Run("/Query", "/TN", TaskName) == 0;

    public static bool Enable()
    {
        string exe = Environment.ProcessPath ?? throw new InvalidOperationException("No process path");
        string file = Path.Combine(Path.GetTempPath(), "OmenControlTask.xml");
        File.WriteAllText(file, TaskXml(exe), System.Text.Encoding.Unicode);
        int rc = Run("/Create", "/F", "/TN", TaskName, "/XML", file);
        File.Delete(file);
        if (rc != 0)
        {
            Log.Write($"Autostart: schtasks /Create /XML failed ({rc})");
            rc = Run("/Create", "/F", "/TN", TaskName, "/SC", "ONLOGON", "/RL", "HIGHEST", "/DELAY", "0000:10",
                     "/TR", $"\"{exe}\" --tray");
        }
        if (rc != 0) Log.Write($"Autostart: schtasks /Create failed ({rc})");
        return rc == 0;
    }

    // XML because the schtasks switches can't turn off the 72 hour limit, which would stop the fan control
    // after three days, or the rule against starting on battery.
    static string TaskXml(string exe)
    {
        string user = System.Security.SecurityElement.Escape($@"{Environment.UserDomainName}\{Environment.UserName}");
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo><Description>OMEN Control at sign-in</Description></RegistrationInfo>
              <Principals><Principal id="Author"><UserId>{user}</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>
              <Settings>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <Priority>5</Priority>
              </Settings>
              <Triggers><LogonTrigger><Delay>PT10S</Delay><UserId>{user}</UserId></LogonTrigger></Triggers>
              <Actions Context="Author"><Exec><Command>{System.Security.SecurityElement.Escape(exe)}</Command><Arguments>--tray</Arguments></Exec></Actions>
            </Task>
            """;
    }

    public static bool Disable() => Run("/Delete", "/F", "/TN", TaskName) == 0;

    static int Run(params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            p.WaitForExit(10000);
            return p.ExitCode;
        }
        catch (Exception ex)
        {
            Log.Write($"Autostart: {ex.Message}");
            return -1;
        }
    }
}
