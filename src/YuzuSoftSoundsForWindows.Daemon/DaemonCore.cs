using System.Runtime.InteropServices;
using System.Text;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Interop;
using YuzuSoftSoundsForWindows.Core.Logging;
using YuzuSoftSoundsForWindows.Core.Services;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Daemon;

/// <summary>
/// 后台守护程序（对应原 Python settings_sound_daemon.pyw）：
/// - 监听前台窗口进入“设置 / 记事本 / 自定义程序”→ 播放对应语音（UWP 子窗口兜底轮询）
/// - 开始菜单真正拉起（宿主 CoreWindow uncloak）→ 标题语音
/// - 开机登录（WTS 解锁 / 登录通知 + 桌面切换兜底，一次开机只播一次）→ 品牌开场语音
/// - 关机 / 注销（WM_ENDSESSION 同步播放）→ 告别语音
/// - 程序退出（进程监听 + 三层合并）→ 取消音
/// - 窗口最小化 / 还原（WinEvent）与最大化（前台 IsZoomed 边沿）→ 系统音
/// - 随机模式：触发音每次随机角色；注册表事件按 interval 轮换指向
/// </summary>
public sealed class DaemonCore
{
    private const string StartMenuClass = "Windows.UI.Core.CoreWindow";
    private static readonly HashSet<string> StartMenuHosts = new(StringComparer.OrdinalIgnoreCase)
        { "startmenuexperiencehost.exe", "shellexperiencehost.exe" };
    private static readonly string[] StartMenuTitles = { "开始", "Start" };
    private static readonly HashSet<string> ShellWindowClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "tooltips_class32",
        "SysShadow", "Xaml_WindowedPopupClass", "Windows.UI.Core.CoreWindow", "MozillaDropShadowWindowClass",
    };

    private readonly WorkspacePaths _paths;
    private readonly FileLog _log;
    private readonly ISoundSchemeService _schemes;
    private readonly object _schemeLock = new();
    private SchemeDocument _scheme = new();
    private DateTime _schemeWriteUtc = DateTime.MinValue;

    private TriggerItem? _settingsTrigger, _notepadTrigger, _startMenuTrigger, _logonTrigger, _logoffTrigger, _exitTrigger;
    private string _mode = "fixed";
    private List<string> _characters = new();
    private List<string> _randomPool = new();
    private int _rotateInterval;
    private List<(string Subkey, string Tag)> _variantEvents = new();

    private readonly Player _player;
    private readonly Dictionary<string, string> _triggerWav = new();
    private readonly Dictionary<string, TriggerItem> _triggersById = new();

    private const string StartMenuId = "startmenu";
    private const string LogonId = "logon";
    private const string LogoffId = "logoff";
    private const string ExitId = "program-exit";
    private const string MinimizeId = "minimize";
    private const string RestoreId = "restore";
    private const string MaximizeId = "maximize";

    private readonly object _fgLock = new();
    private string? _fgKind;
    private readonly object _fgStateLock = new();
    private readonly object _minLock = new();
    private readonly Dictionary<(string Tid, IntPtr Hwnd), double> _minLast = new();
    private readonly Dictionary<string, double> _minGlobalLast = new();
    private (IntPtr Hwnd, bool? Zoomed) _zoomState = (IntPtr.Zero, null);

    private readonly object _startLock = new();
    private IntPtr _startHwnd;
    private bool _startOpen;

    private readonly object _logonLock = new();
    private string? _lastDesktop;
    private IntPtr _sessionHwnd;
    private bool _wtsRegistered;

    private ProcessExitWatcher? _exitWatcher;
    private CancellationTokenSource? _stopCts;
    private Thread? _pollThread;
    private Thread? _rotationThread;
    private int _rotationGen;

    // 回调委托必须长期引用，否则 GC 后 WinEvent 触发即崩
    private readonly NativeMethods.WinEventDelegate _foregroundCb;
    private readonly NativeMethods.WinEventDelegate _minCb;
    private readonly NativeMethods.WinEventDelegate _startCb;
    private readonly NativeMethods.WndProcDelegate _wndProcCb;
    private readonly List<IntPtr> _hooks = new();

    private bool _debug;
    private readonly Action<string> _logAction;

    public DaemonCore(WorkspacePaths paths, bool debug = false)
    {
        _paths = paths;
        _debug = debug || Environment.GetEnvironmentVariable("YUZU_DAEMON_DEBUG") == "1";
        var logPath = _paths.DaemonLog;
        _log = new FileLog(logPath);
        _logAction = msg =>
        {
            _log.Write(msg);
            if (_debug) Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {msg}");
        };
        _schemes = new SoundSchemeService(_paths);
        _player = new Player(_logAction);
        _foregroundCb = OnForegroundHook;
        _minCb = OnMinimizeHook;
        _startCb = OnStartHook;
        _wndProcCb = WndProc;
        LoadScheme(initial: true);
    }

    // ------------------------------------------------------------------ 方案加载 / 热重载
    private void LoadScheme(bool initial)
    {
        try
        {
            if (!File.Exists(_paths.SchemePath))
            {
                if (initial) _logAction("方案文件不存在，沿用空方案: " + _paths.SchemePath);
                return;
            }
            var doc = JsonDefaults.Deserialize<SchemeDocument>(File.ReadAllText(_paths.SchemePath));
            if (doc == null) return;
            lock (_schemeLock)
            {
                _scheme = doc;
                _schemeWriteUtc = File.GetLastWriteTimeUtc(_paths.SchemePath);
                var triggers = doc.Triggers ?? new();
                _triggersById.Clear();
                _triggerWav.Clear();
                foreach (var t in triggers) _triggersById[t.Id] = t;
                _settingsTrigger = FindTrigger("settings");
                _notepadTrigger = FindTrigger("notepad");
                _startMenuTrigger = FindTrigger(StartMenuId);
                _logonTrigger = FindTrigger(LogonId);
                _logoffTrigger = FindTrigger(LogoffId);
                _exitTrigger = FindTrigger(ExitId);
                _mode = doc.ModeOrDefault;
                _characters = doc.Characters ?? CharacterCatalog.Ids.ToList();
                _randomPool = (doc.RandomPool ?? new()).Where(c => _characters.Contains(c)).ToList();
                _rotateInterval = doc.RandomRotateInterval ?? 0;
                _variantEvents = doc.Events
                    .Where(e => e.CharVariant == true && !string.IsNullOrEmpty(e.Tag) && e.Silent != true)
                    .Select(e => (AudioPaths.KeyToRegSubkey(e.Key), e.Tag!)).ToList();
            }
            if (_exitTrigger != null)
            {
                if (ExitMergerObj == null) ExitMergerObj = new ExitMerger(_logAction);
                ExitMergerObj.Configure(_exitTrigger);
            }
            var who = _mode == "random" ? "随机角色" : (_scheme.Character ?? "?");
            var poolDesc = _randomPool.Count > 0 ? _randomPool.Count.ToString() : $"all {_characters.Count}";
            _logAction($"scheme loaded: mode={_mode} character={who} rotate={_rotateInterval}s pool={poolDesc} variant_events={_variantEvents.Count}");
            var custom = _scheme.Triggers.Where(t => t.Custom == true).ToList();
            if (custom.Count > 0)
            {
                _logAction("自定义触发器: " + string.Join(", ", custom.Select(t =>
                    $"{t.Match}→{(string.IsNullOrEmpty(t.Tag) ? "📁 " + Path.GetFileName(t.Source ?? "") : t.Tag)}{(t.Enabled == false ? "（停用）" : "")}")));
            }
            StartRotation();
        }
        catch (Exception ex)
        {
            _logAction($"读取方案失败，沿用旧方案: {ex.Message}");
        }
    }

    public ExitMerger? ExitMergerObj { get; private set; }

    private void ReloadIfChanged()
    {
        try
        {
            var m = File.GetLastWriteTimeUtc(_paths.SchemePath);
            if (m != _schemeWriteUtc)
            {
                _logAction("检测到 scheme_map.json 变化，热重载…");
                LoadScheme(initial: false);
            }
        }
        catch
        {
            // ignore
        }
    }

    private TriggerItem? FindTrigger(string id)
    {
        lock (_schemeLock)
        {
            if (_triggersById.TryGetValue(id, out var t)) return t;
            return _scheme.Triggers.FirstOrDefault(t => t.Id == id);
        }
    }

    private bool IsEnabled(TriggerItem? t) => t != null && t.Enabled != false;

    private string? VariantWav(string tag)
    {
        var chars = (_randomPool.Count > 0 ? _randomPool : _characters).ToList();
        if (chars.Count == 0) return null;
        for (int i = chars.Count - 1; i > 0; i--)
        {
            var j = Random.Shared.Next(i + 1);
            (chars[i], chars[j]) = (chars[j], chars[i]);
        }
        foreach (var c in chars)
        {
            var p = Path.Combine(_paths.WavDir, AudioPaths.VoiceVariantWavName(c, tag));
            if (File.Exists(p)) return p;
        }
        return null;
    }

    private string? TriggerWav(string tid)
    {
        var t = FindTrigger(tid);
        if (t == null) return null;
        var tag = string.IsNullOrEmpty(t.Tag) ? "" : t.Tag!;
        if (_mode == "random" && t.CharVariant == true && !string.IsNullOrEmpty(tag))
            return VariantWav(tag);
        var name = !string.IsNullOrEmpty(t.WavName) ? t.WavName! : AudioPaths.TriggerWavName(tid, t);
        return Path.Combine(_paths.WavDir, name);
    }

    // ------------------------------------------------------------------ 随机轮换
    private void StartRotation()
    {
        int gen;
        lock (_schemeLock)
        {
            _rotationGen++;
            gen = _rotationGen;
        }
        if (_mode != "random" || _rotateInterval <= 0 || _variantEvents.Count == 0 || _stopCts == null) return;
        _rotationThread?.Interrupt();
        _rotationThread = new Thread(() => RotationLoop(gen, _stopCts.Token)) { IsBackground = true, Name = "rotation" };
        _rotationThread.Start();
    }

    private void RotationLoop(int gen, CancellationToken ct)
    {
        var last = Environment.TickCount64;
        while (!ct.IsCancellationRequested)
        {
            if (ct.WaitHandle.WaitOne(500)) return;
            lock (_schemeLock)
            {
                if (gen != _rotationGen || _mode != "random") return;
            }
            if (Environment.TickCount64 - last < _rotateInterval * 1000L) continue;
            last = Environment.TickCount64;
            var events = _variantEvents.ToList();
            foreach (var (subkey, tag) in events)
            {
                var p = VariantWav(tag);
                if (p == null) continue;
                try
                {
                    WriteRegValue(subkey, p);
                }
                catch (Exception ex)
                {
                    _logAction($"轮换写注册表失败 {subkey}: {ex.Message}");
                }
            }
            _logAction($"随机轮换：已重新随机 {events.Count} 个角色语音事件的指向");
        }
    }

    private static void WriteRegValue(string subkey, string value)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(subkey, writable: true);
        key.SetValue("", value, Microsoft.Win32.RegistryValueKind.String);
    }

    // ------------------------------------------------------------------ 前台窗口触发器
    private string? ClassifyWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        var top = (NativeMethods.ProcessNameFromHwnd(hwnd) ?? "").ToLowerInvariant();
        var uwpFrame = top == "applicationframehost.exe";
        List<string>? procs = null;
        List<TriggerItem> triggers;
        lock (_schemeLock) triggers = _scheme.Triggers.ToList();
        foreach (var t in triggers)
        {
            if (t.Enabled == false || t.Type != "process") continue;
            var m = (t.Match ?? "").ToLowerInvariant();
            if (string.IsNullOrEmpty(m)) continue;
            if (m == top) return t.Id;
            if (uwpFrame)
            {
                procs ??= WindowProcesses(hwnd);
                if (procs.Contains(m)) return t.Id;
            }
        }
        return null;
    }

    private static List<string> WindowProcesses(IntPtr hwnd)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var top = NativeMethods.ProcessNameFromHwnd(hwnd);
        if (!string.IsNullOrEmpty(top)) names.Add(top.ToLowerInvariant());
        NativeMethods.EnumChildWindows(hwnd, (child, _) =>
        {
            var n = NativeMethods.ProcessNameFromHwnd(child);
            if (!string.IsNullOrEmpty(n)) names.Add(n.ToLowerInvariant());
            return true;
        }, IntPtr.Zero);
        return names.ToList();
    }

    private void CheckForeground(IntPtr hwnd)
    {
        var kind = ClassifyWindow(hwnd);
        string? prev;
        lock (_fgLock)
        {
            prev = _fgKind;
            _fgKind = kind;
        }
        if (kind != null && kind != prev)
        {
            var t = FindTrigger(kind) ?? new TriggerItem();
            var label = string.IsNullOrEmpty(t.TitleZh) ? kind : t.TitleZh;
            var wav = TriggerWav(kind);
            if (wav != null && _player.Play(wav, kind, cooldown: 1.5))
                _logAction($"前台窗口进入 {label} → 播放 {Path.GetFileName(wav)}");
        }
    }

    private void OnForegroundHook(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            CheckForeground(hwnd);
        }
        catch (Exception ex)
        {
            _logAction($"foreground hook error: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ 开始菜单
    private void OnStartHook(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            if (idObject == 0 && idChild == 0 && IsStartMenuWindow(hwnd))
            {
                _startHwnd = hwnd;
                CheckStartMenu();
            }
        }
        catch (Exception ex)
        {
            _logAction($"start-menu hook error: {ex.Message}");
        }
    }

    private static bool IsStartMenuWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || NativeMethods.WindowClassName(hwnd) != StartMenuClass) return false;
        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid != 0 && !string.IsNullOrEmpty(CurrentProcessName(pid)) && StartMenuHosts.Contains(CurrentProcessName(pid));
    }

    private static string CurrentProcessName(uint pid)
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById((int)pid);
            var n = p.ProcessName.ToLowerInvariant();
            return n.EndsWith(".exe", StringComparison.Ordinal) ? n : n + ".exe";
        }
        catch
        {
            return "";
        }
    }

    private static IntPtr FindStartMenuWindow()
    {
        foreach (var title in StartMenuTitles)
        {
            var h = NativeMethods.FindWindowW(StartMenuClass, title);
            if (h != IntPtr.Zero) return h;
        }
        return IntPtr.Zero;
    }

    private void CheckStartMenu()
    {
        var hwnd = _startHwnd;
        if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd))
            hwnd = _startHwnd = FindStartMenuWindow();
        var isOpen = hwnd != IntPtr.Zero && NativeMethods.IsWindow(hwnd) && NativeMethods.IsWindowVisible(hwnd)
                     && NativeMethods.WindowCloaked(hwnd) == 0;
        bool prev;
        lock (_startLock)
        {
            prev = _startOpen;
            _startOpen = isOpen;
        }
        if (isOpen && !prev)
        {
            if (!IsEnabled(_startMenuTrigger)) return;
            var wav = TriggerWav(StartMenuId);
            if (wav != null && _player.Play(wav, StartMenuId, cooldown: 1.0))
                _logAction($"开始菜单打开 → 播放 {Path.GetFileName(wav)}");
        }
    }

    // ------------------------------------------------------------------ 登录 / 关机
    private bool PlayedThisBoot()
    {
        try
        {
            if (!File.Exists(_paths.LogonMarker)) return false;
            var boot = BootTime();
            return File.GetLastWriteTimeUtc(_paths.LogonMarker) >= boot.AddSeconds(-2);
        }
        catch
        {
            return false;
        }
    }

    private static DateTime BootTime() => DateTime.UtcNow - TimeSpan.FromMilliseconds(Environment.TickCount64);

    private void MarkLogonPlayed()
    {
        try
        {
            File.WriteAllText(_paths.LogonMarker, ((long)(DateTime.UtcNow - BootTime()).TotalSeconds).ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // ignore
        }
    }

    private void OnSessionChange(int wparam)
    {
        if (wparam == NativeMethods.WTS_SESSION_UNLOCK || wparam == NativeMethods.WTS_SESSION_LOGON)
        {
            var src = wparam == NativeMethods.WTS_SESSION_UNLOCK ? "WTS UNLOCK" : "WTS LOGON";
            _logAction("WTS " + (wparam == NativeMethods.WTS_SESSION_UNLOCK ? "UNLOCK" : "LOGON") + " 通知");
            PlayLogon(src);
        }
        else if (wparam == NativeMethods.WTS_SESSION_LOCK)
        {
            _logAction("会话锁定（锁屏）");
        }
    }

    private void CheckDesktopUnlock()
    {
        var name = NativeMethods.InputDesktopName();
        var prev = _lastDesktop;
        _lastDesktop = name;
        if (prev == "Winlogon" && name == "Default") PlayLogon("桌面切换 Winlogon→Default");
    }

    private void PlayLogon(string source)
    {
        if (!IsEnabled(_logonTrigger)) return;
        using var mutex = new Mutex(false, @"Local\YuzuSoftLogonChime");
        bool locked = false;
        try
        {
            try { locked = mutex.WaitOne(0); }
            catch (AbandonedMutexException) { locked = true; }
            if (!locked) return;   // 原生助手或另一个实例正在处理
            lock (_logonLock)
            {
                if (PlayedThisBoot()) return;
                MarkLogonPlayed();
            }
        }
        finally
        {
            if (locked) { try { mutex.ReleaseMutex(); } catch { } }
        }
        var wav = TriggerWav(LogonId);
        if (wav == null || !File.Exists(wav))
        {
            _logAction($"登录音 WAV 不存在: {wav}");
            return;
        }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < 20)
        {
            try
            {
                var ok = NativeMethods.PlaySound(wav, IntPtr.Zero, NativeMethods.SND_FILENAME | NativeMethods.SND_NODEFAULT | NativeMethods.SND_SYNC);
                if (ok)
                {
                    _logAction($"登录/解锁（{source}）→ 播放 {Path.GetFileName(wav)}（{sw.Elapsed.TotalSeconds:F2}s）");
                    return;
                }
            }
            catch
            {
                // 设备未就绪，重试
            }
            Thread.Sleep(150);
        }
        _logAction($"登录音：20s 内音频设备未就绪，放弃播放（{source}）");
    }

    private void OnSessionEnd()
    {
        if (!IsEnabled(_logoffTrigger)) return;
        var wav = TriggerWav(LogoffId);
        if (wav == null || !File.Exists(wav))
        {
            _logAction($"会话结束：WAV 不存在 {wav}");
            return;
        }
        _logAction($"会话结束（关机 / 注销）→ 同步播放 {Path.GetFileName(wav)}");
        try
        {
            NativeMethods.PlaySound(wav, IntPtr.Zero, NativeMethods.SND_FILENAME | NativeMethods.SND_NODEFAULT | NativeMethods.SND_SYNC);
        }
        catch (Exception ex)
        {
            _logAction($"关机音播放失败: {ex.Message}");
        }
    }

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wparam, IntPtr lparam)
    {
        try
        {
            if (msg == NativeMethods.WM_QUERYENDSESSION) return new IntPtr(1);
            if (msg == NativeMethods.WM_ENDSESSION)
            {
                if (wparam != IntPtr.Zero) OnSessionEnd();
                return IntPtr.Zero;
            }
            if (msg == NativeMethods.WM_WTSSESSION_CHANGE)
            {
                OnSessionChange((int)wparam.ToInt64());
                return IntPtr.Zero;
            }
        }
        catch (Exception ex)
        {
            _logAction($"session wndproc error: {ex.Message}");
        }
        return NativeMethods.DefWindowProcW(hwnd, msg, wparam, lparam);
    }

    // ------------------------------------------------------------------ 最小化 / 还原 / 最大化
    private void OnMinimizeHook(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        try
        {
            OnMinimizeEvent(eventType, hwnd);
        }
        catch (Exception ex)
        {
            _logAction($"minimize hook error: {ex.Message}");
        }
    }

    private bool IsUserWindow(IntPtr hwnd)
    {
        try
        {
            if (hwnd == IntPtr.Zero || !NativeMethods.IsWindow(hwnd)) return false;
            var cls = NativeMethods.WindowClassName(hwnd);
            if (ShellWindowClasses.Contains(cls)) return false;
            var ex = NativeMethods.GetWindowLongPtrW(hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
            if ((ex & NativeMethods.WS_EX_TOOLWINDOW) != 0 && (ex & NativeMethods.WS_EX_APPWINDOW) == 0) return false;
            if (NativeMethods.GetWindowTextLengthW(hwnd) <= 0 && (ex & NativeMethods.WS_EX_APPWINDOW) == 0) return false;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static double NowSec() => Environment.TickCount64 / 1000.0;

    public void OnMinimizeEvent(uint eventType, IntPtr hwnd)
    {
        var tid = eventType == NativeMethods.EVENT_SYSTEM_MINIMIZESTART ? MinimizeId : RestoreId;
        var trig = FindTrigger(tid);
        if (!IsEnabled(trig) || !IsUserWindow(hwnd)) return;
        var proc = (NativeMethods.ProcessNameFromHwnd(hwnd) ?? "").ToLowerInvariant();
        var ignore = new HashSet<string>((trig!.IgnoreProcesses ?? new List<string>()).Select(x => x.ToLowerInvariant()));
        if (ignore.Contains(proc)) return;
        var win = trig.GlobalWindow ?? 0.2;
        var same = trig.SameWindow ?? 0.25;
        var now = NowSec();
        lock (_minLock)
        {
            var key = (tid, hwnd);
            if ((_minLast.TryGetValue(key, out var lastSame) && now - lastSame < same) ||
                (_minGlobalLast.TryGetValue(tid, out var lastGlobal) && now - lastGlobal < win))
                return;
            _minLast[key] = now;
            _minGlobalLast[tid] = now;
            if (_minLast.Count > 256)
            {
                foreach (var k in _minLast.Where(kv => now - kv.Value >= 60).Select(kv => kv.Key).ToList())
                    _minLast.Remove(k);
            }
        }
        var wav = TriggerWav(tid);
        if (wav != null && _player.Play(wav, tid, cooldown: 0.15))
            _logAction($"窗口{(tid == MinimizeId ? "最小化" : "还原")} {proc} hwnd={hwnd} → 播放 {Path.GetFileName(wav)}");
    }

    public void CheckZoom(IntPtr hwnd)
    {
        try
        {
            bool? zoomed = null;
            if (hwnd != IntPtr.Zero && !NativeMethods.IsIconic(hwnd)) zoomed = NativeMethods.IsZoomed(hwnd);
            var prevHwnd = _zoomState.Hwnd;
            var prevZoom = _zoomState.Zoomed;
            _zoomState = (hwnd, zoomed);
            if (hwnd != prevHwnd || zoomed == null || prevZoom == null || zoomed == prevZoom) return;
            if (!IsUserWindow(hwnd)) return;
            var tid = zoomed.Value ? MaximizeId : RestoreId;
            var trig = FindTrigger(tid);
            if (!IsEnabled(trig)) return;
            var proc = NativeMethods.ProcessNameFromHwnd(hwnd);
            if (string.IsNullOrEmpty(proc)) proc = "?";
            var wav = TriggerWav(tid);
            if (wav != null && _player.Play(wav, tid, cooldown: 0.45))
                _logAction($"窗口{(zoomed.Value ? "最大化" : "取消最大化")} {proc} hwnd={hwnd} → 播放 {Path.GetFileName(wav)}");
        }
        catch
        {
            // ignore
        }
    }

    // ------------------------------------------------------------------ 轮询兜底
    private void PollLoop(CancellationToken ct)
    {
        double lastSchemeCheck = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var fg = NativeMethods.GetForegroundWindow();
                CheckForeground(fg);
                CheckZoom(fg);
                CheckStartMenu();
                CheckDesktopUnlock();
            }
            catch
            {
                // ignore
            }
            var now = NowSec();
            if (now - lastSchemeCheck > 2.0)
            {
                lastSchemeCheck = now;
                try { ReloadIfChanged(); } catch { }
            }
            ct.WaitHandle.WaitOne(150);
        }
    }

    // ------------------------------------------------------------------ 启动 / 停止
    private void InstallHooks()
    {
        _hooks.Add(NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_FOREGROUND, NativeMethods.EVENT_SYSTEM_FOREGROUND,
            IntPtr.Zero, _foregroundCb, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(NativeMethods.SetWinEventHook(NativeMethods.EVENT_SYSTEM_MINIMIZESTART, NativeMethods.EVENT_SYSTEM_MINIMIZEEND,
            IntPtr.Zero, _minCb, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS));
        _hooks.Add(NativeMethods.SetWinEventHook(NativeMethods.EVENT_OBJECT_CLOAKED, NativeMethods.EVENT_OBJECT_UNCLOAKED,
            IntPtr.Zero, _startCb, 0, 0, NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS));
    }

    private IntPtr CreateSessionWindow()
    {
        var hinst = NativeMethods.GetModuleHandleW(null);
        var wc = new NativeMethods.WNDCLASSEXW
        {
            cbSize = Marshal.SizeOf<NativeMethods.WNDCLASSEXW>(),
            lpfnWndProc = _wndProcCb,
            hInstance = hinst,
            lpszClassName = "YuzuSoftSoundDaemonSessionWndW",
        };
        var atom = NativeMethods.RegisterClassExW(ref wc);
        if (atom == 0)
        {
            var err = Marshal.GetLastWin32Error();
            if (err != 1410) // ERROR_CLASS_ALREADY_EXISTS
                throw new InvalidOperationException("RegisterClassExW 失败: " + err);
        }
        var hwnd = NativeMethods.CreateWindowExW(0, "YuzuSoftSoundDaemonSessionWndW", "YuzuSoftSoundDaemon",
            0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hinst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowExW 失败: " + Marshal.GetLastWin32Error());
        return hwnd;
    }

    public static Mutex? AcquireSingleInstance()
    {
        try
        {
            var mutex = new Mutex(false, @"Local\YuzuSoftSoundDaemon.SingleInstance");
            try
            {
                if (!mutex.WaitOne(0))
                {
                    mutex.Dispose();
                    return null;
                }
            }
            catch (AbandonedMutexException)
            {
                // 上一个进程崩溃释放了互斥量，归我们所有
            }
            return mutex;
        }
        catch
        {
            // 互斥量创建失败时照常运行
            return new Mutex(false, @"Local\YuzuSoftSoundDaemon.SingleInstance");
        }
    }

    public void Run(Mutex? instanceMutex)
    {
        _stopCts = new CancellationTokenSource();
        try
        {
            File.WriteAllText(_paths.DaemonPid, Environment.ProcessId.ToString(), new UTF8Encoding(false));
        }
        catch
        {
            // ignore
        }
        _logAction($"daemon started pid={Environment.ProcessId}");
        try
        {
            _sessionHwnd = CreateSessionWindow();
        }
        catch (Exception ex)
        {
            _logAction($"会话窗口创建失败（关机音将不可用）: {ex.Message}");
        }
        if (_sessionHwnd != IntPtr.Zero)
        {
            _wtsRegistered = NativeMethods.WTSRegisterSessionNotification(_sessionHwnd, NativeMethods.NOTIFY_FOR_THIS_SESSION);
            _logAction(_wtsRegistered ? "WTS 会话通知已注册（解锁 → 登录音）" : "WTSRegisterSessionNotification 失败");
        }
        InstallHooks();
        _lastDesktop = NativeMethods.InputDesktopName();

        _pollThread = new Thread(() => PollLoop(_stopCts.Token)) { IsBackground = true, Name = "foreground-poll" };
        _pollThread.Start();
        StartRotation();
        if (_exitTrigger != null)
        {
            ExitMergerObj ??= new ExitMerger(_logAction);
            _exitWatcher = new ProcessExitWatcher(OnProcessExit, ExitMergerObj, _logAction, _stopCts.Token);
            var t = new Thread(_exitWatcher.Run) { IsBackground = true, Name = "process-exit" };
            t.Start();
        }
        _logAction($"hook installed: {_hooks.Count}");
        try
        {
            DaemonPipeServer.Start(_logAction, BuildStatusJson, _stopCts.Token);
            _logAction("命名管道监听已启动：" + DaemonPipeServer.PipeName);
        }
        catch (Exception ex) { _logAction("命名管道启动失败: " + ex.Message); }

        var msg = new NativeMethods.MSG();
        while (NativeMethods.GetMessageW(out msg, IntPtr.Zero, 0, 0) > 0)
        {
            NativeMethods.TranslateMessage(ref msg);
            NativeMethods.DispatchMessageW(ref msg);
        }

        try { _stopCts.Cancel(); } catch { }
        foreach (var h in _hooks)
        {
            if (h != IntPtr.Zero) NativeMethods.UnhookWinEvent(h);
        }
        if (_sessionHwnd != IntPtr.Zero && _wtsRegistered)
        {
            try { NativeMethods.WTSUnRegisterSessionNotification(_sessionHwnd); } catch { }
        }
        try { File.Delete(_paths.DaemonPid); } catch { }
        _logAction("daemon stopped");
        try { instanceMutex?.ReleaseMutex(); } catch { }
        instanceMutex?.Dispose();
    }

    private string BuildStatusJson()
    {
        string mode, ch;
        int interval;
        lock (_schemeLock)
        {
            mode = _mode;
            ch = _scheme.Character ?? "";
            interval = _rotateInterval;
        }
        return "{\"ok\":true,\"pid\":" + Environment.ProcessId
               + ",\"mode\":\"" + mode + "\",\"character\":\"" + ch + "\",\"rotate_interval\":" + interval + "}";
    }

    private void OnProcessExit(string exe, int pid)
    {
        var merger = ExitMergerObj;
        if (merger == null || !IsEnabled(_exitTrigger)) return;
        bool? hadGui = null;
        if (_exitWatcher != null) hadGui = _exitWatcher.HadGui(pid);
        if (merger.ReportExit(exe, pid, hadGui))
        {
            var wav = TriggerWav(ExitId);
            if (wav != null && _player.Play(wav, ExitId, cooldown: 0.5))
                _logAction($"程序退出 {exe} (pid={pid}) → 播放合并后的退出音");
        }
    }

    public void RequestStop()
    {
        try { _stopCts?.Cancel(); } catch { }
        if (_sessionHwnd != IntPtr.Zero) NativeMethods.PostQuitMessage(0);
    }
}
