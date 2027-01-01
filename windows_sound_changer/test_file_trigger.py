# -*- coding: utf-8 -*-
"""自定义语音文件（ogg / mp3 / mov 等）自测：用 ffmpeg 生成几段测试音频，不抢焦点、不发声"""
import importlib.util, subprocess, sys, tempfile, wave
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))
spec = importlib.util.spec_from_file_location("sm", BASE / "sound_manager.pyw")
sm = importlib.util.module_from_spec(spec); spec.loader.exec_module(sm)
spec2 = importlib.util.spec_from_file_location("dm", BASE / "settings_sound_daemon.pyw")
dm = importlib.util.module_from_spec(spec2); spec2.loader.exec_module(dm)
wsc = sm.wsc

fails = []
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  [{info}]" if info else ""))
    if not cond: fails.append(name)

tmp = Path(tempfile.mkdtemp(prefix="wsc_audio_"))
ff = wsc.find_ffmpeg()
def gen(name, codec, freq):
    p = tmp / name
    r = subprocess.run([ff, "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi",
                        "-i", f"sine=frequency={freq}:duration=0.6", *codec, str(p)], capture_output=True, text=True)
    assert r.returncode == 0, r.stderr
    return p
mp3 = gen("voice_test.mp3", ["-c:a", "libmp3lame", "-b:a", "96k"], 440)
ogg = gen("voice_test.ogg", ["-c:a", "libvorbis", "-q:a", "3"], 660)
mov = gen("voice_test.mov", ["-c:a", "aac", "-b:a", "96k"], 880)
bad = tmp / "broken.mp3"; bad.write_text("this is not audio at all")
xyz = tmp / "weird.xyz"; xyz.write_bytes(mp3.read_bytes())
print("测试文件:", mp3.name, ogg.name, mov.name)

created = []        # (custom_sounds 文件名)
def cleanup():
    for n in list(created):
        for p in (sm.CUSTOM_DIR / n,):
            try: p.unlink()
            except OSError: pass
        sm.custom_wav_cleanup(n)
