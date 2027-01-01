#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""test_poll.py — 不抢用户前台焦点，模拟前台切换来验证“上升沿 + 轮询”状态机"""
import ctypes, ctypes.wintypes as wt, importlib.util, subprocess, sys, threading, time
from pathlib import Path

spec = importlib.util.spec_from_file_location("dm", Path(__file__).resolve().parent / "settings_sound_daemon.pyw")
dm = importlib.util.module_from_spec(spec); spec.loader.exec_module(dm)

# 1) 打开设置（会在用户当前前台窗口后面），找到它的框架窗口 hwnd
subprocess.Popen(['cmd', '/c', 'start', 'ms-settings:'])
time.sleep(4)

EnumProc = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
found = []
def _cb(h, l):
    if dm.window_class(h) == "ApplicationFrameWindow":
        b = ctypes.create_unicode_buffer(128)
        dm.user32.GetWindowTextW(h, b, 128)
        if b.value.strip() == "设置":
            found.append(h)
    return True
cb = EnumProc(_cb)
dm.user32.EnumWindows(cb, 0)
if not found:
    print("RESULT: FAIL — 没找到设置框架窗口"); sys.exit(1)
settings_hwnd = found[0]
# “其它窗口”必须是一个非设置的窗口：前台窗口有时就是刚打开的设置本身，
# 这时用测试自己创建的 Tk 窗口（进程 python.exe，_classify 返回 None），不再依赖外部环境。
other_hwnd = dm.user32.GetForegroundWindow()
if dm.Daemon()._classify(other_hwnd) == "settings" or other_hwnd == settings_hwnd:
    import tkinter as tk
    _r = tk.Tk(); _r.withdraw()
    _o = tk.Toplevel(_r); _o.title("wsc other window"); _o.geometry("200x80+40+40"); _o.update()
    other_hwnd = dm.user32.GetParent(_o.winfo_id())
    _keep = (_r, _o)
print("settings frame hwnd:", settings_hwnd, "| other hwnd:", other_hwnd)

# 2) 真实句柄识别测试
d = dm.Daemon()
print("classify(settings_hwnd) =", d._classify(settings_hwnd))
print("classify(other_hwnd)    =", d._classify(other_hwnd))

# 3) 用假播放器 + 模拟前台序列跑轮询循环
plays = []
class FakePlayer:
    def play(self, wav, key, cooldown=1.2):
        plays.append((time.strftime('%H:%M:%S'), key)); return True
d.player = FakePlayer()

seq = [other_hwnd, other_hwnd, settings_hwnd, settings_hwnd, settings_hwnd, other_hwnd, settings_hwnd, settings_hwnd]
idx = [0]
def fake_fg():
    i = min(idx[0], len(seq) - 1); idx[0] += 1
    return seq[i]
dm.user32.GetForegroundWindow = fake_fg

t = threading.Thread(target=d._foreground_poll_loop, daemon=True); t.start()
time.sleep(0.15 * len(seq) + 0.6)
d._stop.set(); t.join()

print("plays:", plays)
ok = [k for _, k in plays] == ["settings", "settings"]
print("RESULT:", "PASS — 两次进入设置各播 1 次，停留期间不重复" if ok else "FAIL")
subprocess.run(['powershell', '-NoProfile', '-Command', 'Stop-Process -Name SystemSettings -Force -ErrorAction SilentlyContinue'])
sys.exit(0 if ok else 1)
