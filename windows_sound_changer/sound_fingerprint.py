#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
sound_fingerprint.py — 长时间监听系统通道(pid=0)，对每一次发声抓包络，
与 wav_cache 中每个 WAV 的包络做相关匹配，输出“每一次声音 = 哪个事件”。
用法: python sound_fingerprint.py --duration 180
"""
import argparse, csv, os, sys, time, threading, wave
from datetime import datetime
from pathlib import Path
import numpy as np
import comtypes
from pycaw.pycaw import AudioUtilities, IAudioMeterInformation

BASE = Path(__file__).resolve().parent
WAV_DIR = BASE / 'wav_cache'
OUT = BASE / 'reports' / 'sound_fingerprint.csv'

def wav_env(path, sr_env=50):
    w = wave.open(str(path), 'rb')
    sr = w.getframerate(); n = w.getnframes(); ch = w.getnchannels()
    data = np.frombuffer(w.readframes(n), dtype=np.int16).astype(np.float32)
    w.close()
    if ch > 1:
        data = data.reshape(-1, ch).mean(axis=1)
    data /= (np.abs(data).max() + 1e-9)
    k = max(1, int(sr / sr_env))
    m = len(data) // k * k
    return np.abs(data[:m]).reshape(-1, k).max(axis=1)

def load_refs():
    refs = {}
    for f in sorted(os.listdir(WAV_DIR)):
        if not f.endswith('.wav'):
            continue
        p = WAV_DIR / f
        try:
            e = wav_env(p)
            if e.max() < 0.01:      # 静音文件跳过
                continue
            refs[f] = e
        except Exception:
            pass
    return refs

def match(env, refs):
    best = (-1, None)
    for name, e in refs.items():
        L = min(len(e), len(env))
        if L < 5:
            continue
        a = e[:L]; b = env[:L]
        c = float(np.corrcoef(a, b)[0, 1])
        if c > best[0]:
            best = (c, name)
    return best

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--duration', type=float, default=120)
    ap.add_argument('--threshold', type=float, default=0.03)
    ap.add_argument('--sr', type=float, default=50.0)
    args = ap.parse_args()
    comtypes.CoInitialize()
    sessions = {s.ProcessId: s for s in AudioUtilities.GetAllSessions()}
    if 0 not in sessions:
        print('no pid0 session'); return 1
    m = sessions[0]._ctl.QueryInterface(IAudioMeterInformation)
    refs = load_refs()
    print(f'loaded {len(refs)} reference envelopes; listening {args.duration}s', flush=True)
    dt = 1.0 / args.sr
    samples = []     # (t, peak)
    t0 = time.time()
    stop = False
    def loop():
        while not stop:
            samples.append((time.time(), m.GetPeakValue()))
            time.sleep(dt)
    th = threading.Thread(target=loop, daemon=True); th.start()
    try:
        while time.time() - t0 < args.duration:
            time.sleep(0.5)
    finally:
        stop = True; th.join()
    # 分段提取 burst
    peaks = np.array([p for _, p in samples]); ts = [t for t, _ in samples]
    above = peaks > args.threshold
    bursts = []
    i = 0
    gap_samples = int(0.6 * args.sr)
    while i < len(peaks):
        if above[i]:
            j = i
            last_hi = i
            while j < len(peaks) and (j - last_hi) < gap_samples:
                if above[j]:
                    last_hi = j
                j += 1
            seg = peaks[i:last_hi + 1]
            bursts.append((ts[i], seg))
            i = j
        else:
            i += 1
    rows = []
    for t_start, seg in bursts:
        seg = seg / (seg.max() + 1e-9)
        c, name = match(seg, refs)
        rows.append({'time': datetime.fromtimestamp(t_start).isoformat(timespec='seconds'),
                     'dur_s': f'{len(seg)/args.sr:.2f}', 'peak': f'{seg.max():.3f}',
                     'match': name or '?', 'corr': f'{c:.3f}'})
    OUT.parent.mkdir(exist_ok=True)
    with open(OUT, 'w', encoding='utf-8-sig', newline='') as f:
        w = csv.DictWriter(f, fieldnames=['time', 'dur_s', 'peak', 'match', 'corr'])
        w.writeheader(); w.writerows(rows)
    print(f'bursts: {len(rows)} -> {OUT}')
    for r in rows:
        print(f"  {r['time']}  dur={r['dur_s']}s  peak={r['peak']}  match={r['match']} (corr {r['corr']})")
    return 0

if __name__ == '__main__':
    sys.exit(main())
