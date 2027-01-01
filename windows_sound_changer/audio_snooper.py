#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Audio Session Snooper — 抓“是谁在出声”
=======================================
基于 pycaw（Core Audio API 封装）轮询所有音频会话的峰值电平，
一旦某个会话出声，就记录：进程名 / PID / 峰值 / 时间。
用于排查“每隔一会儿冒出来的奇怪声音”到底由哪个程序触发。

只读监听，不修改任何东西。Ctrl+C 退出。

用法：
    python audio_snooper.py                # 实时打印出声的进程
    python audio_snooper.py --csv out.csv  # 同时写入 CSV
    python audio_snooper.py --duration 60  # 只监听 60 秒
"""
from __future__ import annotations

import argparse
import csv
import os
import sys
import time
from datetime import datetime

from pycaw.pycaw import AudioUtilities
from pycaw.pycaw import IAudioMeterInformation


def get_process_name(pid: int) -> str:
    try:
        import psutil
        p = psutil.Process(pid)
        return os.path.basename(p.exe())
    except Exception:
        pass
    try:
        out = os.popen(f'tasklist /FI "PID eq {pid}" /NH /FO CSV').read()
        if out.strip():
            return out.split('","')[0].strip('"')
    except Exception:
        pass
    return f"pid:{pid}"


class Snooper:
    def __init__(self, threshold: float = 0.01, cooldown: float = 0.5):
        self.threshold = threshold
        self.cooldown = cooldown
        self._last = {}

    def scan(self) -> list[dict]:
        results = []
        sessions = AudioUtilities.GetAllSessions()
        for s in sessions:
            try:
                meter = s._ctl.QueryInterface(IAudioMeterInformation)
                peak = meter.GetPeakValue()
            except Exception:
                continue
            if peak > self.threshold:
                pid = s.ProcessId if s.ProcessId else 0
                name = s.Process.name() if getattr(s, "Process", None) else get_process_name(pid)
                results.append({"pid": pid, "peak": peak, "name": name})
        return results

    def run(self, csv_path=None, duration=None):
        writer = None
        fobj = None
        if csv_path:
            fobj = open(csv_path, "w", encoding="utf-8-sig", newline="")
            writer = csv.writer(fobj)
            writer.writerow(["time", "process", "pid", "peak"])
        print(f"[snooper] 开始监听（阈值 {self.threshold}）。以下进程正在出声：", flush=True)
        try:
            t0 = time.time()
            while True:
                if duration and time.time() - t0 > duration:
                    break
                now = time.time()
                for s in self.scan():
                    key = s["pid"]
                    last = self._last.get(key, 0.0)
                    if now - last > self.cooldown:
                        self._last[key] = now
                        ts = datetime.now().strftime("%H:%M:%S")
                        print(f"{ts}  {s['name']:40s} pid={s['pid']:<7} peak={s['peak']:.3f}", flush=True)
                        if writer:
                            writer.writerow([datetime.now().isoformat(timespec='seconds'),
                                             s['name'], s['pid'], f"{s['peak']:.3f}"])
                            fobj.flush()
                time.sleep(0.15)
        except KeyboardInterrupt:
            print("\n[snooper] 停止")
        finally:
            if fobj:
                fobj.close()


def main(argv=None):
    ap = argparse.ArgumentParser()
    ap.add_argument("--csv", default=None)
    ap.add_argument("--duration", type=float, default=None)
    ap.add_argument("--threshold", type=float, default=0.01)
    args = ap.parse_args(argv)
    s = Snooper(threshold=args.threshold)
    s.run(csv_path=args.csv, duration=args.duration)
    return 0


if __name__ == "__main__":
    sys.exit(main())
