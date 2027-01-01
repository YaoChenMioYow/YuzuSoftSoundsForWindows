using System.Diagnostics;
using System.Text;
using Microsoft.Win32;
using YuzuSoftSoundsForWindows.Core;

namespace YuzuSoftSoundsForWindows.Daemon;

/// <summary>计划任务 / 自启控制（对应原 Python settings_sound_daemon.pyw 的 install_autostart 等）。</summary>
public static class DaemonAutostart
{
    public const string TaskName = "YuzuSoftSoundDaemon";
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string RunName = "YuzuSoftRokaSoundDaemon";
    public const string LogonChimeMutex = @"Local\YuzuSoftLogonChime";

    public static string DaemonExePath => Environment.ProcessPath ?? System.Reflection.Assembly.GetExecutingAssembly().Location;

    public static (int Code, string Output) RunQuiet(string exe, params string[] args)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return (-1, "无法启动 " + exe);
            var stdout = p.StandardOutput.ReadToEnd();
            var stderr = p.StandardError.ReadToEnd();
            p.WaitForExit(30000);
            return (p.ExitCode, stdout + stderr);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    public static bool TaskInstalled() => RunQuiet("schtasks.exe", "/query", "/tn", TaskName).Code == 0;

    public static bool TaskEnabled()
    {
        // 用 /xml 读取 <Enabled>，不受 schtasks CSV 输出的本地编码（GBK/UTF-8）影响
        var (rc, outText) = RunQuiet("schtasks.exe", "/query", "/tn", TaskName, "/xml");
        if (rc != 0) return false;
        if (outText.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase)) return false;
        if (outText.Contains("<Enabled>true</Enabled>", StringComparison.OrdinalIgnoreCase)) return true;
        return outText.Trim().Length > 0;
    }

    public static void EnableTask(bool enable)
    {
        if (TaskInstalled())
            RunQuiet("schtasks.exe", "/change", "/tn", TaskName, enable ? "/enable" : "/disable");
    }

    public static string CurrentUserSid()
    {
        var (_, outText) = RunQuiet("whoami.exe", "/user", "/fo", "csv", "/nh");
        try
        {
            var parts = outText.Trim().Split(',');
            if (parts.Length > 1) return parts[1].Trim().Trim('"');
        }
        catch
        {
            // ignore
        }
        return "";
    }

    /// <summary>计划任务定义：登录即启动 + 崩溃 1 分钟重启 + 每 5 分钟看门狗 + 不限制运行时长 + 电池也运行。</summary>
    public static string TaskXml(string exe, string args)
    {
        var sid = CurrentUserSid();
        var userXml = string.IsNullOrEmpty(sid) ? "" : $"<UserId>{Escape(sid)}</UserId>";
        var now = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss");
        var lines = new List<string>
        {
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>",
            "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">",
            "  <RegistrationInfo>",
            "    <Description>千恋＊万花 Windows 系统音效守护程序：登录即启动、崩溃自动重启、每 5 分钟看门狗。由 YuzuSoftSoundsForWindows 创建。</Description>",
            "  </RegistrationInfo>",
            "  <Triggers>",
            "    <LogonTrigger>",
            "      <Enabled>true</Enabled>",
            "      " + userXml,
            "    </LogonTrigger>",
            "    <TimeTrigger>",
            "      <Repetition>",
            "        <Interval>PT5M</Interval>",
            "        <StopAtDurationEnd>false</StopAtDurationEnd>",
            "      </Repetition>",
            "      <StartBoundary>" + now + "</StartBoundary>",
            "      <Enabled>true</Enabled>",
            "    </TimeTrigger>",
            "  </Triggers>",
            "  <Principals>",
            "    <Principal id=\"Author\">",
            "      " + userXml,
            "      <LogonType>InteractiveToken</LogonType>",
            "      <RunLevel>LeastPrivilege</RunLevel>",
            "    </Principal>",
            "  </Principals>",
            "  <Settings>",
            "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>",
            "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>",
            "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>",
            "    <AllowHardTerminate>true</AllowHardTerminate>",
            "    <StartWhenAvailable>true</StartWhenAvailable>",
            "    <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>",
            "    <IdleSettings>",
            "      <StopOnIdleEnd>false</StopOnIdleEnd>",
            "      <RestartOnIdle>false</RestartOnIdle>",
            "    </IdleSettings>",
            "    <AllowStartOnDemand>true</AllowStartOnDemand>",
            "    <Enabled>true</Enabled>",
            "    <Hidden>false</Hidden>",
            "    <RunOnlyIfIdle>false</RunOnlyIfIdle>",
            "    <WakeToRun>false</WakeToRun>",
            "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>",
            "    <Priority>7</Priority>",
            "    <RestartOnFailure>",
            "      <Interval>PT1M</Interval>",
            "      <Count>999</Count>",
            "    </RestartOnFailure>",
            "  </Settings>",
            "  <Actions Context=\"Author\">",
            "    <Exec>",
            "      <Command>" + Escape(exe) + "</Command>",
            "      <Arguments>" + Escape(args) + "</Arguments>",
            "      <WorkingDirectory>" + Escape(Path.GetDirectoryName(exe) ?? "") + "</WorkingDirectory>",
            "    </Exec>",
            "  </Actions>",
            "</Task>",
            "",
        };
        return string.Join(Environment.NewLine, lines);
    }

    private static string Escape(string s) =>
        s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");

    public static void RemoveRunKey()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            k?.DeleteValue(RunName, throwOnMissingValue: false);
        }
        catch
        {
            // ignore
        }
    }

    public static void WriteRunKey(string command)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
        k.SetValue(RunName, command, RegistryValueKind.String);
    }

    public static string? RunKeyValue()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(RunName)?.ToString();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>安装自启：计划任务直接运行守护程序 exe（登录界面即启动、看门狗、无时长上限）。</summary>
    public static bool Install(WorkspacePaths paths)
    {
        var exe = DaemonExePath;
        var xml = TaskXml(exe, "");
        Directory.CreateDirectory(paths.DataDir);
        File.WriteAllText(paths.TaskXmlPath, xml, new UnicodeEncoding(false, true));
        var (rc, outText) = RunQuiet("schtasks.exe", "/create", "/tn", TaskName, "/xml", paths.TaskXmlPath, "/f");
        if (rc != 0)
        {
            Console.Error.WriteLine($"[自启] 计划任务创建失败（rc={rc}）: {outText.Trim()}");
            Console.Error.WriteLine("[自启] 回退到 HKCU Run 方式");
            WriteRunKey($"\"{exe}\"");
            return false;
        }
        RemoveRunKey();
        return true;
    }

    public static void Remove(WorkspacePaths paths)
    {
        if (TaskInstalled()) RunQuiet("schtasks.exe", "/delete", "/tn", TaskName, "/f");
        RemoveRunKey();
    }

    /// <summary>'计划任务·已启用' / '计划任务·已停用' / 'HKCU Run' / '未设置'。</summary>
    public static string Status()
    {
        if (TaskInstalled()) return TaskEnabled() ? "计划任务·已启用" : "计划任务·已停用";
        return RunKeyValue() != null ? "HKCU Run" : "未设置";
    }

    public static bool IsRunning(WorkspacePaths paths)
    {
        if (!File.Exists(paths.DaemonPid)) return false;
        if (!int.TryParse(File.ReadAllText(paths.DaemonPid).Trim(), out var pid)) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            return !p.HasExited && p.ProcessName.StartsWith("YuzuSoftSoundsForWindows.Daemon", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static void StopRunning(WorkspacePaths paths)
    {
        EnableTask(false);
        if (File.Exists(paths.DaemonPid) && int.TryParse(File.ReadAllText(paths.DaemonPid).Trim(), out var pid))
        {
            RunQuiet("taskkill.exe", "/PID", pid.ToString(), "/F");
        }
        try { File.Delete(paths.DaemonPid); } catch { }
    }
}
