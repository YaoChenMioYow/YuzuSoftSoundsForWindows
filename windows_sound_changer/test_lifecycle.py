# -*- coding: utf-8 -*-
"""守护程序生命周期自测：开始菜单触发器、关机音（WM_ENDSESSION 同步播放）、登录音、单实例、计划任务启停。
默认不弹任何窗口；加 --start-menu 会真实打开/关闭一次开始菜单（约 1.5 秒）来验证开始菜单检测。"""
import ctypes, importlib.util, subprocess, sys, time, winsound
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))
spec = importlib.util.spec_from_file_location("dm", BASE / "settings_sound_daemon.pyw")
dm = importlib.util.module_from_spec(spec); spec.loader.exec_module(dm)
_real_log = dm.log
dm.log = lambda msg: None            # 测试实例不写 daemon.log，日志里只留真实守护程序的记录
spec2 = importlib.util.spec_from_file_location("sm", BASE / "sound_manager.pyw")
sm = importlib.util.module_from_spec(spec2); spec2.loader.exec_module(sm)
user32 = dm.user32
WM_SYSCOMMAND, SC_TASKLIST = 0x0112, 0xF130
user32.SendMessageW.restype = dm.LRESULT
user32.SendMessageW.argtypes = [dm.wt.HWND, dm.wt.UINT, dm.wt.WPARAM, dm.wt.LPARAM]

fails = []
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  [{info}]" if info else ""))
    if not cond: fails.append(name)


class FakePlayer:
    def __init__(self): self.plays = []
    def play(self, wav, key, cooldown=1.2):
        self.plays.append(key); return True


d = dm.Daemon()
d.player = FakePlayer()

# 1) 开始菜单窗口识别（不打开菜单）
h = dm.find_start_menu_window()
check("FindWindow 能找到开始菜单宿主窗口（或宿主尚未启动）", h is None or dm.window_class(h) == dm.START_MENU_CLASS, h)
if h:
    pid = dm.wt.DWORD(); user32.GetWindowThreadProcessId(h, ctypes.byref(pid))
    check("宿主进程识别为 StartMenuExperienceHost", dm.is_start_menu_window(h), dm.process_name_by_pid(pid.value))
check("搜索框窗口不算开始菜单", not dm.is_start_menu_window(user32.FindWindowW(dm.START_MENU_CLASS, "搜索")))
if "--start-menu" in sys.argv:
    tray = user32.FindWindowW("Shell_TrayWnd", None)
    n0 = len((BASE / "daemon.log").read_text(encoding="utf-8", errors="replace").splitlines())
    d._check_start_menu()
    closed_before = d._start_open
    user32.PostMessageW(tray, WM_SYSCOMMAND, SC_TASKLIST, 0)
    time.sleep(0.8)
    d._check_start_menu(); d._check_start_menu()
    opened = d._start_open and d.player.plays == ["startmenu"]
    user32.PostMessageW(tray, WM_SYSCOMMAND, SC_TASKLIST, 0)
    time.sleep(0.6)
    d._check_start_menu()
    check("开始菜单打开 → 播放一次；停留不重复；关闭后再查不播", opened and not d._start_open and d.player.plays == ["startmenu"],
          (closed_before, d.player.plays))
    time.sleep(0.5)
    new = (BASE / "daemon.log").read_text(encoding="utf-8", errors="replace").splitlines()[n0:]
    hits = [line for line in new if "开始菜单打开" in line]
    check("真实守护程序恰好播放一次（WinEvent 捕获 uncloak）", len(hits) == 1, hits)
    d.player.plays.clear()

# 2) 关机音：隐藏窗口 + WM_ENDSESSION 同步播放（这里替换 PlaySound，不出声）
calls = []
orig_ps = winsound.PlaySound
winsound.PlaySound = lambda path, flags: calls.append((Path(path).name, flags))
try:
    hwnd = dm.create_session_window(d._wndproc)
    check("隐藏会话窗口创建且不可见", hwnd and not user32.IsWindowVisible(hwnd))
    check("WM_QUERYENDSESSION → 同意结束", user32.SendMessageW(hwnd, dm.WM_QUERYENDSESSION, 0, 0) == 1)
    user32.SendMessageW(hwnd, dm.WM_ENDSESSION, 1, 0)
    expect = d._trigger_wav("logoff")
    check("WM_ENDSESSION(end=1) → 同步播放关机音", calls and calls[0][0] == expect.name and not (calls[0][1] & winsound.SND_ASYNC), (calls, expect.name))
    user32.SendMessageW(hwnd, dm.WM_ENDSESSION, 0, 0)
    check("WM_ENDSESSION(end=0，关机取消) → 不播", len(calls) == 1)
    user32.DestroyWindow(hwnd)
finally:
    winsound.PlaySound = orig_ps