try:
    # 1) 命名与规范化
    n1 = sm.custom_file_wav_name("voice_test.mp3")
    check("custom_file_wav_name 稳定且含 hash", n1 == sm.custom_file_wav_name("voice_test.mp3") and n1.startswith("custom__voice_test_") and n1.endswith(".wav"), n1)
    norm = sm.normalize_custom_triggers([
        {"exe": "a.exe", "file": r"D:\p\q.ogg", "note": " n "},
        {"exe": "B", "file": "C:/x/y.MP3"},
        {"exe": "c.exe", "tag": "text"},
        {"exe": "d.exe", "file": "   "},
        {"exe": "e.exe", "file": "a.mp3", "tag": "system"},
        {"exe": "f.exe", "tag": "nope"},
    ])
    check("normalize：文件只记文件名、exe 规范化、tag 非法丢弃、file 优先于 tag",
          norm == [{"id": "custom:a.exe", "exe": "a.exe", "file": "q.ogg", "enabled": True, "note": "n"},
                   {"id": "custom:b.exe", "exe": "b.exe", "file": "y.MP3", "enabled": True, "note": ""},
                   {"id": "custom:c.exe", "exe": "c.exe", "tag": "text", "enabled": True, "note": ""},
                   {"id": "custom:e.exe", "exe": "e.exe", "file": "a.mp3", "enabled": True, "note": ""}], norm)

    # 2) 渲染
    custom = [{"exe": "a.exe", "file": "q.ogg", "enabled": True, "note": "QQ"},
              {"exe": "c.exe", "tag": "text", "enabled": True, "note": ""}]
    sch = sm.render("fixed", "murasame", 30, pool=[], custom=custom)
    tr = {t["id"]: t for t in sch["triggers"]}
    a = tr["custom:a.exe"]
    check("渲染：文件型触发器 source 为绝对路径", Path(a["source"]).is_absolute() and Path(a["source"]).name == "q.ogg", a["source"])
    check("渲染：文件型不随角色（char_variant=False、无 tag）", a["char_variant"] is False and a["tag"] == "" and "character" not in a)
    check("渲染：wav_name 按文件名", a["wav_name"] == sm.custom_file_wav_name("q.ogg") and a["type"] == "process" and a["match"] == "a.exe" and a["title_zh"] == "打开 QQ")
    check("渲染：tag 型不受影响", tr["custom:c.exe"]["char_variant"] is True and tr["custom:c.exe"]["wav_name"] == "voice__murasame__text.wav")
    check("渲染：why 无占位符残留", all("{char" not in t.get("why", "") for t in sch["triggers"]))
    rs = sm.render("random", None, 30, seed=3, pool=["roka"], custom=custom)
    ra = {t["id"]: t for t in rs["triggers"]}["custom:a.exe"]
    check("随机模式：文件型触发器原样不变", ra["source"] == a["source"] and ra["wav_name"] == a["wav_name"])
    check("scheme_custom_triggers 与输入同构（含 file）", sm.scheme_custom_triggers(sch) == sm.normalize_custom_triggers(custom))

    # 3) 导入文件（复制 + 转码）
    for p in (mp3, ogg, mov):
        name, was_copied = sm.import_custom_file(p)
        created.append(name)
        wav = wsc.WAV_DIR / sm.custom_file_wav_name(name)
        with wave.open(str(wav)) as w:
            dur = w.getnframes() / w.getframerate()
        check(f"导入 {p.suffix} → {name}，WAV {dur:.2f}s 48k 立体声", was_copied and wav.exists() and 0.55 < dur < 0.75 and w.getframerate() == 48000 and w.getnchannels() == 2, f"{dur:.2f}s")
    name2, was_copied2 = sm.import_custom_file(mp3)
    check("再次导入同一文件 → 复用，不重复复制", name2 == created[0] and was_copied2 is False)
    # 同名不同内容 → 加序号
    other = tmp / "other" / "voice_test.mp3"; other.parent.mkdir(exist_ok=True)
    subprocess.run([ff, "-y", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=300:duration=1.2", "-c:a", "libmp3lame", "-b:a", "96k", str(other)], check=True)
    n3, c3 = sm.import_custom_file(other)
    created.append(n3)
    check("同名不同内容 → 另存为 voice_test-2.mp3", n3 == "voice_test-2.mp3" and c3, n3)
    for label, p in (("损坏的 mp3", bad), ("不支持的扩展名", xyz), ("不存在的文件", tmp / "nope.mp3")):
        try:
            sm.import_custom_file(p); check(f"{label} → 应报错", False)
        except ValueError as ex:
            check(f"{label} → ValueError 且不残留", not (sm.CUSTOM_DIR / p.name).exists() and not (wsc.WAV_DIR / sm.custom_file_wav_name(p.name)).exists(), str(ex)[:70])
    check("custom_sounds 里没有坏文件残留", not (sm.CUSTOM_DIR / "broken.mp3").exists() and not (sm.CUSTOM_DIR / "weird.xyz").exists())

    # 4) prepare：一个坏的自定义文件不应让整个应用失败
    broken_name = "zz_broken.mp3"
    (sm.CUSTOM_DIR / broken_name).write_bytes(bad.read_bytes()); created.append(broken_name)
    custom2 = custom + [{"exe": "mp3.exe", "file": created[0], "enabled": True, "note": ""},
                        {"exe": "ogg.exe", "file": created[1], "enabled": True, "note": ""},
                        {"exe": "mov.exe", "file": created[2], "enabled": True, "note": ""},
                        {"exe": "bad.exe", "file": broken_name, "enabled": True, "note": ""}]
    sch2 = sm.render("fixed", "roka", 30, pool=[], custom=custom2)
    sch2["_audio_root"] = wsc.WORKSPACE / "extracted_audio"
    prep = wsc.prepare(sch2, verbose=False)
    check("prepare 跳过无法解码的自定义文件并报告，其他正常", len(prep.get("failed", [])) == 1 and prep["failed"][0][0] == "trigger:custom:bad.exe", prep.get("failed"))
    check("prepare 后三格式 WAV 都存在", all((wsc.WAV_DIR / sm.custom_file_wav_name(n)).exists() for n in created[:3]))
    check("坏的没有留下半截 WAV", not (wsc.WAV_DIR / sm.custom_file_wav_name(broken_name)).exists())
    rows = wsc.collect_status(sch2)
    r = next(r for r in rows if r["display"].startswith("自定义: mp3.exe"))
    check("状态行：文件型触发器 wav/时长", Path(r["wav"]).name == sm.custom_file_wav_name(created[0]) and 0.5 < r["duration"] < 0.8, (Path(r["wav"]).name, r["duration"]))
    rep = wsc.generate_report(sch2, verbose=False)
    check("替换表单可生成", Path(rep["md"]).exists() and "mp3.exe" in Path(rep["md"]).read_text(encoding="utf-8"))

    # 5) 守护程序：文件型触发器的 WAV 解析
    d = dm.Daemon()
    d.scheme = sch2
    w = d._trigger_wav("custom:mov.exe")
    check("守护 _trigger_wav 解析到文件型 WAV", w is not None and w.name == sm.custom_file_wav_name(created[2]) and w.exists(), w)
finally:
    cleanup()
    for p in tmp.rglob("*"):
        try: p.unlink()
        except OSError: pass
    try: tmp.rmdir()
    except OSError: pass
    left = [n for n in created if (sm.CUSTOM_DIR / n).exists() or (wsc.WAV_DIR / sm.custom_file_wav_name(n)).exists()]
    check("测试文件已清理", not left, left)
    print("\nRESULT:", "PASS" if not fails else f"FAIL {fails}")
sys.exit(1 if fails else 0)
