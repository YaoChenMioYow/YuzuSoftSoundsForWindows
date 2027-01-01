# -*- coding: utf-8 -*-
"""最小化 / 还原合并时间自测：同批量瞬时事件合并一次，人为逐次操作每次都要响。
用假播放器（不发声），移动自己的 Tk 测试窗口，不抢别人焦点。"""
import ctypes, importlib.util, sys, time, tkinter as tk
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))
spec = importlib.util.spec_from_file_location("dm", BASE / "settings_sound_daemon.pyw")
dm = importlib.util.module_from_spec(spec); spec.loader.exec_module(dm)
user32 = dm.user32
WM_SYSCOMMAND, SC_MINIMIZE = 0x0112, 0xF020

fails = []
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  [{info}]" if info else ""))
    if not cond: fails.append(name)

t0 = time.time()
class FakePlayer:
    def __init__(self): self.plays = []
    def play(self, wav, key, cooldown=1.2):
        self.plays.append((round(time.time() - t0, 2), key)); return True

d = dm.Daemon(); d.player = FakePlayer()
root = tk.Tk(); root.title("wsc merge test")
wins = []
for i in range(3):
    w = tk.Toplevel(root); w.title(f"merge {i}"); w.geometry(f"220x100+{80+i*40}+{80+i*30}"); w.update(); wins.append(w)
hw = [user32.GetParent(w.winfo_id()) for w in wins]

try:
    # 1) Win+D 式批次：3 个窗口几乎同一瞬间最小化 → 只响一次
    d.player.plays.clear(); t0 = time.time()
    for h in hw:
        d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, h)
    check("批量连续最小化（同批量动作）只响一次", [k for _, k in d.player.plays] == ["minimize"], d.player.plays)
    for h in hw:
        user32.ShowWindow(h, 9)
    root.update()

    # 2) 人为逐次操作：间隔 0.3s（人手节奏）每次都要响
    time.sleep(0.4); d.player.plays.clear(); time.sleep(0.3)
    for h in hw[:2]:
        d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, h)
        time.sleep(0.32)
    check("间隔 0.32s 的两次最小化都响", [k for _, k in d.player.plays] == ["minimize", "minimize"], d.player.plays)
    for h in hw:
        user32.ShowWindow(h, 9)
    root.update()

    # 3) 间隔 0.24s 的两次最小化（快速的两次手动操作）——超过 0.2s 全局窗口，两次都响
    time.sleep(0.4); d.player.plays.clear(); time.sleep(0.3)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[0]); time.sleep(0.24)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[1])
    check("间隔 0.24s 的两次最小化都响（0.2s 全局窗口已缩短）", [k for _, k in d.player.plays] == ["minimize", "minimize"], d.player.plays)
    # 3b) 间隔 0.12s 的两次最小化——仍在 0.2s 批次窗口内，合并为一次（模拟 Win+D 的子批次）
    time.sleep(0.4); d.player.plays.clear(); time.sleep(0.3)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[0]); time.sleep(0.12)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[1])
    check("间隔 0.12s 属于同一批量动作 → 合并一次", [k for _, k in d.player.plays] == ["minimize"], d.player.plays)
    for h in hw:
        user32.ShowWindow(h, 9)
    root.update()

    # 4) 同一窗口 0.1s 内重复信号（防抖 same_window=0.25s）→ 只响一次
    time.sleep(0.4); d.player.plays.clear(); time.sleep(0.3)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[0])
    time.sleep(0.1)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[0])
    check("同一窗口 0.1s 内重复信号被防抖", [k for _, k in d.player.plays] == ["minimize"], d.player.plays)
    # 同一窗口 0.3s 后再来一次 → 再响
    time.sleep(0.05); d.player.plays.clear(); time.sleep(0.3)
    d._on_minimize_event(dm.EVENT_SYSTEM_MINIMIZESTART, hw[0])
    check("同一窗口 0.35s 后再操作会再响", [k for _, k in d.player.plays] == ["minimize"], d.player.plays)
    for h in hw:
        user32.ShowWindow(h, 9)
    root.update()

    # 5) 模板/方案参数：minimize、restore 的 global_window=0.2、same_window=0.25
    for tid in ("minimize", "restore"):
        tr = d._find_trigger(tid) or {}
        check(f"方案 triggers.{tid} 合并窗口已缩短",
              float(tr.get("global_window", 999)) <= 0.2 and float(tr.get("same_window", 999)) <= 0.25,
              {k: tr.get(k) for k in ("global_window", "same_window")})

    # 6) 真实 WinEvent：hook 装在主线程（Tk 的消息循环负责派发 OUTOFCONTEXT 回调）
    time.sleep(0.35)                         # 等前一组的合并窗口过期
    d._min_last.clear(); d._min_global_last.clear()
    # dm.WinEventProc 的签名是 ctypes WINFUNCTYPE，但 dm 模块里 d._min_callback 是 WinEventProc 实例；
    # SetWinEventHook 的 argtypes 在 dm 模块里已声明，直接传即可
    # 注意：不能带 WINEVENT_SKIPOWNPROCESS —— 测试窗口和 hook 在同一进程，带了这个标志就收不到自己的事件；
    # 生产环境中目标窗口都属于别的进程，所以守护程序带它没问题。
    # 回调对象必须持有引用，否则被 GC 后 hook 触发即崩溃（守护程序里是 self._min_callback）。
    _cb = dm.WinEventProc(d._on_minimize_hook)
    hook = user32.SetWinEventHook(dm.EVENT_SYSTEM_MINIMIZESTART, dm.EVENT_SYSTEM_MINIMIZEEND, None,
                                  _cb, 0, 0, dm.WINEVENT_OUTOFCONTEXT)
    try:
        def pump(sec):
            t1 = time.time() + sec
            while time.time() < t1:
                root.update(); time.sleep(0.005)
        d.player.plays.clear()
        for h in hw:
            user32.ShowWindow(h, 6)
        pump(0.5)
        check("真实 ShowWindow 批量最小化：hook 收到多次事件也只播一次", [k for _, k in d.player.plays] == ["minimize"], d.player.plays)
        for h in hw:
            user32.ShowWindow(h, 9)
        pump(0.5); d.player.plays.clear()
        for h in hw[:2]:
            user32.ShowWindow(h, 6); pump(0.32)
        pump(0.3)
        check("真实 ShowWindow 间隔 0.32s 两次：两次都响", [k for _, k in d.player.plays] == ["minimize", "minimize"], d.player.plays)
    finally:
        user32.UnhookWinEvent(hook)
finally:
    for w in wins:
        try: w.destroy()
        except Exception: pass
    try: root.destroy()
    except Exception: pass

print("\nRESULT:", "PASS" if not fails else f"FAIL {fails}")
sys.exit(1 if fails else 0)
