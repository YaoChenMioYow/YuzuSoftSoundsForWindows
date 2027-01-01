using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Logging;

namespace YuzuSoftSoundsForWindows.Daemon;

public static class Program
{
    private static readonly string[] KnownArgs = { "--debug", "--install", "--remove-autostart", "--stop", "--status", "--run" };

    private static void Usage()
    {
        Console.WriteLine("YuzuSoftSoundsForWindows.Daemon — 系统音效后台守护程序");
        Console.WriteLine("用法:");
        Console.WriteLine("  YuzuSoftSoundsForWindows.Daemon [--debug]           启动守护（后台常驻）");
        Console.WriteLine("  YuzuSoftSoundsForWindows.Daemon --install           安装开机自启（计划任务，失败回退 HKCU Run）");
        Console.WriteLine("  YuzuSoftSoundsForWindows.Daemon --remove-autostart  移除开机自启");
        Console.WriteLine("  YuzuSoftSoundsForWindows.Daemon --stop              停止正在运行的守护程序并暂停自启");
        Console.WriteLine("  YuzuSoftSoundsForWindows.Daemon --status            查看运行状态");
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AttachConsole(int dwProcessId);
    private const int ATTACH_PARENT_PROCESS = -1;

    private static int Main(string[] args)
    {
        // WinExe 默认不创建控制台；仅当用户显式传 CLI 参数（--status/--install/...）时附加到父终端打印输出
        bool cliMode = args.Length > 0 && args.Any(a => a is "--status" or "--install" or "--remove-autostart" or "--stop");
        if (cliMode) AttachConsole(ATTACH_PARENT_PROCESS);
        try
        {
            return RunMain(args, cliMode);
        }
        finally
        {
            if (cliMode) Console.Out.Flush();
        }
    }

    private static int RunMain(string[] args, bool cliMode)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var paths = WorkspacePaths.Detect();
        var log = new FileLog(paths.DaemonLog);
        if (args.Length == 0)
        {
            // 无参数：如果已经有实例在运行就直接退出；否则常驻
            var mutex0 = DaemonCore.AcquireSingleInstance();
            if (mutex0 == null) return 0;
            new DaemonCore(paths).Run(mutex0);
            return 0;
        }
        var unknown = args.Where(a => !KnownArgs.Contains(a)).ToList();
        if (unknown.Count > 0 && !args.Contains("--debug"))
        {
            var a = unknown[0];
            if (!a.StartsWith("--")) return 0; // 兼容忽略未知位置参数
        }
        var debug = args.Contains("--debug");
        if (debug) log.Write("debug mode enabled");
        if (args.Contains("--install"))
        {
            var ok = DaemonAutostart.Install(paths);
            Console.WriteLine(ok ? "[自启] 已创建计划任务 " + DaemonAutostart.TaskName + "（登录界面即启动、每 5 分钟看门狗、无运行时长上限）"
                : "[自启] 计划任务创建失败，已回退到 HKCU Run");
            return ok ? 0 : 1;
        }
        if (args.Contains("--remove-autostart"))
        {
            DaemonAutostart.Remove(paths);
            Console.WriteLine("[自启] 已删除计划任务并清理 HKCU Run");
            return 0;
        }
        if (args.Contains("--stop"))
        {
            DaemonAutostart.StopRunning(paths);
            Console.WriteLine("[停止] 已停止守护程序并暂停计划任务");
            return 0;
        }
        if (args.Contains("--status"))
        {
            Console.WriteLine(DaemonAutostart.IsRunning(paths) ? "运行中" : "未运行");
            Console.WriteLine("自启：" + DaemonAutostart.Status());
            return 0;
        }
        var mutex = DaemonCore.AcquireSingleInstance();
        if (mutex == null) return 0; // 已有实例（看门狗重复拉起），静默退出
        new DaemonCore(paths, debug).Run(mutex);
        return 0;
    }
}
