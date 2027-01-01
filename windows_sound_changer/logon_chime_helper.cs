// YuzuLogonChime.exe —— 登录音快速助手（原生 .NET，毫秒级启动）
//
// 背景：计划任务在登录界面阶段触发，但 pythonw 守护程序在登录高压下冷启动要 ~8 秒，
// 用户输完 PIN 的 WTS 解锁通知到达时它还没注册，于是漏掉登录音。
// 本程序由计划任务直接启动：
//   1) 立即在后台拉起 pythonw 守护程序（其余功能照旧由它负责）；
//   2) 自己注册 WTS 会话通知（WTS_SESSION_UNLOCK / WTS_SESSION_LOGON）+ 输入桌面切换兜底，
//      在解锁/登录的瞬间用 winmm PlaySound 播放登录音（重试到默认音频设备就绪），写标记后退出。
// 与守护程序共用命名互斥量 Local\YuzuSoftLogonChime 和 daemon.logon_marker（mtime >= 开机时间 = 本次开机已播）。
//
// 配置：同目录 logon_chime.ini（UTF-8，每行一条）：
//   第 1 行 = pythonw.exe 路径
//   第 2 行 = settings_sound_daemon.pyw 路径
//   第 3 行起 = 候选登录音 WAV 路径（随机模式会有多条，随机挑一条）
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class YuzuLogonChime
{
    const int WM_DESTROY = 0x0002;
    const int WM_TIMER = 0x0113;
    const int WM_WTSSESSION_CHANGE = 0x02B1;
    const int WTS_SESSION_UNLOCK = 0x8;
    const int WTS_SESSION_LOGON = 0x20;
    const int WTS_SESSION_LOCK = 0x7;
    const uint SND_FILENAME = 0x00020000;
    const uint SND_NODEFAULT = 0x0002;
    const uint SND_SYNC = 0x0000;
    const int DESKTOP_READOBJECTS = 0x0001;
    const int UOI_NAME = 2;

    delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEX
    {
        public int cbSize;
        public uint style;
        public WndProc lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")]
    static extern int GetMessage(out MSG msg, IntPtr hWnd, uint filterMin, uint filterMax);
    [DllImport("user32.dll")]
    static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")]
    static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")]
    static extern UIntPtr SetTimer(IntPtr hWnd, UIntPtr id, uint elapse, IntPtr timerProc);
    [DllImport("user32.dll")]
    static extern bool KillTimer(IntPtr hWnd, UIntPtr id);
    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")]
    static extern bool CloseDesktop(IntPtr hDesktop);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetUserObjectInformation(IntPtr hObj, int index, StringBuilder info, int len, out int needed);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")]
    static extern ulong GetTickCount64();
    [DllImport("wtsapi32.dll", SetLastError = true)]
    static extern bool WTSRegisterSessionNotification(IntPtr hWnd, int flags);
    [DllImport("wtsapi32.dll")]
    static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern bool PlaySound(string sound, IntPtr hMod, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateMutex(IntPtr attrs, bool initialOwner, string name);
    [DllImport("kernel32.dll")]
    static extern uint WaitForSingleObject(IntPtr hHandle, uint ms);
    [DllImport("kernel32.dll")]
    static extern bool ReleaseMutex(IntPtr hMutex);
    [DllImport("kernel32.dll")]
    static extern bool CloseHandle(IntPtr h);

    [StructLayout(LayoutKind.Sequential)]
    struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX, ptY;
    }

    static string BaseDir;
    static string MarkerPath;
    static string LogPath;
    static readonly List<string> Wavs = new List<string>();
    static bool done = false;
    static string lastDesktop = null;
    static DateTime startUtc;
    static WndProc procRef;                 // 防止 GC 回收委托
    static IntPtr hwnd = IntPtr.Zero;

    static void Log(string msg)
    {
        try
        {
            File.AppendAllText(LogPath, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + msg + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    static DateTime BootTimeUtc()
    {
        return DateTime.UtcNow - TimeSpan.FromMilliseconds(GetTickCount64());
    }

    static bool PlayedThisBoot()
    {
        try
        {
            if (!File.Exists(MarkerPath)) return false;
            // 标记文件写入时间 >= 本次开机时间（留 2 秒时钟容差）→ 本次开机已播过
            return File.GetLastWriteTimeUtc(MarkerPath) >= BootTimeUtc().AddSeconds(-2);
        }
        catch { return false; }
    }

    static void WriteMarker()
    {
        try
        {
            File.WriteAllText(MarkerPath, "played " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n", new UTF8Encoding(false));
        }
        catch { }
    }

    static string InputDesktopName()
    {
        IntPtr h = OpenInputDesktop(0, false, DESKTOP_READOBJECTS);
        if (h == IntPtr.Zero) return "";
        try
        {
            var sb = new StringBuilder(256);
            int needed;
            if (GetUserObjectInformation(h, UOI_NAME, sb, sb.Capacity * 2, out needed)) return sb.ToString();
            return "";
        }
        finally { CloseDesktop(h); }
    }

    static void LaunchDaemon(string pythonw, string script)
    {
        try
        {
            if (string.IsNullOrEmpty(pythonw) || string.IsNullOrEmpty(script) || !File.Exists(pythonw) || !File.Exists(script)) return;
            var psi = new ProcessStartInfo(pythonw, "\"" + script + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = BaseDir,
            };
            Process.Start(psi);
        }
        catch (Exception ex) { Log("launch daemon failed: " + ex.Message); }
    }

    static void Trigger(string source)
    {
        if (done) return;
        done = true;
        IntPtr m = CreateMutex(IntPtr.Zero, false, "Local\\YuzuSoftLogonChime");
        bool locked = false;
        if (m != IntPtr.Zero)
        {
            uint r = WaitForSingleObject(m, 0);
            locked = (r == 0 || r == 0x80);          // WAIT_OBJECT_0 / WAIT_ABANDONED
        }
        try
        {
            if (PlayedThisBoot()) return;
            WriteMarker();                            // 持有互斥量期间占位，与守护程序互斥
        }
        catch
        {
            if (locked && m != IntPtr.Zero) ReleaseMutex(m);
            if (m != IntPtr.Zero) CloseHandle(m);
            return;
        }
        if (locked && m != IntPtr.Zero) ReleaseMutex(m);
        if (m != IntPtr.Zero) CloseHandle(m);
        string wav = null;
        if (Wavs.Count > 0)
        {
            // 随机模式：候选里随机挑一条存在的
            int n = Wavs.Count;
            int start = new Random().Next(n);
            for (int i = 0; i < n; i++)
            {
                string c = Wavs[(start + i) % n];
                if (File.Exists(c)) { wav = c; break; }
            }
        }
        if (wav == null) { Log("no wav available (" + source + ")"); Exit(); return; }
        var sw = Stopwatch.StartNew();
        bool ok = false;
        while (sw.ElapsedMilliseconds < 20000)
        {
            // 同步播放：音频设备未就绪时返回 false 或抛异常，稍后重试；返回 true 表示已播完
            try
            {
                if (PlaySound(wav, IntPtr.Zero, SND_FILENAME | SND_NODEFAULT | SND_SYNC))
                {
                    ok = true;
                    break;
                }
                Thread.Sleep(150);
            }
            catch (Exception)
            {
                Thread.Sleep(150);
            }
        }
        Log("登录/解锁（" + source + "）→ 播放 " + Path.GetFileName(wav) + "（" + sw.ElapsedMilliseconds + "ms，助手启动后 " + (long)(DateTime.UtcNow - startUtc).TotalMilliseconds + "ms）" + (ok ? "" : " [未确认]"));
        Exit();
    }

    static void Exit()
    {
        if (hwnd != IntPtr.Zero)
        {
            try { WTSUnRegisterSessionNotification(hwnd); } catch { }
            try { KillTimer(hwnd, (UIntPtr)1); } catch { }
        }
        Environment.Exit(0);
    }

    static IntPtr WndProcImpl(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_WTSSESSION_CHANGE:
                int ev = (int)wParam;
                if (ev == WTS_SESSION_UNLOCK || ev == WTS_SESSION_LOGON)
                {
                    Log("WTS " + (ev == WTS_SESSION_UNLOCK ? "UNLOCK" : "LOGON") + " 通知");
                    Trigger("WTS " + (ev == WTS_SESSION_UNLOCK ? "UNLOCK" : "LOGON"));
                }
                else if (ev == WTS_SESSION_LOCK)
                {
                    // 锁屏：保持等待（解锁时再播）
                }
                return IntPtr.Zero;
            case WM_TIMER:
                {
                    string cur = InputDesktopName();
                    if (lastDesktop == "Winlogon" && cur == "Default") Trigger("桌面切换 Winlogon→Default");
                    lastDesktop = cur;
                    // 超时：10 分钟还没等到解锁（例如看门狗重启、或用户长时间停在登录界面后助手被外部结束）就退出
                    if ((DateTime.UtcNow - startUtc).TotalSeconds > 3600) Exit();
                    return IntPtr.Zero;
                }
            case 0x0001:   // WM_CREATE
                return IntPtr.Zero;
            default:
                return DefWindowProc(hWnd, msg, wParam, lParam);
        }
    }

    static int Main(string[] args)
    {
        BaseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
        MarkerPath = Path.Combine(BaseDir, "daemon.logon_marker");
        LogPath = Path.Combine(BaseDir, "chime_helper.log");
        startUtc = DateTime.UtcNow;
        try
        {
            string cfg = Path.Combine(BaseDir, "logon_chime.ini");
            string pythonw = "", script = "";
            if (File.Exists(cfg))
            {
                string[] lines = File.ReadAllLines(cfg, Encoding.UTF8);
                if (lines.Length > 0) pythonw = lines[0].Trim();
                if (lines.Length > 1) script = lines[1].Trim();
                for (int i = 2; i < lines.Length; i++)
                {
                    string w = lines[i].Trim();
                    if (w.Length > 0) Wavs.Add(w);
                }
            }
            LaunchDaemon(pythonw, script);
        }
        catch (Exception ex) { Log("init error: " + ex.Message); }

        if (Wavs.Count == 0) return 0;             // 没有配置登录音：只负责拉起守护程序
        if (PlayedThisBoot()) return 0;            // 本次开机已经播过（例如看门狗重启助手）
        // 只有“开机后很短时间内启动”的助手才可能是登录触发的（任务登录触发器 × 看门狗每 5 分钟拉起的助手）；
        // 看门狗重启的助手（开机已 >120s）只负责拉起守护程序，不能等解锁，否则 Win+L 解锁会误播。
        if (GetTickCount64() > 120000UL)
        {
            return 0;
        }

        try
        {
            procRef = new WndProc(WndProcImpl);
            var wc = new WNDCLASSEX();
            wc.cbSize = Marshal.SizeOf(typeof(WNDCLASSEX));
            wc.lpfnWndProc = procRef;
            wc.hInstance = GetModuleHandle(null);
            wc.lpszClassName = "YuzuLogonChimeWnd";
            RegisterClassEx(ref wc);
            hwnd = CreateWindowEx(0, "YuzuLogonChimeWnd", "YuzuLogonChime", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero) { Log("CreateWindowEx failed: " + Marshal.GetLastWin32Error()); return 1; }
            bool reg = WTSRegisterSessionNotification(hwnd, 0);
            if (!reg) Log("WTSRegisterSessionNotification failed: " + Marshal.GetLastWin32Error());
            lastDesktop = InputDesktopName();
            SetTimer(hwnd, (UIntPtr)1, 100, IntPtr.Zero);
            MSG msg;
            while (GetMessage(out msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
        }
        catch (Exception ex) { Log("run error: " + ex.Message); }
        return 0;
    }

}
