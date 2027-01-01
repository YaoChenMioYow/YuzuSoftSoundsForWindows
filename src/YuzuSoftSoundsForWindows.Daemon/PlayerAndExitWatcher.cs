using System.Diagnostics;
using System.Text;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Interop;
using YuzuSoftSoundsForWindows.Core.Logging;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Daemon;

/// <summary>播放器：异步 PlaySound + 冷却防叠音（对应原 Python Player）。</summary>
public sealed class Player
{
    private readonly Action<string> _log;
    private readonly object _lock = new();
    private readonly Dictionary<string, double> _lastPlay = new();

    public Player(Action<string> log) => _log = log;

    private double Now() => Environment.TickCount64 / 1000.0;

    public bool Play(string wavPath, string key, double cooldown = 1.2)
    {
        if (!File.Exists(wavPath))
        {
            _log($"WAV 不存在: {wavPath}");
            return false;
        }
        var now = Now();
        lock (_lock)
        {
            if (_lastPlay.TryGetValue(key, out var last) && now - last < cooldown) return false;
            _lastPlay[key] = now;
        }
        _ = Task.Run(() =>
        {
            try
            {
                NativeMethods.PlaySound(wavPath, IntPtr.Zero, NativeMethods.SND_FILENAME | NativeMethods.SND_NODEFAULT | NativeMethods.SND_SYNC);
            }
            catch (Exception ex)
            {
                _log($"播放失败 {Path.GetFileName(wavPath)}: {ex.Message}");
            }
        });
        return true;
    }
}

/// <summary>程序退出音合并器（三层：ignore 名单 / 是否有可见窗口 / 同名+全局时间窗），对应原 Python ExitMerger。</summary>
public sealed class ExitMerger
{
    private readonly Action<string> _log;
    private TriggerItem _trigger = new();
    private double _mergeWindow = 2.5;
    private double _globalWindow = 1.5;
    private bool _requireGui = true;
    private HashSet<string> _ignore = new();
    private readonly Dictionary<string, double> _perAppLast = new();
    private double _globalLast = 0;
    private readonly Dictionary<int, (string Exe, bool HadGui)> _guiPids = new();
    private readonly object _lock = new();

    public ExitMerger(Action<string> log) => _log = log;

    private static double Now() => Environment.TickCount64 / 1000.0;

    public void Configure(TriggerItem? trigger)
    {
        _trigger = trigger ?? new TriggerItem();
        _mergeWindow = _trigger.MergeWindow ?? 2.5;
        _globalWindow = _trigger.GlobalWindow ?? 1.5;
        _requireGui = _trigger.RequireGui ?? true;
        _ignore = new HashSet<string>((_trigger.Ignore ?? new List<string>()).Select(x => x.ToLowerInvariant()));
    }

    /// <summary>记录存活进程的窗口状态（退出前快照）。</summary>
    public void RememberGuiState(int pid, string exe, bool hasVisibleWindow)
    {
        lock (_lock) _guiPids[pid] = (exe.ToLowerInvariant(), hasVisibleWindow);
    }

    public bool ReportExit(string exe, int pid, bool? hadGui = null)
    {
        exe = (exe ?? "").ToLowerInvariant();
        if (string.IsNullOrEmpty(exe) || exe == "?" || _ignore.Contains(exe)) return false;
        if (hadGui == null)
        {
            hadGui = false;
            lock (_lock)
            {
                if (_guiPids.TryGetValue(pid, out var snap)) hadGui = snap.HadGui;
            }
            if (!_requireGui) hadGui = true;
        }
        lock (_lock) _guiPids.Remove(pid);
        if (_requireGui && hadGui == false)
        {
            _log($"exit ignored (no GUI): {exe} pid={pid}");
            return false;
        }

        var now = Now();
        lock (_lock)
        {
            var lastSame = _perAppLast.TryGetValue(exe, out var v) ? v : 0;
            if (now - lastSame < _mergeWindow)
            {
                _log($"exit merged (same app): {exe} within {_mergeWindow}s");
                return false;
            }
            if (now - _globalLast < _globalWindow)
            {
                _log($"exit merged (global): {exe} within {_globalWindow}s of another exit");
                _perAppLast[exe] = now;
                return false;
            }
            _perAppLast[exe] = now;
            _globalLast = now;
        }
        return true;
    }
}

