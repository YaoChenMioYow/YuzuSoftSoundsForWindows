#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Foreground Trigger Sound Daemon
===============================
监听 Windows 前台窗口与 Win 键，在触发条件满足时播放指定 WAV。

- 打开 Windows“设置”(SystemSettings.exe) → 播放 roka_system.ogg（芦花的“系统设置”语音）
- 打开“记事本” → 播放 roka_text.ogg（芦花的“文本设置”语音）
- 单按 Win 键（不按组合键）→ 播放 roka_senren.ogg（芦花“标题画面”语音）

实现方式：纯 Python + ctypes 调 Win32 API（SetWinEventHook 监听
EVENT_SYSTEM_FOREGROUND；GetAsyncKeyState 轮询 Win 键），无需安装任何第三方包。

用法
----
    python settings_sound_daemon.pyw             # 后台常驻（无控制台窗口）
    python settings_sound_daemon.pyw --debug     # 前台运行并打印事件
    python settings_sound_daemon.pyw --install   # 写入 HKCU Run 实现开机自启
    python settings_sound_daemon.pyw --remove-autostart
    python settings_sound_daemon.pyw --stop      # 停止正在运行的守护进程
    python settings_sound_daemon.pyw --status
"""
from __future__ import annotations

import argparse
import ctypes
import ctypes.wintypes as wt
import json
import os
import sys
import threading
import time
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parent
WORKSPACE = BASE_DIR.parent
SCHEME_FILE = BASE_DIR / "scheme_map.json"
WAV_DIR = BASE_DIR / "wav_cache"
LOG_FILE = BASE_DIR / "daemon.log"
PID_FILE = BASE_DIR / "daemon.pid"
RUN_KEY = r"Software\Microsoft\Windows\CurrentVersion\Run"
RUN_NAME = "YuzuSoftRokaSoundDaemon"

EVENT_SYSTEM_FOREGROUND = 0x0003
EVENT_SYSTEM_MINIMIZESTART = 0x0016       # 窗口即将最小化（任何方式：标题栏 / 任务栏 / Win+Down / ShowWindow）
EVENT_SYSTEM_MINIMIZEEND = 0x0017         # 窗口从最小化恢复
GWL_EXSTYLE = -20
WS_EX_TOOLWINDOW = 0x00000080
WS_EX_APPWINDOW = 0x00040000
SHELL_WINDOW_CLASSES = {"Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "tooltips_class32",
                        "SysShadow", "Xaml_WindowedPopupClass", "Windows.UI.Core.CoreWindow", "MozillaDropShadowWindowClass"}
WINEVENT_OUTOFCONTEXT = 0x0000
WINEVENT_SKIPOWNPROCESS = 0x0002
PROCESS_QUERY_LIMITED_INFORMATION = 0x1000
VK_LWIN = 0x5B
VK_RWIN = 0x5C

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

WinEventProc = ctypes.WINFUNCTYPE(None, wt.HANDLE, wt.DWORD, wt.HWND, wt.LONG, wt.LONG, wt.DWORD, wt.DWORD)

user32.SetWinEventHook.restype = wt.HANDLE
user32.SetWinEventHook.argtypes = [wt.DWORD, wt.DWORD, wt.HMODULE, WinEventProc, wt.DWORD, wt.DWORD, wt.DWORD]
user32.UnhookWinEvent.restype = wt.BOOL
user32.UnhookWinEvent.argtypes = [wt.HANDLE]
user32.GetForegroundWindow.restype = wt.HWND
user32.GetWindowThreadProcessId.restype = wt.DWORD
user32.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
user32.GetAsyncKeyState.restype = ctypes.c_short
user32.GetAsyncKeyState.argtypes = [ctypes.c_int]
user32.GetMessageW.restype = wt.BOOL
user32.GetMessageW.argtypes = [ctypes.POINTER(wt.MSG), wt.HWND, wt.UINT, wt.UINT]
user32.TranslateMessage.restype = wt.BOOL
user32.TranslateMessage.argtypes = [ctypes.POINTER(wt.MSG)]
user32.DispatchMessageW.restype = wt.LPARAM
user32.DispatchMessageW.argtypes = [ctypes.POINTER(wt.MSG)]
user32.PostQuitMessage.restype = None
user32.PostQuitMessage.argtypes = [ctypes.c_int]

kernel32.OpenProcess.restype = wt.HANDLE
kernel32.OpenProcess.argtypes = [wt.DWORD, wt.BOOL, wt.DWORD]
kernel32.CloseHandle.restype = wt.BOOL
kernel32.CloseHandle.argtypes = [wt.HANDLE]
kernel32.QueryFullProcessImageNameW.restype = wt.BOOL
kernel32.QueryFullProcessImageNameW.argtypes = [wt.HANDLE, wt.DWORD, wt.LPWSTR, ctypes.POINTER(wt.DWORD)]
kernel32.GetCurrentProcess.restype = wt.HANDLE
kernel32.GetCurrentProcess.argtypes = []


def log(msg: str) -> None:
    line = f"[{time.strftime('%Y-%m-%d %H:%M:%S')}] {msg}"
    try:
        with LOG_FILE.open("a", encoding="utf-8") as f:
            f.write(line + "\n")
    except Exception:
        pass
    if "--debug" in sys.argv:
        try:
            print(line, flush=True)
        except Exception:
            pass


def process_name_from_hwnd(hwnd) -> str:
    pid = wt.DWORD(0)
    user32.GetWindowThreadProcessId(hwnd, ctypes.byref(pid))
    if pid.value == 0:
        return ""
    h = kernel32.OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, False, pid.value)
    if not h:
        return ""
    try:
        buf = ctypes.create_unicode_buffer(1024)
        size = wt.DWORD(1024)
        if kernel32.QueryFullProcessImageNameW(h, 0, buf, ctypes.byref(size)):
            return os.path.basename(buf.value)
    finally:
        kernel32.CloseHandle(h)
    return ""


EnumWindowsProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
user32.EnumWindows.restype = wt.BOOL
user32.EnumWindows.argtypes = [EnumWindowsProc, wt.LPARAM]
user32.IsWindowVisible.restype = wt.BOOL
user32.IsWindowVisible.argtypes = [wt.HWND]
user32.GetWindowTextW.restype = ctypes.c_int
user32.GetWindowTextW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]

EnumChildProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
user32.EnumChildWindows.restype = wt.BOOL
user32.EnumChildWindows.argtypes = [wt.HWND, EnumChildProc, wt.LPARAM]
user32.GetClassNameW.restype = ctypes.c_int
user32.GetClassNameW.argtypes = [wt.HWND, wt.LPWSTR, ctypes.c_int]


def window_processes(hwnd) -> list[str]:
    """返回窗口本身及其所有子窗口的进程名（小写）。

    Windows 11 的 UWP 应用（如“设置”SystemSettings.exe）其顶层窗口
    属于 ApplicationFrameHost.exe，真正的应用窗口是子窗口（类名含 CoreWindow）。
    所以必须同时检查子窗口，不能只看顶层窗口。
    """
    names = set()
    top = process_name_from_hwnd(hwnd)
    if top:
        names.add(top.lower())
    found = []

    def _cb(child, lparam):
        try:
            n = process_name_from_hwnd(child)
            if n:
                found.append(n.lower())
            # 只关心 CoreWindow 类的子窗口就足够了，但全部收集也没问题
        except Exception:
            pass
        return True

    cb = EnumChildProc(_cb)
    try:
        user32.EnumChildWindows(hwnd, cb, 0)
    except Exception:
        pass
    for n in found:
        names.add(n)
    return sorted(names)


def is_uwp_app(hwnd, exe: str) -> bool:
    """判断窗口是否属于指定 exe 的应用（兼容 UWP 的 ApplicationFrameHost 包装）。"""
    exe = exe.lower()
    procs = window_processes(hwnd)
    if exe in procs:
        return True
    if exe == "systemsettings.exe" and "systemsettings.exe" in procs:
        return True
    return False


def window_class(hwnd) -> str:
    b = ctypes.create_unicode_buffer(256)
    user32.GetClassNameW(hwnd, b, 256)
    return b.value


def key_to_reg_subkey(key: str) -> str:
    """'.Default/Open' -> 'AppEvents/Schemes/Apps/.Default/Open/.Current'（反斜杠分隔）"""
    app, ev = key.split('/', 1)
    return 'AppEvents\\Schemes\\Apps' + '\\' + app + '\\' + ev + '\\' + '.Current'


def is_user_window(hwnd) -> bool:
    """最小化 / 还原音只给“用户看得见的普通窗口”：非外壳窗口类、非纯工具窗口、有标题（或是任务栏窗口）。"""
    try:
        if not hwnd or not user32.IsWindow(hwnd):
            return False
        buf = ctypes.create_unicode_buffer(256)
        user32.GetClassNameW(hwnd, buf, 256)
        if buf.value in SHELL_WINDOW_CLASSES:
            return False
        ex = user32.GetWindowLongW(hwnd, GWL_EXSTYLE)
        if (ex & WS_EX_TOOLWINDOW) and not (ex & WS_EX_APPWINDOW):
            return False
        user32.GetWindowTextW(hwnd, buf, 256)
        if not buf.value.strip() and not (ex & WS_EX_APPWINDOW):
            return False
        return True
    except Exception:
        return False


class Player:
    """简单异步播放，防止重复触发与叠音。"""

    def __init__(self):
        self._lock = threading.Lock()
        self._last_play = {}

    def play(self, wav_path: Path, key: str, cooldown: float = 1.2) -> bool:
        import winsound
        if not wav_path.exists():
            log(f"WAV 不存在: {wav_path}")
            return False
        now = time.time()
        with self._lock:
            last = self._last_play.get(key, 0.0)
            if now - last < cooldown:
                return False
            self._last_play[key] = now

        def _run():
            try:
                winsound.PlaySound(str(wav_path), winsound.SND_FILENAME | winsound.SND_NODEFAULT)
            except Exception as ex:
                log(f"播放失败 {wav_path.name}: {ex}")

        threading.Thread(target=_run, daemon=True).start()
        return True


class ExitMerger:
    """程序退出音合并器：把多个退出信号合并为一次播放。

    三层过滤/合并：
    1. ignore 名单：常驻辅助进程（conhost/runtimebroker 等）的退出不算数
    2. require_gui：退出前从未拥有可见顶层窗口的进程不算"程序退出"
    3. 合并窗口：
       - per-app window：同一程序（exe 名）merge_window 秒内多次退出 → 一次
       - global window：任意程序 global_window 秒内相继退出 → 一次
    """

    def __init__(self, trigger: dict | None, player: Player):
        self.player = player
        self._per_app_last = {}      # exe -> 最后一次播放时间
        self._global_last = 0.0
        self._gui_pids = {}          # pid -> True/False（退出前窗口快照缓存）
        self._lock = threading.Lock()
        self.configure(trigger)

    def configure(self, trigger: dict | None) -> None:
        """（重新）读取触发器参数。方案热重载时调用，保持本对象与窗口快照缓存不变。"""
        self.trigger = trigger or {}
        self.merge_window = float(self.trigger.get("merge_window", 2.5))
        self.global_window = float(self.trigger.get("global_window", 1.5))
        self.require_gui = bool(self.trigger.get("require_gui", True))
        self.ignore = {n.lower() for n in self.trigger.get("ignore", [])}

    @staticmethod
    def had_visible_window(pid: int) -> bool:
        """进程当前是否拥有可见的顶层窗口（EnumWindows 按 pid 匹配）。

        注意：必须在进程还活着时调用；对刚退出的进程，改为调用
        report_exit 前先由 watcher 记录存活状态。
        """
        EnumWndProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
        found = []
        pid_target = [pid]

        def _cb(hwnd, lparam):
            wp = wt.DWORD(0)
            user32.GetWindowThreadProcessId(hwnd, ctypes.byref(wp))
            if wp.value == pid_target[0] and user32.IsWindowVisible(hwnd):
                buf = ctypes.create_unicode_buffer(128)
                user32.GetWindowTextW(hwnd, buf, 128)
                if buf.value.strip():  # 有标题的可见窗口才算 GUI 程序
                    found.append(hwnd)
            return True

        cb = EnumWndProc(_cb)
        try:
            user32.EnumWindows(cb, 0)
        except Exception:
            pass
        return bool(found)

    def remember_gui_state(self, pid: int, exe: str) -> None:
        """记录存活进程的窗口状态（进程死前调用，快照缓存）。"""
        try:
            self._gui_pids[pid] = (exe.lower(), self.had_visible_window(pid))
        except Exception:
            pass

    def report_exit(self, exe: str, pid: int, had_gui: bool | None = None) -> bool:
        """上报一次进程退出，返回是否（将）触发播放。"""
        exe = (exe or "").lower()
        if not exe or exe in self.ignore:
            return False
        if had_gui is None:
            # 优先用退出前的快照；没有快照才实时查（此时进程已死，必为 False，不可靠）
            snap = self._gui_pids.pop(pid, None)
            if snap is not None:
                had_gui = snap[1]
            else:
                had_gui = False if self.require_gui else True
        else:
            self._gui_pids.pop(pid, None)
        if self.require_gui and not had_gui:
            log(f"exit ignored (no GUI): {exe} pid={pid}")
            return False

        now = time.time()
        with self._lock:
            # 同名合并
            last_same = self._per_app_last.get(exe, 0.0)
            if now - last_same < self.merge_window:
                log(f"exit merged (same app): {exe} within {self.merge_window}s")
                return False
            # 全局合并
            if now - self._global_last < self.global_window:
                log(f"exit merged (global): {exe} within {self.global_window}s of another exit")
                # 记住该 app，避免后续重复信号再触发
                self._per_app_last[exe] = now
                return False
            self._per_app_last[exe] = now
            self._global_last = now
        return True


class ProcessExitWatcher:
    """WMI Win32_Process 进程销毁事件监听（后台线程）+ 存活进程 GUI 状态快照。"""

    def __init__(self, on_exit, merger=None):
        self.on_exit = on_exit
        self.merger = merger
        self._stop = threading.Event()

    def _snapshot_loop(self):
        """周期性记录"哪些 pid 拥有可见窗口"，供退出时判断（进程死后窗口已销毁）。"""
        import psutil
        while not self._stop.is_set():
            try:
                for p in psutil.process_iter(['name', 'pid']):
                    try:
                        if self.merger is not None:
                            self.merger.remember_gui_state(p.info['pid'], p.info['name'] or '')
                    except Exception:
                        pass
            except Exception:
                pass
            self._stop.wait(1.0)

    def stop(self):
        self._stop.set()

    def run(self):
        try:
            import pythoncom
            import wmi
        except ImportError:
            log("WMI 不可用（缺 pythoncom/wmi），program-exit 触发器停用")
            return
        pythoncom.CoInitialize()
        try:
            c = wmi.WMI()
            watcher = c.watch_for(notification_type="Deletion", wmi_class="Win32_Process", delay_secs=1)
            log("process-exit watcher started")
            if self.merger is not None:
                threading.Thread(target=self._snapshot_loop, daemon=True).start()
            while not self._stop.is_set():
                try:
                    p = watcher(1000)
                except Exception:
                    continue
                try:
                    self.on_exit(p.Name or "", int(p.ProcessId))
                except Exception as ex:
                    log(f"exit handler error: {ex}")
        except Exception as ex:
            log(f"process-exit watcher error: {ex}")
        finally:
            pythoncom.CoUninitialize()


class Daemon:
    def __init__(self):
        self.player = Player()
        self._hooks = []
        self._stop = threading.Event()
        self._last_settings_seen = False
        self.exit_merger = None
        # 前台状态机：只在“从非目标窗口进入目标窗口”的上升沿播放一次。
        # 由前台事件 hook（快速路径）和轮询线程（兜底）共同维护。
        self._fg_lock = threading.Lock()
        self._fg_kind = None
        # 方案热重载 / 随机角色
        self._scheme_lock = threading.Lock()
        self._scheme_mtime = 0.0
        self._rotate_gen = 0                 # 轮换线程代数：方案重载后旧线程自行退出
        self._load_scheme()
        # 回调对象必须被引用存活
        self._callback = WinEventProc(self._on_foreground)
        self._min_callback = WinEventProc(self._on_minimize_hook)
        # 最小化 / 还原音的合并状态：((触发器, hwnd) -> 上次播放时间)，全局按触发器分别合并
        self._min_lock = threading.Lock()
        self._min_last = {}
        self._min_global_last = {}
        # 前台窗口最大化状态 (hwnd, IsZoomed)，用于最大化 / 从最大化还原的边沿检测
        self._zoom_state = (None, None)

    # ---------------- 方案加载（支持热重载与随机角色） ----------------
    def _load_scheme(self) -> None:
        """读取 scheme_map.json（由 sound_manager.pyw 渲染），并在随机模式下启动注册表轮换线程。"""
        try:
            self.scheme = json.loads(SCHEME_FILE.read_text(encoding="utf-8"))
            self._scheme_mtime = SCHEME_FILE.stat().st_mtime
        except Exception as ex:
            log(f"读取方案失败，沿用旧方案: {ex}")
            return
        self._settings_trigger = self._find_trigger("settings")
        self._notepad_trigger = self._find_trigger("notepad")
        self._winkey_trigger = self._find_trigger("winkey")
        self._exit_trigger = self._find_trigger("program-exit")
        # 退出音合并器跨重载保持同一个对象（退出监听线程持有它的引用）：
        # 首次创建，之后只更新参数，保留窗口快照缓存与合并状态。
        if self._exit_trigger:
            if getattr(self, "exit_merger", None) is None:
                self.exit_merger = ExitMerger(self._exit_trigger, self.player)
            else:
                self.exit_merger.configure(self._exit_trigger)
        self.mode = self.scheme.get("mode", "fixed")
        self.characters = list(self.scheme.get("characters", []))
        # 随机池：只随机池内角色；池为空则回退到全部角色
        self.random_pool = [c for c in (self.scheme.get("random_pool") or []) if c in self.characters]
        self.rotate_interval = int(self.scheme.get("random_rotate_interval", 0) or 0)
        self._variant_events = [
            (key_to_reg_subkey(ev["key"]), ev.get("tag", ""))
            for ev in self.scheme.get("events", []) if ev.get("char_variant") and ev.get("tag")
        ]
        who = "随机角色" if self.mode == "random" else (self.scheme.get("character") or "?")
        pool_desc = f"{len(self.random_pool)}" if self.random_pool else f"all {len(self.characters)}"
        log(f"scheme loaded: mode={self.mode} character={who} rotate={self.rotate_interval}s "
            f"pool={pool_desc} variant_events={len(self._variant_events)}")
        custom = [t for t in self.scheme.get("triggers", []) if t.get("custom")]
        if custom:
            log("自定义触发器: " + ", ".join(
                f"{t.get('match')}→{t.get('tag') or '📁 ' + os.path.basename(t.get('source', ''))}"
                f"{'' if t.get('enabled', True) else '（停用）'}" for t in custom))
        self._start_rotation()

    def _reload_if_changed(self) -> None:
        try:
            m = SCHEME_FILE.stat().st_mtime
        except OSError:
            return
        if m != self._scheme_mtime:
            log("检测到 scheme_map.json 变化，热重载…")
            self._load_scheme()

    def _variant_wav(self, tag: str) -> Path | None:
        """随机模式：为指定标签随机挑一个角色，返回其 WAV（不存在则返回 None）。"""
        import random as _random
        chars = list(self.random_pool or self.characters)   # 池为空 → 全部角色
        _random.shuffle(chars)
        for c in chars:
            p = WAV_DIR / f"voice__{c}__{tag}.wav"
            if p.exists():
                return p
        return None

    def _start_rotation(self) -> None:
        """随机模式下：注册表事件由 Windows 自己播放、无法拦截每次播放，
        因此定期把各角色语音事件的注册表指向随机轮换，从而不同时刻听到不同角色。"""
        with self._scheme_lock:
            self._rotate_gen += 1
            gen = self._rotate_gen
        if self.mode != "random" or self.rotate_interval <= 0 or not self._variant_events:
            return
        threading.Thread(target=self._rotation_loop, args=(gen,), daemon=True).start()

    def _rotation_loop(self, gen: int) -> None:
        import random as _random
        import winreg
        while not self._stop.is_set():
            if self._stop.wait(self.rotate_interval):
                return
            with self._scheme_lock:
                if gen != self._rotate_gen:
                    return
            for subkey, tag in self._variant_events:
                p = self._variant_wav(tag)
                if p is None:
                    continue
                try:
                    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, subkey) as k:
                        winreg.SetValueEx(k, "", 0, winreg.REG_SZ, str(p))
                except OSError as ex:
                    log(f"轮换写注册表失败 {subkey}: {ex}")
            log(f"随机轮换：已重新随机 {len(self._variant_events)} 个角色语音事件的指向")

    def _find_trigger(self, tid: str):
        for t in self.scheme.get("triggers", []):
            if t.get("id") == tid:
                return t
        return None

    def _trigger_wav(self, tid: str) -> Path | None:
        t = self._find_trigger(tid)
        if t and t.get("char_variant") and self.mode == "random":
            return self._variant_wav(t.get("tag", ""))       # 每次播放真正随机
        if t and t.get("wav_name"):
            return WAV_DIR / t["wav_name"]
        return WAV_DIR / f"trigger__{tid}.wav"

    def _classify(self, hwnd) -> str | None:
        """判断前台窗口属于哪个“进程类”触发器，返回触发器 id 或 None。

        遍历方案里 type=process 的触发器（内置：打开设置 / 记事本；用户在管理器里添加的：
        打开任意程序）。UWP 应用（如 Windows 11 的“设置”）的顶层窗口属于 ApplicationFrameHost.exe，
        真正的应用内容是稍后才挂上的子窗口，所以只有 UWP 框架才枚举子窗口；
        普通程序只比对顶层窗口的进程名，开销很小。
        """
        top = process_name_from_hwnd(hwnd).lower()
        uwp_frame = top == "applicationframehost.exe"
        procs = None          # UWP 框架窗口：子窗口进程名，只在需要时枚举一次
        for t in self.scheme.get("triggers", []):
            if t.get("enabled") is False or t.get("type") != "process":
                continue
            m = (t.get("match") or "").lower()
            if not m:
                continue
            if m == top:
                return t.get("id")
            if uwp_frame:
                if procs is None:
                    procs = window_processes(hwnd)
                if m in procs:
                    return t.get("id")
        return None

    def _check_foreground(self, hwnd) -> None:
        kind = self._classify(hwnd)
        with self._fg_lock:
            prev = self._fg_kind
            self._fg_kind = kind
        if kind and kind != prev:
            t = self._find_trigger(kind) or {}
            label = t.get("title_zh", kind)
            wav = self._trigger_wav(kind)
            if wav is not None and self.player.play(wav, kind, cooldown=1.5):
                log(f"前台窗口进入 {label} → 播放 {wav.name}")

    def _on_foreground(self, hook, event, hwnd, id_object, id_child, thread, time_ms):
        try:
            self._check_foreground(hwnd)
        except Exception as ex:
            log(f"foreground hook error: {ex}")

    def _foreground_poll_loop(self):
        """轮询兜底：UWP 子窗口晚于前台事件挂上时，靠这里在后续轮询里捕获（上升沿触发）。"""
        interval = 0.15
        last_mtime_check = 0.0
        while not self._stop.is_set():
            try:
                fg = user32.GetForegroundWindow()
                self._check_foreground(fg)
                self._check_zoom(fg)
            except Exception:
                pass
            if time.time() - last_mtime_check > 2.0:
                last_mtime_check = time.time()
                try:
                    self._reload_if_changed()
                except Exception:
                    pass
            self._stop.wait(interval)

    def _winkey_loop(self):
        if not self._winkey_trigger:
            return
        was_down = False
        armed_at = 0.0
        while not self._stop.is_set():
            lw = user32.GetAsyncKeyState(VK_LWIN) & 0x8000
            rw = user32.GetAsyncKeyState(VK_RWIN) & 0x8000
            down = bool(lw or rw)
            now = time.time()
            if down and not was_down:
                armed_at = now
            if down:
                # 如果按住期间有其他键被按下（例如 Win+E），取消本次触发
                other = False
                for vk in range(0x30, 0x5B):  # 0-9, A-Z
                    if vk in (VK_LWIN, VK_RWIN):
                        continue
                    if user32.GetAsyncKeyState(vk) & 0x8000:
                        other = True
                        break
                if other:
                    armed_at = 0.0
            if was_down and not down:
                # 松开 Win：极短按不算，长按也不算（长按打开开始菜单后应立即响，这里用 0.15~2.5s）
                held = now - armed_at
                if armed_at and 0.02 <= held <= 2.5:
                    if self.player.play(self._trigger_wav("winkey"), "winkey", cooldown=0.8):
                        log("单按 Win 键 → 播放 roka_senren")
                armed_at = 0.0
            was_down = down
            time.sleep(0.015)

    # ---------------- 最小化 / 最大化 / 还原 ----------------
    # 注册表的 Minimize / Maximize / RestoreUp / RestoreDown 只在程序走 WM_SYSCOMMAND 路径时才发声
    # （Chrome 系会响，微信等自绘标题栏直接 ShowWindow 的不响），方案里已把它们静音，
    # 改由这里统一播放：最小化 / 从最小化恢复靠系统 WinEvent，最大化 / 取消最大化靠轮询前台窗口。
    def _on_minimize_hook(self, hook, event, hwnd, id_object, id_child, thread, time_ms):
        try:
            self._on_minimize_event(event, hwnd)
        except Exception as ex:
            log(f"minimize hook error: {ex}")

    def _on_minimize_event(self, event, hwnd) -> None:
        tid = "minimize" if event == EVENT_SYSTEM_MINIMIZESTART else "restore"
        trig = self._find_trigger(tid)
        if not trig or trig.get("enabled") is False or not is_user_window(hwnd):
            return
        proc = (process_name_from_hwnd(hwnd) or "").lower()
        if proc in {n.lower() for n in trig.get("ignore_processes", [])}:
            return
        win = float(trig.get("global_window", 0.8))
        now = time.time()
        with self._min_lock:
            # 同一窗口在窗口期内的重复信号、以及多个窗口相继动作（Win+D 显示桌面 / 还原全部）只播一次
            if now - self._min_last.get((tid, hwnd), 0.0) < win or now - self._min_global_last.get(tid, 0.0) < win:
                return
            self._min_last[(tid, hwnd)] = now
            self._min_global_last[tid] = now
            if len(self._min_last) > 256:
                self._min_last = {k: t for k, t in self._min_last.items() if now - t < 60}
        wav = self._trigger_wav(tid)
        if wav is not None and self.player.play(wav, tid, cooldown=0.4):
            log(f"窗口{'最小化' if tid == 'minimize' else '还原'} {proc or '?'} hwnd={hwnd} → 播放 {wav.name}")

    def _check_zoom(self, hwnd) -> None:
        """前台窗口从非最大化变为最大化（或反之）时播放。最小化的窗口 IsZoomed 可能为真，跳过。"""
        try:
            iconic = bool(hwnd and user32.IsIconic(hwnd))
            zoomed = None if (iconic or not hwnd) else bool(user32.IsZoomed(hwnd))
        except Exception:
            zoomed = None
        prev_hwnd, prev_zoom = self._zoom_state
        self._zoom_state = (hwnd, zoomed)
        if hwnd != prev_hwnd or zoomed is None or prev_zoom is None or zoomed == prev_zoom:
            return
        if not is_user_window(hwnd):
            return
        tid = "maximize" if zoomed else "restore"
        trig = self._find_trigger(tid)
        if not trig or trig.get("enabled") is False:
            return
        proc = process_name_from_hwnd(hwnd) or "?"
        wav = self._trigger_wav(tid)
        if wav is not None and self.player.play(wav, tid, cooldown=1.0):
            log(f"窗口{'最大化' if zoomed else '取消最大化'} {proc} hwnd={hwnd} → 播放 {wav.name}")

    def install_hooks(self):
        h = user32.SetWinEventHook(
            EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, None,
            self._callback, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
        )
        self._hooks.append(h)
        h = user32.SetWinEventHook(
            EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND, None,
            self._min_callback, 0, 0,
            WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS,
        )
        self._hooks.append(h)

    def run(self):
        # 单实例：检查已有守护进程
        if PID_FILE.exists():
            try:
                old = int(PID_FILE.read_text(encoding="utf-8").strip())
                r = subprocess.run(["tasklist", "/FI", f"PID eq {old}", "/NH"],
                                   capture_output=True)
                out = r.stdout.decode("mbcs", "replace")
                if str(old) in out:
                    log(f"已有守护进程 pid={old} 在运行，本实例退出")
                    return
            except Exception:
                pass
        PID_FILE.write_text(str(os.getpid()), encoding="utf-8")
        log(f"daemon started pid={os.getpid()}")
        self.install_hooks()
        if self._winkey_trigger:
            threading.Thread(target=self._winkey_loop, daemon=True).start()
        # 前台轮询兜底（UWP 子窗口晚挂上的情况）
        threading.Thread(target=self._foreground_poll_loop, daemon=True).start()
        if self.exit_merger and self._exit_trigger:
            self._exit_watcher = ProcessExitWatcher(self._on_process_exit, self.exit_merger)
            threading.Thread(target=self._exit_watcher.run, daemon=True).start()
        log(f"hook installed: {self._hooks}")
        msg = wt.MSG()
        try:
            while user32.GetMessageW(ctypes.byref(msg), None, 0, 0) > 0:
                user32.TranslateMessage(ctypes.byref(msg))
                user32.DispatchMessageW(ctypes.byref(msg))
        finally:
            for h in self._hooks:
                user32.UnhookWinEvent(h)
            try:
                PID_FILE.unlink()
            except Exception:
                pass
            log("daemon stopped")

    def _on_process_exit(self, exe: str, pid: int) -> None:
        """进程退出回调：经过合并器过滤后播放取消音。"""
        if not self.exit_merger:
            return
        if self.exit_merger.report_exit(exe, pid):
            wav = self._trigger_wav(self._exit_trigger["id"])
            if wav is not None and self.player.play(wav, "program-exit", cooldown=0.5):
                log(f"程序退出 {exe} (pid={pid}) → 播放合并后的退出音")


# ----------------------------------------------------------------------------
# 控制命令
# ----------------------------------------------------------------------------
def autostart_command(debug: bool = False) -> str:
    """构造自启命令。优先用 Python3148（装有 psutil/wmi/comtypes），否则用当前解释器。"""
    script = BASE_DIR / "settings_sound_daemon.pyw"
    candidates = [r"D:\Application\Python3148\pythonw.exe", Path(sys.executable).with_name("pythonw.exe")]
    exe = next((c for c in candidates if Path(c).exists()), sys.executable)
    cmd = f'"{exe}" "{script}"'
    if debug:
        cmd += " --debug"
    return cmd


def install_autostart():
    import winreg
    cmd = autostart_command()
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, RUN_KEY) as k:
        winreg.SetValueEx(k, RUN_NAME, 0, winreg.REG_SZ, cmd)
    print(f"[开机自启] 已写入 HKCU\\{RUN_KEY}\\{RUN_NAME}")
    print(f"    {cmd}")


def remove_autostart():
    import winreg
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, RUN_KEY, 0, winreg.KEY_SET_VALUE) as k:
            winreg.DeleteValue(k, RUN_NAME)
        print("[开机自启] 已移除")
    except FileNotFoundError:
        print("[开机自启] 未设置，无需移除")


def _run_quiet(cmd: list[str]) -> tuple[int, str]:
    import subprocess
    try:
        r = subprocess.run(cmd, capture_output=True, timeout=10)
        out = r.stdout.decode("mbcs", "replace") + r.stderr.decode("mbcs", "replace")
        return r.returncode, out
    except Exception as ex:
        return -1, str(ex)


def stop_running() -> bool:
    if not PID_FILE.exists():
        return False
    try:
        pid = int(PID_FILE.read_text(encoding="utf-8").strip())
    except Exception:
        return False
    rc, out = _run_quiet(["taskkill", "/PID", str(pid), "/F"])
    if out.strip():
        print(out.strip())
    try:
        PID_FILE.unlink()
    except Exception:
        pass
    return rc == 0


def is_running() -> bool:
    if not PID_FILE.exists():
        return False
    try:
        pid = int(PID_FILE.read_text(encoding="utf-8").strip())
    except Exception:
        return False
    rc, out = _run_quiet(["tasklist", "/FI", f"PID eq {pid}", "/NH"])
    return str(pid) in out


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Frontground Trigger Sound Daemon (Roka system voice)")
    ap.add_argument("--debug", action="store_true")
    ap.add_argument("--install", action="store_true")
    ap.add_argument("--remove-autostart", action="store_true")
    ap.add_argument("--stop", action="store_true")
    ap.add_argument("--status", action="store_true")
    args = ap.parse_args(argv)
    if args.install:
        install_autostart()
        return 0
    if args.remove_autostart:
        remove_autostart()
        return 0
    if args.stop:
        if not stop_running():
            print("没有正在运行的守护进程")
        return 0
    if args.status:
        print("运行中" if is_running() else "未运行")
        return 0
    Daemon().run()
    return 0


if __name__ == "__main__":
    sys.exit(main())
