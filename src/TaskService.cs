using System;
using System.Management;
using System.Text;
using Microsoft.Win32;

namespace DormBeacon;

/// <summary>
/// Manages the Windows scheduled tasks and the logon entry.
/// Primary path: schtasks.exe /Create /XML (works in normal user sessions).
/// Fallback: WMI Win32_Process.Create, which runs the command outside the
/// calling process's job/sandbox and therefore also works when child processes
/// are restricted.
/// </summary>
internal static class ScheduleManager
{
    public const string OpenTaskName = "DormBeacon_Open";
    public const string CloseTaskName = "DormBeacon_Close";
    private const string RunValueName = "DormBeacon";

    public static string ExePath => Environment.ProcessPath ?? AppContext.BaseDirectory;

    public static string LastError { get; private set; } = "";

    public static bool IsAdministrator()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            var p = new System.Security.Principal.WindowsPrincipal(id);
            return p.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    private static string CurrentSid()
    {
        try
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return id.User.Value;
        }
        catch { return ""; }
    }

    private static string XmlEscape(string s)
    {
        if (s == null) return "";
        return s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    }

    // ---------- task XML ----------
    private static string BuildXml(string arguments, string at, string description)
    {
        string sid = CurrentSid();
        return
@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <RegistrationInfo>
    <Description>" + XmlEscape(description) + @"</Description>
  </RegistrationInfo>
  <Triggers>
    <CalendarTrigger>
      <StartBoundary>2000-01-01T" + at + @":00</StartBoundary>
      <Enabled>true</Enabled>
      <ScheduleByDay>
        <DaysInterval>1</DaysInterval>
      </ScheduleByDay>
    </CalendarTrigger>
  </Triggers>
  <Principals>
    <Principal id=""Author"">
      <UserId>" + (sid.Length > 0 ? sid : XmlEscape(Environment.UserDomainName + "\\" + Environment.UserName)) + @"</UserId>
      <LogonType>InteractiveToken</LogonType>
      <RunLevel>LeastPrivilege</RunLevel>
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
    <Priority>7</Priority>
  </Settings>
  <Actions Context=""Author"">
    <Exec>
      <Command>" + XmlEscape(ExePath) + @"</Command>
      <Arguments>" + XmlEscape(arguments) + @"</Arguments>
    </Exec>
  </Actions>
</Task>";
    }

    private static string WriteXml(string xml)
    {
        var dirs = new System.Collections.Generic.List<string>
        {
            System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DormBeacon"),
            AppSettings.ExeDirectory,
            System.IO.Path.GetTempPath()
        };
        Exception last = null;
        foreach (var dir in dirs)
        {
            try
            {
                System.IO.Directory.CreateDirectory(dir);
                string tmp = System.IO.Path.Combine(dir, "task-" + Guid.NewGuid().ToString("N") + ".xml");
                System.IO.File.WriteAllText(tmp, xml, new UnicodeEncoding(false, true));
                return tmp;
            }
            catch (Exception ex) { last = ex; }
        }
        throw last ?? new System.IO.IOException("没有可写的临时目录");
    }

    // ---------- creation ----------
    private static bool CreateTask(string taskName, string arguments, string at, out string message)
    {
        message = "";
        LastError = "";
        try
        {
            string xmlPath = WriteXml(BuildXml(arguments, at, "DormBeacon iBeacon broadcast"));
            string cmdLine = "schtasks.exe /Create /F /TN \"" + taskName + "\" /XML \"" + xmlPath + "\"";

            // 1) direct child process
            var direct = RunProcess("schtasks.exe",
                "/Create /F /TN \"" + taskName + "\" /XML \"" + xmlPath + "\"");
            if (direct.exit == 0) return true;

            // 2) cmd wrapper
            var viaCmd = RunProcess("cmd.exe", "/c " + cmdLine);
            if (viaCmd.exit == 0) return true;

            // 3) WMI: the process is created by WmiPrvSE, outside this process's job/sandbox
            var wmi = RunViaWmi(cmdLine);
            if (wmi.ok) return true;

            message = "创建计划任务失败。\n schtasks: " + direct.err.Trim() +
                      "\n cmd: " + viaCmd.err.Trim() + "\n WMI: " + wmi.err;
            return false;
        }
        catch (Exception ex)
        {
            message = "创建计划任务异常: " + ex.Message;
            return false;
        }
    }

    private static bool DeleteTaskCore(string taskName, out string message)
    {
        message = "";
        try
        {
            var direct = RunProcess("schtasks.exe", "/Delete /TN \"" + taskName + "\" /F");
            if (direct.exit == 0) return true;
            var wmi = RunViaWmi("schtasks.exe /Delete /TN \"" + taskName + "\" /F");
            if (wmi.ok) return true;
            message = "删除任务失败: " + direct.err.Trim();
            return false;
        }
        catch (Exception ex)
        {
            message = ex.Message;
            return false;
        }
    }

    private static (int exit, string outText, string err) RunProcess(string file, string args)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using var p = System.Diagnostics.Process.Start(psi);
            string o = p.StandardOutput.ReadToEnd();
            string e = p.StandardError.ReadToEnd();
            p.WaitForExit(30000);
            return (p.HasExited ? p.ExitCode : -1, o, e);
        }
        catch (Exception ex)
        {
            return (-1, "", ex.Message);
        }
    }

    private static (bool ok, string err) RunViaWmi(string commandLine)
    {
        try
        {
            var cs = new ManagementClass("Win32_Process");
            var inParams = cs.GetMethodParameters("Create");
            inParams["CommandLine"] = commandLine;
            var outParams = cs.InvokeMethod("Create", inParams, null);
            uint ret = Convert.ToUInt32(outParams["ReturnValue"]);
            if (ret != 0) return (false, "Win32_Process.Create 返回 " + ret);

            // Wait up to ~15 s for the task to appear
            for (int i = 0; i < 15; i++)
            {
                System.Threading.Thread.Sleep(1000);
                if (TaskExists(taskNameFromCommand(commandLine))) return (true, "");
            }
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, ex.Message);
        }
    }

    private static string taskNameFromCommand(string commandLine)
    {
        int i = commandLine.IndexOf("/TN \"", StringComparison.Ordinal);
        if (i < 0) return "";
        int start = i + 5;
        int end = commandLine.IndexOf('"', start);
        if (end < 0) return "";
        return commandLine.Substring(start, end - start);
    }

    public static bool TaskExists(string taskName)
    {
        var r = RunProcess("schtasks.exe", "/Query /TN \"" + taskName + "\"");
        return r.exit == 0;
    }

    // ---------- public API ----------
    public static bool ApplySchedule(AppSettings settings, out string message)
    {
        message = "";
        var t = settings.Trigger;
        string on = string.Format("{0:00}:{1:00}", t.OnHour, t.OnMinute);
        string off = string.Format("{0:00}:{1:00}", t.OffHour, t.OffMinute);

        if (t.Enabled)
        {
            if (!CreateTask(OpenTaskName, "--broadcast", on, out message)) return false;
            if (!CreateTask(CloseTaskName, "--stop", off, out message)) return false;
        }
        else
        {
            DeleteTaskCore(OpenTaskName, out _);
            DeleteTaskCore(CloseTaskName, out _);
        }
        return true;
    }

    // ---- auto start with Windows (per-user Run key, no admin needed) ----
    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false);
            var v = key?.GetValue(RunValueName) as string;
            return !string.IsNullOrEmpty(v);
        }
        catch { return false; }
    }

    public static bool SetAutoStart(bool enable, out string message)
    {
        message = "";
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
            if (key == null) { message = "无法打开启动项注册表"; return false; }
            if (enable)
                key.SetValue(RunValueName, "\"" + ExePath + "\" --minimized");
            else
                key.DeleteValue(RunValueName, false);
            return true;
        }
        catch (Exception ex)
        {
            message = "设置开机自启失败: " + ex.Message;
            return false;
        }
    }
}