/// <summary>进程退出监听：轮询进程表检测消失的 PID，配合 GUI 状态快照实现 program-exit 触发器。</summary>
public sealed class ProcessExitWatcher
{
    private readonly Action<string, int> _onExit;
    private readonly ExitMerger? _merger;
    private readonly Action<string> _log;
    private readonly CancellationToken _ct;
    private readonly Dictionary<int, string> _known = new();
    private readonly object _guiLock = new();
    private Dictionary<int, bool> _guiSnapshot = new();

    public ProcessExitWatcher(Action<string, int> onExit, ExitMerger? merger, Action<string> log, CancellationToken ct)
    {
        _onExit = onExit;
        _merger = merger;
        _log = log;
        _ct = ct;
    }

    public void Run()
    {
        var guiThread = new Thread(GuiSnapshotLoop) { IsBackground = true, Name = "gui-snapshot" };
        guiThread.Start();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                var name = SafeName(p);
                if (name != null) _known[p.Id] = name;
                p.Dispose();
            }
            _log("process-exit watcher started");
            while (!_ct.IsCancellationRequested)
            {
                try
                {
                    var current = new Dictionary<int, string>();
                    foreach (var p in Process.GetProcesses())
                    {
                        var name = SafeName(p);
                        if (name != null) current[p.Id] = name;
                        p.Dispose();
                    }
                    foreach (var (pid, exe) in _known)
                    {
                        if (current.ContainsKey(pid)) continue;
                        // 排除自己（守护程序退出不算）
                        if (pid == Environment.ProcessId) continue;
                        try
                        {
                            _onExit(exe, pid);
                        }
                        catch (Exception ex)
                        {
                            _log($"exit handler error: {ex.Message}");
                        }
                    }
                    _known.Clear();
                    foreach (var kv in current) _known[kv.Key] = kv.Value;
                }
                catch (Exception ex)
                {
                    _log($"exit watcher error: {ex.Message}");
                }
                _ct.WaitHandle.WaitOne(300);
            }
        }
        catch (Exception ex)
        {
            _log($"process-exit watcher error: {ex.Message}");
        }
    }

    private static string? SafeName(Process p)
    {
        try
        {
            var name = p.ProcessName;
            if (string.IsNullOrEmpty(name)) return null;
            name = name.ToLowerInvariant();
            if (!name.EndsWith(".exe", StringComparison.Ordinal)) name += ".exe";
            return name;
        }
        catch
        {
            return null;
        }
    }

    private void GuiSnapshotLoop()
    {
        while (!_ct.IsCancellationRequested)
        {
            try
            {
                var gui = new Dictionary<int, bool>();
                NativeMethods.EnumWindows((hwnd, _) =>
                {
                    try
                    {
                        if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                        if (NativeMethods.GetWindowTextLengthW(hwnd) <= 0) return true;
                        NativeMethods.GetWindowThreadProcessId(hwnd, out uint pid);
                        if (pid != 0) gui[(int)pid] = true;
                    }
                    catch
                    {
                        // ignore
                    }
                    return true;
                }, IntPtr.Zero);

                _guiSnapshot = gui;
                if (_merger != null)
                {
                    // 把快照同步进合并器：已消失的 pid 保留此前记录，新 pid 更新最新窗口状态
                    foreach (var (pid, _) in gui)
                    {
                        // exe 名称从 _known 取（可能未取到，仅用于日志）
                        var exe = _known.TryGetValue(pid, out var n) ? n : "";
                        _merger.RememberGuiState(pid, exe, true);
                    }
                }
            }
            catch (Exception ex)
            {
                _log($"gui snapshot error: {ex.Message}");
            }
            _ct.WaitHandle.WaitOne(900);
        }
    }

    public bool? HadGui(int pid)
    {
        lock (_guiLock)
        {
            return _guiSnapshot.TryGetValue(pid, out var v) ? v : null;
        }
    }
}