# 3) 登录音：WTS 会话解锁/登录通知 → 立即播放一次；一次开机只播一次；不依赖 explorer 创建时间
logon_calls = []
orig_ps2 = winsound.PlaySound
winsound.PlaySound = lambda path, flags: logon_calls.append((Path(path).name, flags))
dm.LOGON_MARKER.unlink(missing_ok=True)
orig_claim = dm.logon_played_this_boot
try:
    check("会话通知常量正确", dm.WM_WTSSESSION_CHANGE == 0x2B1 and dm.WTS_SESSION_UNLOCK == 8 and dm.WTS_SESSION_LOGON == 0x20)
    # 未登录时先收到 LOCK 不播
    d._on_session_change(dm.WTS_SESSION_LOCK)
    check("锁屏通知不播登录音", len(logon_calls) == 0)
    # 输完 PIN：UNLOCK → 立即播
    t0 = time.time(); d._on_session_change(dm.WTS_SESSION_UNLOCK); el = time.time() - t0
    check("WTS_SESSION_UNLOCK → 立即播放一次登录音", [c[0] for c in logon_calls] == ["voice__murasame__yuzu.wav"] and el < 1.5, (logon_calls, round(el, 2)))
    check("播放后写登录标记（本次开机）", dm.LOGON_MARKER.read_text(encoding="utf-8").strip() == dm.boot_id())
    # 再次 UNLOCK（Win+L 解锁）/ LOGON → 不重复
    d._on_session_change(dm.WTS_SESSION_UNLOCK); d._on_session_change(dm.WTS_SESSION_LOGON)
    check("同一次开机再次解锁/登录不重复播", len(logon_calls) == 1, logon_calls)
    # 桌面切换兜底：marker 清掉后，Winlogon→Default 边沿触发
    dm.LOGON_MARKER.unlink(missing_ok=True); logon_calls.clear()
    d._last_desktop = "Winlogon"
    orig_desk = dm.input_desktop_name
    dm.input_desktop_name = lambda: "Default"
    d._check_desktop_unlock()
    check("桌面切换 Winlogon→Default 兜底触发登录音", [c[0] for c in logon_calls] == ["voice__murasame__yuzu.wav"], logon_calls)
    # 已播过后再切换不重复
    logon_calls.clear(); d._last_desktop = "Winlogon"; d._check_desktop_unlock()
    check("已播过后桌面切换不再播", len(logon_calls) == 0)
    # Default 持续不变不触发
    dm.LOGON_MARKER.unlink(missing_ok=True); logon_calls.clear()
    d._last_desktop = "Default"; d._check_desktop_unlock(); d._check_desktop_unlock()
    check("桌面名不变不触发", len(logon_calls) == 0)
    dm.input_desktop_name = orig_desk
    # 触发器停用不播
    trig = d._find_trigger("logon"); trig["enabled"] = False
    dm.LOGON_MARKER.unlink(missing_ok=True); logon_calls.clear()
    d._on_session_change(dm.WTS_SESSION_UNLOCK)
    check("logon 触发器停用 → 不播", len(logon_calls) == 0)
    trig["enabled"] = True
    # 真实桌面名：当前已解锁，应为 Default（验证 OpenInputDesktop 可用）
    dm.LOGON_MARKER.unlink(missing_ok=True)
    print("input_desktop_name now:", orig_desk())
    check("input_desktop_name 当前为 Default（已解锁）", orig_desk() == "Default", orig_desk())
finally:
    winsound.PlaySound = orig_ps2
    dm.LOGON_MARKER.unlink(missing_ok=True)

# 4) 单实例：第二个守护进程应立即退出
if dm.is_running():
    pid_before = int(dm.PID_FILE.read_text(encoding="utf-8").strip())
    exe, args = dm.autostart_command_parts()
    p = subprocess.Popen([exe, str(BASE / "settings_sound_daemon.pyw")], cwd=str(BASE))
    try:
        p.wait(timeout=8); exited = p.returncode
    except subprocess.TimeoutExpired:
        exited = None
    check("第二个实例立即退出（命名互斥量）", exited == 0 and dm.is_running() and int(dm.PID_FILE.read_text(encoding="utf-8").strip()) == pid_before, exited)
else:
    print("SKIP 单实例测试（守护程序未运行）")

# 5) 计划任务：停止 → 任务暂停；启动 → 任务启用并运行
if dm.task_installed():
    sm.stop_daemon(); time.sleep(0.3)
    check("停止守护程序后：未运行 且 计划任务已暂停", not dm.is_running() and not dm.task_enabled(), dm.autostart_status())
    ok = sm.start_daemon()
    check("启动守护程序（经计划任务）→ 运行中 且 任务启用", ok and dm.is_running() and dm.task_enabled(), dm.autostart_status())
    check("管理器状态栏包含自启方式", "计划任务" in sm.status_text(), sm.status_text())
else:
    print("SKIP 计划任务测试（未安装）")

print("\nRESULT:", "PASS" if not fails else f"FAIL {fails}")
sys.exit(1 if fails else 0)
