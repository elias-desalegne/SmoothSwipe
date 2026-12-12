using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using Microsoft.Win32;
using SmoothSwipe.Native;

namespace SmoothSwipe.Actions;

public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string AppName = "SmoothSwipe";
    private const string TaskName = "SmoothSwipe_AutoStart";

    public static bool IsStartupEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, false);
            if (key?.GetValue(AppName) is string val && !string.IsNullOrWhiteSpace(val))
                return true;
        }
        catch
        {
            // Fall through to scheduled task check
        }

        return RunSchtasks($"/Query /TN \"{TaskName}\"") == 0;
    }

    public static void SetStartupEnabled(bool enabled)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, true);
            string? exePath = Process.GetCurrentProcess().MainModule?.FileName;

            if (enabled)
            {
                if (string.IsNullOrWhiteSpace(exePath)) return;

                if (Win32Interop.IsCurrentProcessElevated())
                {
                    // Use Task Scheduler with Highest Privileges (same pattern as Microsoft PowerToys)
                    // with battery & unlimited-runtime flags so SmoothSwipe starts silently at logon
                    // with full Task Manager / Windhawk support and zero UAC prompt.
                    if (CreateElevatedLogonTask(exePath))
                    {
                        key?.DeleteValue(AppName, false);
                        return;
                    }
                }
                else if (RunSchtasks($"/Query /TN \"{TaskName}\"") == 0)
                {
                    // Elevated scheduled task is already registered; avoid adding a duplicate HKCU\Run entry.
                    key?.DeleteValue(AppName, false);
                    return;
                }

                key?.SetValue(AppName, $"\"{exePath}\" --minimized");
            }
            else
            {
                key?.DeleteValue(AppName, false);
                _ = RunSchtasks($"/Delete /F /TN \"{TaskName}\"");
            }
        }
        catch
        {
            // Ignore permission issues gracefully
        }
    }

    private static bool CreateElevatedLogonTask(string exePath)
    {
        string userId = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name) ?? string.Empty;
        string escapedExe = SecurityElement.Escape(exePath) ?? exePath;
        string escapedWorkDir = SecurityElement.Escape(Path.GetDirectoryName(exePath) ?? string.Empty) ?? string.Empty;

        string xml = $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.3" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{userId}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{userId}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowHardTerminate>false</AllowHardTerminate>
                <StartWhenAvailable>true</StartWhenAvailable>
                <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <Enabled>true</Enabled>
                <Hidden>false</Hidden>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Priority>5</Priority>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>"{escapedExe}"</Command>
                  <Arguments>--minimized</Arguments>
                  <WorkingDirectory>{escapedWorkDir}</WorkingDirectory>
                </Exec>
              </Actions>
            </Task>
            """;

        string tempXml = Path.Combine(Path.GetTempPath(), $"SmoothSwipe_Task_{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(tempXml, xml, System.Text.Encoding.Unicode);
            return RunSchtasks($"/Create /F /TN \"{TaskName}\" /XML \"{tempXml}\"") == 0;
        }
        finally
        {
            try { if (File.Exists(tempXml)) File.Delete(tempXml); } catch { }
        }
    }

    private static int RunSchtasks(string arguments)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo
            {
                FileName = "schtasks.exe",
                Arguments = arguments,
                UseShellExecute = false,
                CreateNoWindow = true
            });
            if (proc is null) return -1;
            if (!proc.WaitForExit(3000)) return -1;
            return proc.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}
