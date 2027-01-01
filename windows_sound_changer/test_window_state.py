# -*- coding: utf-8 -*-
"""最小化 / 最大化 / 还原音自测：用自己的测试窗口驱动守护程序的处理逻辑（不抢焦点，用假播放器不发声）"""
import ctypes, importlib.util, sys, time
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))
spec = importlib.util.spec_from_file_location("dm", BASE / "settings_sound_daemon.pyw")
dm = importlib.util.module_from_spec(spec); spec.loader.exec_module(dm)
user32 = dm.user32

fails = []
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  [{info}]" if info else ""))
    if not cond: fails.append(name)


class FakePlayer:
    def __init__(self): self.plays = []
    def play(self, wav, key, cooldown=1.2):
        self.plays.append((key, wav.name, round(time.time() - t0, 2))); return True


import tkinter as tk
root = tk.Tk(); root.title("wsc window-state test"); root.geometry("240x120+40+40")
root.update()
hwnd = user32.GetParent(root.winfo_id())
t0 = time.time()
try:
    d = dm.Daemon()
    d.player = FakePlayer()
    # is_user_window：自己的窗口算；任务栏 / 桌面不算；无标题的纯工具窗口不算
    check("is_user_window(自己的窗口)", dm.is_user_window(hwnd))
    tray = user32.FindWindowW("Shell_TrayWnd", None)
    check("is_user_window(任务栏)=False", not dm.is_user_window(tray), tray)
    tool = tk.Toplevel(root); tool.overrideredirect(True); tool.title(""); tool.geometry("60x40+40+260"); tool.update()
    th = user32.GetParent(tool.winfo_id())
    user32.SetWindowLongW(th, dm.GWL_EXSTYLE, user32.GetWindowLongW(th, dm.GWL_EXSTYLE) | dm.WS_EX_TOOLWINDOW)
    check("is_user_window(无标题工具窗口)=False", not dm.is_user_window(th), dm.window_class(th))

    # 最小化：ShowWindow 路径（微信式）→ 守护程序收到 WinEvent 并播放
    user32.ShowWindow(hwnd, 6); root.update(); time.sleep(0.05)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hwnd)
    user32.ShowWindow(hwnd, 9); root.update(); time.sleep(0.05)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZEEND, hwnd)
    check("ShowWindow 路径：最小化 + 还原 各播一次", [p[0] for p in d.player.plays] == ["minimize", "restore"], d.player.plays)
    check("播的是模板里对应的 WAV", {p[1] for p in d.player.plays} == {"trigger__minimize.wav", "trigger__restore.wav"})

    # 合并：窗口期内同一窗口 / 不同窗口的信号只播一次
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hwnd)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hwnd)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, th)        # 工具窗口：先被过滤
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, 0x1234)    # 无效句柄
    check("合并：窗口期内重复信号不重播", len(d.player.plays) == 2)
    trig = d._find_trigger("minimize")
    trig["global_window"] = 0.0
    trig["same_window"] = 0.0          # 同窗口防抖也关掉，只测“窗口期过后可再播”
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hwnd)
    check("窗口期过后可再播", len(d.player.plays) == 3)
    trig["enabled"] = False
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hwnd)
    check("触发器停用后不播", len(d.player.plays) == 3)
    trig["enabled"] = True; trig["global_window"] = 0.2; trig["same_window"] = 0.25

    # 最大化 / 取消最大化：前台窗口 IsZoomed 边沿
    d.player.plays.clear()
    d._check_zoom(hwnd)                                   # 建立初始状态 (hwnd, False)
    user32.ShowWindow(hwnd, 3); root.update()             # SW_MAXIMIZE
    check("测试窗口已最大化", bool(user32.IsZoomed(hwnd)))
    d._check_zoom(hwnd)                                   # False → True
    user32.ShowWindow(hwnd, 9); root.update()             # 还原
    d._check_zoom(hwnd)                                   # True → False
    check("最大化 + 取消最大化 各播一次", [p[0] for p in d.player.plays] == ["maximize", "restore"], d.player.plays)
    d.player.plays.clear()
    d._check_zoom(hwnd); d._check_zoom(hwnd)              # 无变化
    check("状态不变时不重播", d.player.plays == [])
    user32.ShowWindow(hwnd, 6); root.update(); d._check_zoom(hwnd)   # 最小化 → zoomed=None
    user32.ShowWindow(hwnd, 9); root.update(); d._check_zoom(hwnd)   # 恢复 → 不应误报最大化
    check("最小化再恢复不会误报最大化/还原（还原由 MINIMIZEEND 负责）", d.player.plays == [], d.player.plays)
    # 切换到别的窗口不触发
    d._check_zoom(hwnd); d._check_zoom(tool.winfo_id()); d._check_zoom(tool.winfo_id())
    check("前台切到别的窗口不触发", d.player.plays == [], d.player.plays)
    # 守护程序的两个 hook 都装上了
    check("WinEvent 常量", dm.EVENT_SYSTEM_MINIMIZESTART == 0x16 and dm.EVENT_SYSTEM_MINIMIZEEND == 0x17)
finally:
    try: tool.destroy()
    except Exception: pass
    root.destroy()
print("\nRESULT:", "PASS" if not fails else f"FAIL {fails}")
sys.exit(1 if fails else 0)
