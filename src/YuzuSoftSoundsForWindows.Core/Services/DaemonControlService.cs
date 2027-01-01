using System.Xml.Linq;
using System.Diagnostics;
using System.IO;
using System.Text;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

/// <summary>守护程序控制：状态查询、启动、停止、重启、自启安装/移除、通过命名管道获取守护运行信息。</summary>
public interface IDaemonControlService
{
    DaemonStatus GetStatus();
    Task<bool> StartAsync();
    Task<bool> StopAsync();
    Task<bool> RestartAsync();
    bool InstallAutostart();
    void RemoveAutostart();
    string AutostartText();
    string? DaemonExePath { get; }
    string ReadRecentLog(int maxLines = 200);
}

public sealed class DaemonControlService : IDaemonControlService
{
    public const string PipeName = "YuzuSoftSoundsForWindows.Daemon";
    private readonly WorkspacePaths _paths;
    private string? _autostartCacheText;
    private DateTime _autostartCacheAt = DateTime.MinValue;

    public DaemonControlService(WorkspacePaths paths) => _paths = paths;

    public string? DaemonExePath
    {
        get
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "daemon", "YuzuSoftSoundsForWindows.Daemon.exe"),
                Path.Combine(AppContext.BaseDirectory, "YuzuSoftSoundsForWindows.Daemon.exe"),
                Path.Combine(_paths.WorkspaceRoot, "src", "YuzuSoftSoundsForWindows.Daemon", "bin", "Debug", "net10.0-windows", "YuzuSoftSoundsForWindows.Daemon.exe"),
                Path.Combine(_paths.WorkspaceRoot, "src", "YuzuSoftSoundsForWindows.Daemon", "bin", "Release", "net10.0-windows", "YuzuSoftSoundsForWindows.Daemon.exe"),
            };
            return candidates.FirstOrDefault(File.Exists);
        }
    }

    public string AutostartText()
    {
        if (_autostartCacheText != null && (DateTime.UtcNow - _autostartCacheAt).TotalSeconds < 10)
            return _autostartCacheText;
        var text = "未知";
        try
        {
            if (IsTaskInstalled(out var enabled))
                text = enabled ? "计划任务·已启用" : "计划任务·已停用";
            else if (HasRunKey()) text = "HKCU Run";
            else text = "未设置";
        }
        catch
        {
            text = "未知";
        }
        _autostartCacheText = text;
        _autostartCacheAt = DateTime.UtcNow;
        return text;
    }

    private static (int Code, string Output) Run(string exe, params string[] args)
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
            if (p == null) return (-1, "");
            var o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(20000);
            return (p.ExitCode, o);
        }
        catch (Exception ex)
        {
            return (-1, ex.Message);
        }
    }

    private bool IsTaskInstalled(out bool enabled)
    {
        enabled = false;
        var (rc, _) = Run("schtasks.exe", "/query", "/tn", "YuzuSoftSoundDaemon");
        if (rc != 0) return false;
        var (rc2, outText) = Run("schtasks.exe", "/query", "/tn", "YuzuSoftSoundDaemon", "/xml");
        enabled = rc2 == 0
                  && !outText.Contains("<Enabled>false</Enabled>", StringComparison.OrdinalIgnoreCase)
                  && (outText.Contains("<Enabled>true</Enabled>", StringComparison.OrdinalIgnoreCase) || outText.Trim().Length > 0);
        return true;
    }

    private static bool HasRunKey()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
            return k?.GetValue("YuzuSoftRokaSoundDaemon") != null;
        }
        catch
        {
            return false;
        }
    }

    public bool IsRunning()
    {
        if (!File.Exists(_paths.DaemonPid)) return false;
        if (!int.TryParse(File.ReadAllText(_paths.DaemonPid).Trim(), out var pid)) return false;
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

    /// <summary>通过命名管道向正在运行的守护程序查询状态（失败返回 null）。</summary>
    public string? QueryDaemonPipe(string command = "STATUS", int timeoutMs = 2000)
    {
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", PipeName,
                System.IO.Pipes.PipeDirection.InOut, System.IO.Pipes.PipeOptions.Asynchronous);
            client.Connect(timeoutMs);
            using var writer = new StreamWriter(client, new UTF8Encoding(false)) { AutoFlush = true };
            using var reader = new StreamReader(client, Encoding.UTF8);
            writer.WriteLine(command);
            return reader.ReadLine();
        }
        catch
        {
            return null;
        }
    }

    public DaemonStatus GetStatus()
    {
        var running = IsRunning();
        int? pid = null;
        string? pipeInfo = null;
        string? mode = null, character = null;
        if (running && int.TryParse(File.ReadAllText(_paths.DaemonPid).Trim(), out var p)) pid = p;
        if (running)
        {
            pipeInfo = QueryDaemonPipe("STATUS");
            if (pipeInfo != null)
            {
                try
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(pipeInfo);
                    if (doc.RootElement.TryGetProperty("mode", out var m)) mode = m.GetString();
                    if (doc.RootElement.TryGetProperty("character", out var c)) character = c.GetString();
                }
                catch { }
            }
        }
        IsTaskInstalled(out var enabled);
        var taskInstalled = TaskExists();
        return new DaemonStatus
        {
            Running = running,
            Pid = pid,
            AutostartText = AutostartText(),
            TaskInstalled = taskInstalled,
            TaskEnabled = taskInstalled && enabled,
            Mode = mode,
            Character = character,
            PipelineMessage = pipeInfo,
        };
    }

    private static bool TaskExists() => Run("schtasks.exe", "/query", "/tn", "YuzuSoftSoundDaemon").Code == 0;

    private static string TaskXml() => Run("schtasks.exe", "/query", "/tn", "YuzuSoftSoundDaemon", "/xml").Output;

    private static string? TaskExecCommand()
    {
        try
        {
            var xml = TaskXml();
            if (string.IsNullOrWhiteSpace(xml)) return null;
            var doc = System.Xml.Linq.XDocument.Parse(xml);
            XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
            return doc.Descendants(ns + "Exec").Elements(ns + "Command").FirstOrDefault()?.Value?.Trim();
        }
        catch
        {
            return null;
        }
    }

    public Task<bool> StartAsync() => Task.Run(() =>
    {
        try
        {
            if (IsRunning()) return true;
            var exe = DaemonExePath;
            if (exe == null) return false;
            var cmd = TaskExecCommand();
            if (cmd == null || !string.Equals(cmd, exe, StringComparison.OrdinalIgnoreCase))
            {
                if (!InstallAutostart()) return false;
            }
            Run("schtasks.exe", "/change", "/tn", "YuzuSoftSoundDaemon", "/enable");
            _autostartCacheText = null;
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = true, // 不继承调用方的 stdout 管道，避免调用方等待管道 EOF
                WorkingDirectory = Path.GetDirectoryName(exe)!,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            Process.Start(psi);
            for (int i = 0; i < 24; i++)
            {
                Thread.Sleep(250);
                if (IsRunning()) return true;
            }
            return IsRunning();
        }
        catch
        {
            return false;
        }
    });

    public Task<bool> StopAsync() => Task.Run(() =>
    {
        try
        {
            if (TaskExists()) Run("schtasks.exe", "/change", "/tn", "YuzuSoftSoundDaemon", "/disable");
            if (!File.Exists(_paths.DaemonPid)) return false;
            if (!int.TryParse(File.ReadAllText(_paths.DaemonPid).Trim(), out var pid)) return false;
            var (rc, _) = Run("taskkill.exe", "/PID", pid.ToString(), "/F");
            try { File.Delete(_paths.DaemonPid); } catch { }
            _autostartCacheText = null;
            return rc == 0;
        }
        catch
        {
            return false;
        }
    });

    public async Task<bool> RestartAsync()
    {
        await StopAsync();
        await Task.Delay(600);
        return await StartAsync();
    }

    public bool InstallAutostart()
    {
        try
        {
            var exe = DaemonExePath;
            if (exe == null) return false;
            // 直接调用守护程序的 --install，避免两处 TaskXml 逻辑不一致
            var (rc, _) = Run(exe, "--install");
            _autostartCacheText = null;
            return rc == 0;
        }
        catch
        {
            return false;
        }
    }

    public void RemoveAutostart()
    {
        try
        {
            var exe = DaemonExePath;
            if (exe != null) Run(exe, "--remove-autostart");
            else
            {
                Run("schtasks.exe", "/delete", "/tn", "YuzuSoftSoundDaemon", "/f");
                try
                {
                    using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", writable: true);
                    k?.DeleteValue("YuzuSoftRokaSoundDaemon", throwOnMissingValue: false);
                }
                catch { }
            }
            _autostartCacheText = null;
        }
        catch
        {
            // ignore
        }
    }

    public string ReadRecentLog(int maxLines = 200)
    {
        var log = new Logging.FileLog(_paths.DaemonLog);
        return string.Join("\n", log.Tail(maxLines));
    }
}
