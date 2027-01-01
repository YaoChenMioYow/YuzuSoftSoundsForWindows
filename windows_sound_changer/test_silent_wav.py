# -*- coding: utf-8 -*-
"""静音事件 WAV 自测：必须是 0 帧（44 字节），且系统播放它时不建立活跃音频会话（不打扰壁纸引擎）。
不发声；用系统 PlaySound 别名真实触发一次并监测音频会话状态。"""
import ctypes, importlib.util, os, struct, subprocess, sys, tempfile, time, wave
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))
spec = importlib.util.spec_from_file_location("wsc", BASE / "win_sound_changer.py")
wsc = importlib.util.module_from_spec(spec); spec.loader.exec_module(wsc)
spec2 = importlib.util.spec_from_file_location("sm", BASE / "sound_manager.pyw")
sm = importlib.util.module_from_spec(spec2); spec2.loader.exec_module(sm)

fails = []
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  [{info}]" if info else ""))
    if not cond: fails.append(name)

# 1) 生成结果：0 帧 / 44 字节 / 合法 WAV
tmp = Path(tempfile.gettempdir()) / "wsc_silent_selftest.wav"
wsc.make_silent_wav(tmp, {"sample_rate": 48000, "channels": 2})
size = tmp.stat().st_size
with wave.open(str(tmp), "rb") as w:
    frames, sr, ch = w.getnframes(), w.getframerate(), w.getnchannels()
check("静音 WAV 为 0 帧 / 44 字节", size == 44 and frames == 0, f"size={size} frames={frames} sr={sr} ch={ch}")
check("对齐 48 kHz 立体声 16-bit PCM", sr == 48000 and ch == 2)
head = tmp.read_bytes()[:4] + tmp.read_bytes()[8:12]
check("RIFF/WAVE/data 头合法", head == b"RIFFWAVE" and b"data" in tmp.read_bytes())
tmp.unlink()

# 2) prepare：现有方案的静音事件都应是 44 字节
tpl = sm.load_template()
silent_keys = [e["key"] for e in tpl["events"] if e.get("silent")]
sch = sm.render("fixed", sm.load_state().get("character") or "roka", 30, pool=[])
sch["_audio_root"] = wsc.WORKSPACE / "extracted_audio"
wsc.prepare(sch, verbose=False)
sizes = {k: wsc.event_wav_path(k).stat().st_size for k in silent_keys}
check(f"全部 {len(silent_keys)} 个静音事件 WAV 都是 44 字节", all(s == 44 for s in sizes.values()), sizes)

# 3) 旧 0.35s 静音 wav 会被 prepare 自动重建为 0 帧
one = silent_keys[0]
p = wsc.event_wav_path(one)
wsc.make_silent_wav(p, {}, 0.35)
with wave.open(str(p), "wb") as w:          # 手工造一个旧式 0.35s 全零 wav
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(48000); w.writeframes(b"\0\0\0\0" * 16800)
old_size = p.stat().st_size
wsc.prepare(sch, verbose=False)
check("旧式 0.35s 静音 wav 被 prepare 重建为 44 字节", old_size > 1000 and p.stat().st_size == 44, (old_size, p.stat().st_size))

# 4) 播放 0 帧 WAV 不建立活跃音频会话（与 0.35s 静音 wav 对照）
import comtypes
comtypes.CoInitialize()
from pycaw.pycaw import AudioUtilities, IAudioMeterInformation

def active_stats(wav_path: Path, mode: str):
    script = Path(tempfile.gettempdir()) / "wsc_silent_child.py"
    script.write_text(
        "import sys, time, winsound\n"
        "mode, path = sys.argv[1], sys.argv[2]\n"
        "if mode == 'alias':\n"
        "    winsound.PlaySound('SystemNotification', winsound.SND_ALIAS | winsound.SND_NODEFAULT | winsound.SND_ASYNC)\n"
        "else:\n"
        "    winsound.PlaySound(path, winsound.SND_FILENAME | winsound.SND_NODEFAULT | winsound.SND_ASYNC)\n"
        "time.sleep(0.6)\n", encoding="utf-8")
    proc = subprocess.Popen([sys.executable, str(script), mode, str(wav_path)])
    t0 = time.time(); act = 0; peak = 0.0
    while proc.poll() is None:
        for s in AudioUtilities.GetAllSessions():
            if s.ProcessId == proc.pid and str(s.State) == "1":
                act += 1
                try: peak = max(peak, s._ctl.QueryInterface(IAudioMeterInformation).GetPeakValue())
                except Exception: pass
        time.sleep(0.006)
    proc.wait()
    script.unlink(missing_ok=True)
    return act, round(peak, 3)

zero = Path(tempfile.gettempdir()) / "wsc_zero_selftest.wav"
old = Path(tempfile.gettempdir()) / "wsc_old_selftest.wav"
wsc.make_silent_wav(zero, {}, 0.35)
with wave.open(str(old), "wb") as w:
    w.setnchannels(2); w.setsampwidth(2); w.setframerate(48000); w.writeframes(b"\0\0\0\0" * 16800)
try:
    a_old, _ = active_stats(old, "file")
    a_zero = [active_stats(zero, "file")[0] for _ in range(3)]
    check("旧式 0.35s 静音 wav 会建立活跃会话（对照组）", a_old >= 3, f"active={a_old}")
    # 轮询 6ms 一次：0 帧 WAV 偶发被撞到 1 个“瞬间活跃”采样（<10ms 的建立/消失竞态），旧式 0.35s WAV 是 ~14 个；阈值 <=2 即可清楚区分
    check("0 帧 WAV 播放不留下活跃会话（最多 2 个瞬时采样，3 次）", max(a_zero) <= 2 and a_old >= 5 * max(1, max(a_zero)), (a_zero, a_old))
    acts = [active_stats(zero, "alias")[0] for _ in range(3)]
    check("注册表指向 0 帧 WAV 的静音事件被系统触发也不留下活跃会话（3 次）", max(acts) <= 2, acts)
finally:
    zero.unlink(missing_ok=True); old.unlink(missing_ok=True)

print("\nRESULT:", "PASS" if not fails else f"FAIL {fails}")
sys.exit(1 if fails else 0)
