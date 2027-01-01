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

# 3) 登录音：登录后不久启动 → 立即播放（同步 winsound），同一次登录只播一次；--chime 与守护程序互斥
marker, started = dm.shell_info()
check("shell_info 返回本会话 explorer 信息", bool(marker) and started is not None and time.time() - started > dm.LOGON_WINDOW, (marker, int(time.time() - started) if started else None))
orig_si = dm.shell_info
dm.shell_info = lambda: ("test-marker", time.time() - 5)
logon_calls = []
orig_ps2 = winsound.PlaySound
winsound.PlaySound = lambda path, flags: logon_calls.append((Path(path).name, flags))
dm.LOGON_MARKER.unlink(missing_ok=True)
orig_finish = dm.finish_logon_play
def fake_finish(m): dm.LOGON_MARKER.write_text(m, encoding="utf-8")
dm.finish_logon_play = fake_finish
try:
    t0 = time.time()
    d._logon_loop()
    elapsed = time.time() - t0
    check("登录后不久启动 → 立即播放一次登录音（无固定等待）", [c[0] for c in logon_calls] == ["voice__murasame__yuzu.wav"] and elapsed < 1.5, (logon_calls, round(elapsed, 2)))
    check("播放后写入登录标记", dm.LOGON_MARKER.read_text(encoding="utf-8") == "test-marker")
    d._logon_loop()
    check("同一次登录再跑不重复播", len(logon_calls) == 1)
    # --chime 快速通道：已播过 → 不播
    logon_calls.clear()
    dm.play_logon_chime_fast()
    check("--chime 在已播过后不再播（marker 互斥）", len(logon_calls) == 0)
    # --chime 先播：守护程序随后不应再播
    dm.LOGON_MARKER.unlink(missing_ok=True)
    dm.play_logon_chime_fast()
    check("--chime 快速通道播放登录音并写标记", [c[0] for c in logon_calls] == ["voice__murasame__yuzu.wav"] and dm.LOGON_MARKER.read_text(encoding="utf-8") == "test-marker", logon_calls)
    logon_calls.clear(); d._logon_loop()
    check("--chime 已播 → 守护程序不再播", len(logon_calls) == 0)
    # pending 残留：另一个进程正在播 → 不抢
    dm.LOGON_MARKER.write_text("test-marker:pending", encoding="utf-8")
    d._logon_loop()
    check("标记为 pending（另一进程正在播）→ 不重复播", len(logon_calls) == 0)
    # 陈旧的 pending（>30s）→ 允许接管
    import os as _os
    old = time.time() - 60
    _os.utime(dm.LOGON_MARKER, (old, old))
    d._logon_loop()
    check("陈旧 pending（>30s）→ 接管并播放", len(logon_calls) == 1 and dm.LOGON_MARKER.read_text(encoding="utf-8") == "test-marker", logon_calls)
    dm.shell_info = lambda: ("other", time.time() - 1000)
    logon_calls.clear(); dm.LOGON_MARKER.unlink(missing_ok=True); d._logon_loop()
    check("不是刚登录（手动重启守护程序）→ 不播登录音", not logon_calls)
    dm.play_logon_chime_fast()
    check("不是刚登录时 --chime 也不播", not logon_calls)
finally:
    dm.shell_info = orig_si
    dm.finish_logon_play = orig_finish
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
