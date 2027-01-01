#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Windows Sound Scheme Changer
============================
把 Windows 的系统事件音效（HKCU\\AppEvents\\Schemes\\Apps）替换成任意自定义音频。

工作原理
--------
Windows 的“声音”控制面板把每个事件的当前声音文件写在注册表：
    HKCU\\AppEvents\\Schemes\\Apps\\<App>\\<Event>\\.Current   (默认值, REG_SZ)
本工具读取一份 scheme JSON（见 scheme_map.json），把其中每个事件指向的源音频
用 ffmpeg 转成 48kHz / 立体声 / 16-bit PCM WAV（放到 wav_cache/），再写入注册表。
修改前会自动把原始设置备份到 backup/baseline_backup.json，随时可以一键恢复。
所有修改都只发生在 HKCU（当前用户），不需要管理员权限。

用法
----
    python win_sound_changer.py prepare [--scheme scheme_map.json] [--force]
    python win_sound_changer.py backup
    python win_sound_changer.py apply   [--scheme scheme_map.json]
    python win_sound_changer.py restore [--backup backup/baseline_backup.json]
    python win_sound_changer.py status  [--scheme scheme_map.json]
    python win_sound_changer.py report  [--scheme scheme_map.json]
    python win_sound_changer.py gui     [--scheme scheme_map.json]
"""
from __future__ import annotations

import argparse
import csv
import html
import json
import os
import shutil
import subprocess
import sys
import time
import wave
import winreg
from datetime import datetime
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parent
WORKSPACE = BASE_DIR.parent
SCHEME_DEFAULT = BASE_DIR / "scheme_map.json"
WAV_DIR = BASE_DIR / "wav_cache"
BACKUP_DIR = BASE_DIR / "backup"
REPORT_DIR = BASE_DIR / "reports"
BASELINE_BACKUP = BACKUP_DIR / "baseline_backup.json"

REG_APPS_ROOT = r"AppEvents\Schemes\Apps"
REG_SCHEMES_KEY = r"AppEvents\Schemes"
REG_NAMES_KEY = r"AppEvents\Schemes\Names"

DEFAULT_CONVERT = {"sample_rate": 48000, "channels": 2, "gain_db": -8.0}


# ----------------------------------------------------------------------------
# scheme 加载 / 路径
# ----------------------------------------------------------------------------
def load_scheme(path: str | Path = SCHEME_DEFAULT) -> dict:
    path = Path(path).resolve()
    if not path.exists():
        raise SystemExit(f"[错误] 找不到方案文件: {path}")
    data = json.loads(path.read_text(encoding="utf-8"))
    data["_path"] = str(path)
    audio_root = data.get("audio_root")
    data["_audio_root"] = Path(audio_root) if audio_root else (WORKSPACE / "extracted_audio")
    if not data["_audio_root"].is_absolute():
        data["_audio_root"] = (path.parent / data["_audio_root"]).resolve()
    return data


def event_wav_name(key: str, item: dict | None = None) -> str:
    """事件 WAV 文件名。角色语音类事件带 wav_name（如 voice__roka__system.wav），
    否则按事件名生成：'.Default/Open' -> 'event__Default__Open.wav'"""
    if item and item.get("wav_name"):
        return item["wav_name"]
    safe = key.replace("/", "__").replace("\\", "__")
    while safe.startswith("."):
        safe = safe[1:]
    return "event__" + safe + ".wav"


def trigger_wav_name(tid: str, item: dict | None = None) -> str:
    if item and item.get("wav_name"):
        return item["wav_name"]
    return f"trigger__{tid}.wav"


def event_wav_path(key: str, item: dict | None = None) -> Path:
    return WAV_DIR / event_wav_name(key, item)


def trigger_wav_path(tid: str, item: dict | None = None) -> Path:
    return WAV_DIR / trigger_wav_name(tid, item)


def voice_variant_wav_name(char: str, tag: str) -> str:
    """角色语音变体的 WAV 文件名：voice__{char}__{tag}.wav"""
    return f"voice__{char}__{tag}.wav"


def resolve_source(scheme: dict, rel: str) -> Path:
    p = Path(rel)
    return p if p.is_absolute() else (scheme["_audio_root"] / p)


def norm_path(p) -> str:
    """路径归一化：统一反斜杠 + 小写。

    不同 Python 构建渲染 Path 的分隔符不同（Msys2 版为正斜杠，官方版为反斜杠），
    写入注册表的值因此不同；比对“是否已应用”时必须与分隔符无关。
    """
    return str(p).replace("/", chr(92)).rstrip(chr(92)).lower()


def path_basename(p) -> str:
    """取文件名，兼容正/反斜杠。"""
    import ntpath
    return ntpath.basename(str(p).replace("/", chr(92)))


def key_to_reg_subkey(key: str) -> str:
    app, event = key.split("/", 1)
    return f"{REG_APPS_ROOT}\\{app}\\{event}\\.Current"


# ----------------------------------------------------------------------------
# ffmpeg / 音频转换
# ----------------------------------------------------------------------------
def find_ffmpeg() -> str:
    exe = shutil.which("ffmpeg")
    if exe:
        return exe
    candidates = [
        r"D:\Application\ffmpeg-8.1-essentials_build\bin\ffmpeg.exe",
        r"C:\ffmpeg\bin\ffmpeg.exe",
        r"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
    ]
    for c in candidates:
        if Path(c).exists():
            return c
    raise SystemExit("[错误] 找不到 ffmpeg，请安装 ffmpeg 并加入 PATH，或在环境变量 FFMPEG 中指定路径")


def find_ffprobe() -> str | None:
    exe = shutil.which("ffprobe")
    if exe:
        return exe
    exe = shutil.which("ffmpeg")
    if exe:
        p = Path(exe).with_name("ffprobe.exe")
        if p.exists():
            return str(p)
    p = Path(r"D:\Application\ffmpeg-8.1-essentials_build\bin\ffprobe.exe")
    return str(p) if p.exists() else None


def wav_duration(path: Path) -> float:
    try:
        with wave.open(str(path), "rb") as w:
            return w.getnframes() / float(w.getframerate() or 1)
    except Exception:
        return 0.0


def source_duration(path: Path) -> float:
    fp = find_ffprobe()
    if not fp or not Path(path).exists():
        return 0.0
    try:
        out = subprocess.run(
            [fp, "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(path)],
            capture_output=True, text=True, timeout=30,
        )
        return float(out.stdout.strip() or 0)
    except Exception:
        return 0.0


SILENT_WAV_SECONDS = 0.0      # 静音事件的 WAV 写成 0 帧（44 字节文件头）


def make_silent_wav(dst, convert, seconds=None):
    """生成“无声”的 wav，用于需要静音化的系统事件。

    必须是 0 帧（44 字节，只有文件头）：实测 0.35s 的全零采样 WAV 播放时仍会建立约 0.35s 的
    **活跃音频会话**（其它程序——如 Wallpaper Engine 的“其它应用发声时暂停”——会误以为有人在播放声音，
    导致壁纸断续）；而 0 帧 WAV 播放时根本不建立会话（active=0，peak=0），和其它应用完全无感。
    seconds 参数保留仅为兼容旧调用，统一写 0 帧。
    """
    dst.parent.mkdir(parents=True, exist_ok=True)
    import wave as _wave
    with _wave.open(str(dst), "wb") as w:
        w.setnchannels(2)
        w.setsampwidth(2)
        w.setframerate(48000)
        w.writeframes(b"")
    return True


def convert_one(ffmpeg: str, src: Path, dst: Path, convert: dict, force: bool) -> bool:
    """转换单个音频，返回是否真的做了转换。"""
    if dst.exists() and not force and dst.stat().st_mtime >= src.stat().st_mtime:
        return False
    dst.parent.mkdir(parents=True, exist_ok=True)
    sr = int(convert.get("sample_rate", 48000))
    ch = int(convert.get("channels", 2))
    gain = float(convert.get("gain_db", 0.0))
    af = f"volume={gain}dB" if gain else "anull"
    cmd = [
        ffmpeg, "-y", "-hide_banner", "-loglevel", "error", "-i", str(src),
        "-vn", "-ac", str(ch), "-ar", str(sr), "-af", af, "-c:a", "pcm_s16le", str(dst),
    ]
    r = subprocess.run(cmd, capture_output=True, text=True)
    if r.returncode != 0 or not dst.exists():
        raise RuntimeError(f"ffmpeg 转换失败: {src} -> {dst}\n{r.stderr.strip()}")
    return True


def prepare(scheme: dict, force: bool = False, verbose: bool = True) -> dict:
    ffmpeg = find_ffmpeg()
    convert = {**DEFAULT_CONVERT, **scheme.get("convert", {})}
    WAV_DIR.mkdir(parents=True, exist_ok=True)
    converted = skipped = 0
    total_bytes = 0
    missing = []
    jobs: list[tuple[str, Path, Path]] = []
    for ev in scheme.get("events", []):
        if ev.get("silent"):
            continue  # 静音事件不需要源文件
        src = resolve_source(scheme, ev["source"])
        if not src.exists():
            missing.append((ev["key"], str(src)))
            continue
        jobs.append((ev["key"], src, event_wav_path(ev["key"], ev)))
    for tr in scheme.get("triggers", []):
        src = resolve_source(scheme, tr["source"])
        if not src.exists():
            missing.append((tr["id"], str(src)))
            continue
        jobs.append(("trigger:" + tr["id"], src, trigger_wav_path(tr["id"], tr)))
    # 角色语音变体：把所有角色的同名标签都预先转好，切换角色时无需重新转码
    variant_tags = {}
    for ev in scheme.get("events", []) + scheme.get("triggers", []):
        if ev.get("char_variant") and ev.get("tag"):
            variant_tags[ev["tag"]] = True
    for char in scheme.get("characters", []):
        for tag in variant_tags:
            src = resolve_source(scheme, f"voice/{char}_{tag}.ogg")
            if not src.exists():
                missing.append((f"variant:{char}:{tag}", str(src)))
                continue
            jobs.append((f"variant:{char}:{tag}", src, WAV_DIR / voice_variant_wav_name(char, tag)))
    silent_done = 0
    for ev in scheme.get("events", []):
        if ev.get("silent"):
            dst = event_wav_path(ev["key"])
            # 旧的非静音缓存 / 旧的 0.35s 零采样静音 wav（有会话副作用）都强制重建为 0 帧
            if dst.exists() and dst.stat().st_size != 44:
                dst.unlink()
            elif dst.exists():
                continue
            if make_silent_wav(dst, convert):
                silent_done += 1
    if silent_done and verbose:
        print(f"[准备] 已生成 {silent_done} 个零帧静音 WAV（silent 事件，播放不建立音频会话）")

    failed = []
    for key, src, dst in jobs:
        try:
            did = convert_one(ffmpeg, src, dst, convert, force)
        except RuntimeError as ex:
            if not key.startswith("trigger:custom:"):
                raise
            # 用户自己提供的语音文件解码失败：不让整个应用失败，跳过并报告
            try:
                dst.unlink()
            except OSError:
                pass
            failed.append((key, str(src), str(ex).strip().splitlines()[-1][:200]))
            continue
        if did:
            converted += 1
        else:
            skipped += 1
        total_bytes += dst.stat().st_size if dst.exists() else 0
    if verbose:
        print(f"[准备] 转换 {converted} 个，跳过 {skipped} 个（已是最新），输出目录: {WAV_DIR}")
        if missing:
            print("[准备] 缺失的源文件:")
            for k, m in missing:
                print(f"    {k}: {m}")
        if failed:
            print("[准备] 无法解码的自定义语音（已跳过）:")
            for k, p, e in failed:
                print(f"    {k}: {p}")
                print(f"        {e}")
    return {"converted": converted, "skipped": skipped, "missing": missing, "failed": failed,
            "total_bytes": total_bytes, "total": len(jobs)}


# ----------------------------------------------------------------------------
# 注册表读写
# ----------------------------------------------------------------------------
def read_reg_value(subkey: str) -> dict:
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, subkey) as k:
            val, typ = winreg.QueryValueEx(k, "")
            return {"existed": True, "value": val, "type": typ}
    except FileNotFoundError:
        return {"existed": False, "value": None, "type": None}
    except OSError:
        return {"existed": False, "value": None, "type": None}


def write_reg_value(subkey: str, value: str, typ: int = winreg.REG_SZ) -> None:
    with winreg.CreateKey(winreg.HKEY_CURRENT_USER, subkey) as k:
        winreg.SetValueEx(k, "", 0, typ, value)


def delete_reg_value(subkey: str) -> None:
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, subkey, 0, winreg.KEY_SET_VALUE) as k:
            winreg.DeleteValue(k, "")
    except FileNotFoundError:
        pass
    except OSError:
        pass


def reg_key_exists(subkey: str) -> bool:
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER, subkey):
            return True
    except OSError:
        return False


def delete_reg_key(subkey: str) -> None:
    try:
        winreg.DeleteKey(winreg.HKEY_CURRENT_USER, subkey)
    except OSError:
        pass


# ----------------------------------------------------------------------------
# 备份 / 应用 / 恢复
# ----------------------------------------------------------------------------
def create_backup(scheme: dict, dest: Path) -> Path:
    dest.parent.mkdir(parents=True, exist_ok=True)
    events = {}
    for ev in scheme.get("events", []):
        subkey = key_to_reg_subkey(ev["key"])
        info = read_reg_value(subkey)
        events[ev["key"]] = {"reg_subkey": subkey, **info}
    schemes_default = read_reg_value(REG_SCHEMES_KEY)
    scheme_name = scheme.get("scheme_name", "Custom")
    names_subkey = f"{REG_NAMES_KEY}\\{scheme_name}"
    data = {
        "created_at": datetime.now().isoformat(timespec="seconds"),
        "scheme_name": scheme_name,
        "scheme_file": scheme.get("_path"),
        "windows": "HKCU " + REG_APPS_ROOT,
        "events": events,
        "schemes_default": {"reg_subkey": REG_SCHEMES_KEY, **schemes_default},
        "names_subkey": names_subkey,
        "names_key_existed": reg_key_exists(names_subkey),
    }
    dest.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf-8")
    return dest


def apply_scheme(scheme: dict, verbose: bool = True, no_prepare: bool = False) -> dict:
    if not no_prepare:
        prepare(scheme, verbose=verbose)

    # 首次应用时建立“修改前原貌”备份；之后的 apply 不覆盖它
    if not BASELINE_BACKUP.exists():
        create_backup(scheme, BASELINE_BACKUP)
        if verbose:
            print(f"[备份] 已建立原始设置备份: {BASELINE_BACKUP}")
    else:
        if verbose:
            print(f"[备份] 已存在原始备份（保留不覆盖）: {BASELINE_BACKUP}")

    applied = 0
    for ev in scheme.get("events", []):
        wav = event_wav_path(ev["key"], ev)
        if not wav.exists():
            if verbose:
                print(f"[跳过] {ev['key']} 缺少 WAV: {wav}")
            continue
        write_reg_value(key_to_reg_subkey(ev["key"]), str(wav).replace("/", chr(92)))
        applied += 1

    # 更新当前声音方案名称（让控制面板下拉框显示自定义方案名）
    scheme_name = scheme.get("scheme_name") or "Custom Sound Scheme"
    try:
        write_reg_value(REG_SCHEMES_KEY, scheme_name)
        write_reg_value(f"{REG_NAMES_KEY}\\{scheme_name}", scheme_name)
    except OSError as ex:
        if verbose:
            print(f"[警告] 设置方案名失败（不影响音效替换）: {ex}")

    if verbose:
        print(f"[应用] 已写入 {applied}/{len(scheme.get('events', []))} 个系统事件音效 → {WAV_DIR}")
        print(f"[应用] 当前声音方案名: {scheme_name}")
        if scheme.get("triggers"):
            print(f"[提示] 方案还包含 {len(scheme['triggers'])} 个触发器（如“打开设置播放语音”），"
                  f"需由 settings_sound_daemon.pyw 后台程序负责。")
    return {"applied": applied, "baseline": str(BASELINE_BACKUP)}


def restore_scheme(backup_path: str | Path | None = None, verbose: bool = True) -> dict:
    path = Path(backup_path) if backup_path else BASELINE_BACKUP
    if not path.exists():
        raise SystemExit(f"[错误] 找不到备份文件: {path}")
    data = json.loads(path.read_text(encoding="utf-8"))
    restored = 0
    for key, info in data.get("events", {}).items():
        subkey = info.get("reg_subkey") or key_to_reg_subkey(key)
        if info.get("existed") and info.get("value") is not None:
            typ = info.get("type") or winreg.REG_SZ
            write_reg_value(subkey, info["value"], typ)
        else:
            delete_reg_value(subkey)
        restored += 1
    sd = data.get("schemes_default", {})
    if sd.get("existed") and sd.get("value") is not None:
        write_reg_value(REG_SCHEMES_KEY, sd["value"], sd.get("type") or winreg.REG_SZ)
    if not data.get("names_key_existed", True):
        delete_reg_key(data.get("names_subkey", ""))
    if verbose:
        print(f"[恢复] 已从 {path} 恢复 {restored} 个事件的原始音效设置")
    return {"restored": restored, "backup": str(path)}


# ----------------------------------------------------------------------------
# 状态 / 报告
# ----------------------------------------------------------------------------
def collect_status(scheme: dict) -> list[dict]:
    baseline_events = {}
    if BASELINE_BACKUP.exists():
        try:
            b = json.loads(BASELINE_BACKUP.read_text(encoding="utf-8"))
            baseline_events = b.get("events", {})
        except Exception:
            baseline_events = {}
    rows = []
    random_mode = scheme.get("mode") == "random"
    for ev in scheme.get("events", []):
        key = ev["key"]
        wav = event_wav_path(key, ev)
        cur = read_reg_value(key_to_reg_subkey(key))
        cur_path = str(cur.get("value", "") or "")
        applied = bool(cur.get("existed") and norm_path(cur_path) == norm_path(wav))
        current_char = ""
        if ev.get("char_variant"):
            # 角色语音事件：当前注册表指向的角色（voice__<char>__<tag>.wav）
            name = path_basename(cur_path)
            if name.startswith("voice__"):
                parts = name[:-4].split("__")
                if len(parts) == 3:
                    current_char = parts[1]
            if random_mode:
                # 随机模式：只要指向任一角色的同类标签即视为已应用（守护程序会定期轮换）
                applied = (name == voice_variant_wav_name(current_char, ev.get("tag", "")))
        orig_info = baseline_events.get(key)
        if orig_info is not None:
            orig = orig_info.get("value")
        else:
            orig = cur.get("value")
        rows.append({
            "kind": "系统事件",
            "key": key,
            "display": key.replace("/", "\\"),
            "title": ev.get("title_zh", ""),
            "source": ev.get("source", ""),
            "source_path": str(resolve_source(scheme, ev.get("source", ""))),
            "char_variant": bool(ev.get("char_variant")),
            "tag": ev.get("tag", ""),
            "character": ev.get("character", ""),
            "silent": bool(ev.get("silent")),
            "current_char": current_char,
            "wav": wav,
            "wav_rel": "../wav_cache/" + wav.name,
            "duration": 0.0 if ev.get("silent") else (wav_duration(wav) if wav.exists() else source_duration(resolve_source(scheme, ev.get("source", "")))),
            "why": ev.get("why", "").replace("{char_name}", ev.get("character", "") or "随机角色"),
            "original": orig or "",
            "current": cur_path,
            "applied": applied,
            "wav_exists": wav.exists(),
        })
    for tr in scheme.get("triggers", []):
        tid = tr["id"]
        wav = trigger_wav_path(tid, tr)
        if tr.get("custom"):
            display = f"自定义: {tr.get('match', '')}" + ("" if tr.get("enabled", True) else "（已停用）")
        else:
            display = f"trigger:{tid} ({tr.get('match', '')})"
        rows.append({
            "kind": "触发器",
            "key": f"trigger:{tid}",
            "display": display,
            "title": tr.get("title_zh", ""),
            "enabled": tr.get("enabled", True),
            "custom": bool(tr.get("custom")),
            "source": tr.get("source", ""),
            "source_path": str(resolve_source(scheme, tr.get("source", ""))),
            "char_variant": bool(tr.get("char_variant")),
            "tag": tr.get("tag", ""),
            "character": ("随机" if random_mode else tr.get("character", "")) if tr.get("char_variant") else "",
            "current_char": "",
            "wav": wav,
            "wav_rel": "../wav_cache/" + wav.name,
            "duration": wav_duration(wav) if wav.exists() else source_duration(resolve_source(scheme, tr.get("source", ""))),
            "why": tr.get("why", "").replace("{char_name}", tr.get("character", "") or "随机角色"),
            "original": "(后台触发器，不写入注册表)",
            "current": "",
            "applied": None,
            "wav_exists": wav.exists(),
        })
    return rows


def cmd_status(scheme: dict) -> int:
    rows = [r for r in collect_status(scheme) if r["kind"] == "系统事件"]
    applied = sum(1 for r in rows if r["applied"])
    print(f"方案: {scheme.get('scheme_name')}")
    print(f"方案文件: {scheme.get('_path')}")
    print(f"系统事件: 已应用 {applied}/{len(rows)}")
    print(f"原始备份: {'存在' if BASELINE_BACKUP.exists() else '不存在'} -> {BASELINE_BACKUP}")
    print(f"WAV 缓存: {WAV_DIR}（{len(list(WAV_DIR.glob('*.wav'))) if WAV_DIR.exists() else 0} 个文件）")
    not_applied = [r for r in rows if not r["applied"]]
    if not_applied:
        print("未应用的事件:")
        for r in not_applied[:15]:
            print(f"    {r['display']}  (当前: {r['current'] or '<空>'})")
        if len(not_applied) > 15:
            print(f"    ... 其余 {len(not_applied) - 15} 个")
    return 0


def _fmt_size(n: int) -> str:
    return f"{n/1024:.0f} KB" if n < 1024 * 1024 else f"{n/1048576:.1f} MB"


def generate_report(scheme: dict, verbose: bool = True) -> dict:
    REPORT_DIR.mkdir(parents=True, exist_ok=True)
    rows = collect_status(scheme)
    events = [r for r in rows if r["kind"] == "系统事件"]
    triggers = [r for r in rows if r["kind"] == "触发器"]
    applied_events = sum(1 for r in events if r["applied"])
    now = datetime.now().strftime("%Y-%m-%d %H:%M:%S")
    scheme_name = scheme.get("scheme_name", "")

    # ---------- CSV ----------
    csv_path = REPORT_DIR / "替换表单.csv"
    with csv_path.open("w", encoding="utf-8-sig", newline="") as f:
        w = csv.writer(f)
        w.writerow(["序号", "类别", "Windows事件/触发器", "中文说明", "原系统声音", "角色", "新声音源文件",
                    "输出WAV", "时长(秒)", "状态", "替换理由/对应关系"])
        for i, r in enumerate(rows, 1):
            status = ("已应用" if r["applied"] else "未应用") if r["kind"] == "系统事件" else "需后台守护程序"
            w.writerow([i, r["kind"], r["display"], r["title"], Path(r["original"]).name if r["original"] else "",
                        r.get("character", "") or ("—" if not r.get("char_variant") else ""),
                        r["source"], Path(r["wav"]).name, f"{r['duration']:.2f}", status, r["why"]])

    # ---------- Markdown ----------
    md_lines = []
    md_lines.append(f"# Windows 系统音效替换表单 — {scheme_name}")
    md_lines.append("")
    md_lines.append(f"- 生成时间：{now}")
    md_lines.append(f"- 方案文件：`windows_sound_changer/scheme_map.json`")
    md_lines.append(f"- 注册表位置：`HKCU\\AppEvents\\Schemes\\Apps`（仅当前用户，无需管理员权限）")
    if scheme.get("mode") == "random":
        pool = scheme.get("random_pool") or []
        pool_txt = ("、".join(pool) + f"（{len(pool)} 人）") if pool else "全部角色（池为空）"
        md_lines.append(f"- 角色模式：**随机角色**（随机池：{pool_txt}；守护程序每 {scheme.get('random_rotate_interval', 30)} 秒轮换注册表指向；触发器每次播放随机）")
    else:
        md_lines.append(f"- 角色模式：固定角色 **{scheme.get('character', '')}**")
    md_lines.append(f"- 系统事件：共 {len(events)} 项，已应用 {applied_events} 项")
    md_lines.append(f"- 后台触发器：{len(triggers)} 项（打开设置 / 打开记事本 / 开始菜单 / 登录 / 关机 / 程序退出 / 窗口最小化·最大化·还原 / 自定义程序）")
    md_lines.append(f"- 音频缓存：`windows_sound_changer/wav_cache/`（48 kHz 立体声 16-bit PCM WAV，统一 -8 dB）")
    md_lines.append(f"- 原始设置备份：`windows_sound_changer/backup/baseline_backup.json`")
    md_lines.append("")
    md_lines.append("> 说明：原系统声音列取自修改前备份；状态“已应用”表示注册表 .Current 已指向 wav_cache 中的新音频。")
    md_lines.append("> 文件名里的「→」表示语义对应关系；「原系统声音」为空表示 Windows 默认该事件没有声音。")
    md_lines.append("")
    md_lines.append("## 一、系统事件替换表")
    md_lines.append("")
    md_lines.append("| # | Windows 事件 | 中文含义 | 原系统声音 | 角色 | 新声音（游戏音频） | 时长 | 注册表状态 | 对应理由 |")
    md_lines.append("|---|---|---|---|---|---|---|---|---|")
    for i, r in enumerate(events, 1):
        orig = Path(r["original"]).name if r["original"] else "（无）"
        src_name = Path(r["source"]).name
        status = "✅ 已应用" if r["applied"] else "⬜ 未应用"
        md_lines.append(
            f"| {i} | `{r['display']}` | {r['title']} | {orig} | {r.get('character') or '—'} | `{src_name}`（{r['source']}） | {r['duration']:.2f}s | {status} | {r['why']} |"
        )
    md_lines.append("")
    md_lines.append("## 二、后台触发器（设置 / 记事本 / 开始菜单 / 登录 / 关机 / 程序退出 / 窗口状态 / 自定义程序）")
    md_lines.append("")
    md_lines.append("| # | 触发器 | 触发条件 | 角色 | 播放音频 | 时长 | 说明 |")
    md_lines.append("|---|---|---|---|---|---|---|")
    for i, r in enumerate(triggers, 1):
        md_lines.append(
            f"| {i} | {r['title']} | `{r['key']}` | {r.get('character') or '—'} | `{Path(r['source']).name}`（{r['source']}） | {r['duration']:.2f}s | {r['why']} |"
        )
    md_lines.append("")
    md_lines.append("## 三、程序退出音合并机制")
    md_lines.append("")
    md_lines.append("关闭程序（Close）注册表事件已改为静音（零帧 WAV，见 §三.1）：Windows 的 PlaySound 通道拿不到")
    md_lines.append("『哪个程序在退出』的信息，无法做系统级合并，且部分常驻软件（如 WorkBuddy）会周期性误触发该事件。")
    md_lines.append("退出音改由守护程序的 `program-exit` 触发器负责（WMI 监听真实进程销毁），三层合并：")
    md_lines.append("")
    md_lines.append("1. **同名合并**：同一程序的多个退出信号（多窗口/多子进程）在 merge_window（默认 2.5s）内只播一次")
    md_lines.append("2. **全局合并**：不同程序在 global_window（默认 1.5s）内接连退出也只播一次")
    md_lines.append("3. **过滤**：从未拥有可见窗口的后台辅助进程 + 常驻进程名单（ignore）不算『程序退出』")
    md_lines.append("")
    md_lines.append("合并参数与忽略名单在 `scheme_map.json` 的 triggers → program-exit 里调整，改完 `apply` 并重启守护程序生效。")
    md_lines.append("")
    md_lines.append("### 1. 静音事件为什么用 0 帧 WAV（而不是 0.35s 静音 WAV）")
    md_lines.append("")
    md_lines.append("实测 0.35s 全零采样的“静音 WAV”在播放时，Windows 仍会在默认播放设备上建立一个约 0.35s 的**活跃音频会话**；")
    md_lines.append("Wallpaper Engine 的“其它应用发声时静音壁纸”等功能据此判断“有程序在出声”，导致壁纸声音断断续续。")
    md_lines.append("改为 44 字节、0 帧的 WAV 后，播放时不会建立任何音频会话（active=0，peak=0），对其它程序完全无感。")
    md_lines.append("`prepare` 会把旧的静音事件 WAV 自动重建为 0 帧；空字符串虽同样无声，但部分系统路径会回退成默认提示音，故不用。")
    md_lines.append("")
    md_lines.append("## 四、如何恢复原始系统音效")
    md_lines.append("")
    md_lines.append("```powershell")
    md_lines.append(r"cd E:\Project\YuzuSoftSoundsForWindows\windows_sound_changer")
    md_lines.append("python win_sound_changer.py restore")
    md_lines.append("```")
    md_lines.append("")
    md_lines.append("触发器守护程序可用 `python settings_sound_daemon.pyw --stop` 停止，"
                    "`python settings_sound_daemon.pyw --uninstall` 取消开机自启。")
    md_path = REPORT_DIR / "替换表单.md"
    md_path.write_text("\n".join(md_lines) + "\n", encoding="utf-8")

    # ---------- HTML ----------
    def esc(s):
        return html.escape(str(s))

    def orig_disp(r):
        return Path(r["original"]).name if r["original"] else "（无）"

    css = """
body { font-family: "Segoe UI", "Microsoft YaHei", "Yu Gothic UI", sans-serif; margin: 24px 36px; color: #222; background: #fafafa; }
h1 { font-size: 24px; margin-bottom: 4px; }
h2 { font-size: 18px; margin-top: 32px; border-left: 5px solid #c2185b; padding-left: 10px; }
.sub { color: #666; font-size: 13px; margin-bottom: 16px; }
table { border-collapse: collapse; width: 100%; font-size: 13px; background: #fff; box-shadow: 0 1px 3px rgba(0,0,0,.08); }
th, td { border: 1px solid #e2e2e2; padding: 6px 8px; vertical-align: top; text-align: left; }
th { background: #f3e5ec; position: sticky; top: 0; }
tr:nth-child(even) td { background: #fcf7fa; }
code { background: #f0f0f0; padding: 1px 4px; border-radius: 3px; font-size: 12px; }
.ok { color: #1b7f3b; font-weight: 600; white-space: nowrap; }
.no { color: #999; white-space: nowrap; }
.badge { display: inline-block; padding: 2px 8px; border-radius: 10px; font-size: 12px; background: #e8eaf6; color: #3949ab; margin-right: 6px; }
audio { height: 28px; width: 170px; vertical-align: middle; }
.small { font-size: 12px; color: #777; }
"""

    he = []
    he.append("<!DOCTYPE html><html lang='zh-CN'><head><meta charset='utf-8'>")
    he.append(f"<title>Windows 系统音效替换表单 — {esc(scheme_name)}</title>")
    he.append(f"<style>{css}</style></head><body>")
    he.append(f"<h1>Windows 系统音效替换表单 — {esc(scheme_name)}</h1>")
    he.append(f"<div class='sub'>生成时间：{now} ｜ 注册表：<code>HKCU\\AppEvents\\Schemes\\Apps</code>（仅当前用户） ｜ "
              f"系统事件 {len(events)} 项，已应用 {applied_events} 项 ｜ 后台触发器 {len(triggers)} 项</div>")
    he.append("<div class='sub'>每行右侧 <audio> 可直接试听转换后的 WAV（点击播放）。"
              "若浏览器禁止加载本地音频，可到 <code>windows_sound_changer/wav_cache/</code> 用播放器打开同名 wav。</div>")

    def html_table(rows, include_status=True):
        t = ["<table><thead><tr>",
             "<th>#</th><th>Windows 事件 / 触发器</th><th>中文含义</th><th>原系统声音</th>"
             "<th>角色</th><th>新声音（游戏音频）</th><th>时长</th><th>试听</th>"]
        if include_status:
            t.append("<th>状态</th>")
        t.append("<th>对应理由</th></tr></thead><tbody>")
        for i, r in enumerate(rows, 1):
            status = ("<span class='ok'>✅ 已应用</span>" if r["applied"] else "<span class='no'>⬜ 未应用</span>") if include_status else ""
            audio = (f"<audio controls preload='none' src='{esc(r['wav_rel'])}'></audio>"
                     if r["wav_exists"] else "<span class='small'>未生成</span>")
            t.append(
                f"<tr><td>{i}</td>"
                f"<td><code>{esc(r['display'])}</code></td>"
                f"<td>{esc(r['title'])}</td>"
                f"<td>{esc(orig_disp(r))}</td>"
                f"<td>{esc(r.get('character') or ('—' if not r.get('char_variant') else ''))}</td>"
                f"<td><code>{esc(Path(r['source']).name)}</code><div class='small'>{esc(r['source'])}</div></td>"
                f"<td style='white-space:nowrap'>{r['duration']:.2f}s</td>"
                f"<td>{audio}</td>"
                f"<td>{status}</td>"
                f"<td>{esc(r['why'])}</td></tr>"
            )
        t.append("</tbody></table>")
        return "\n".join(t)

    he.append("<h2>一、系统事件替换表（写入 HKCU\\AppEvents\\Schemes\\Apps）</h2>")
    he.append(html_table(events, include_status=True))
    he.append("<h2>二、后台触发器（打开设置 / 打开记事本 / 开始菜单 / 登录 / 关机 / 程序退出 / 窗口状态 / 自定义程序）</h2>")
    he.append(html_table(triggers, include_status=False))
    he.append("<h2>三、恢复原始音效</h2>")
    he.append("<p>在 <code>windows_sound_changer</code> 目录执行 <code>python win_sound_changer.py restore</code> 即可恢复全部原系统音效。"
              "触发器守护程序可用 <code>python settings_sound_daemon.pyw --stop</code> 停止，"
              "<code>--uninstall</code> 取消开机自启。</p>")
    he.append("</body></html>")
    html_path = REPORT_DIR / "替换表单.html"
    html_path.write_text("\n".join(he), encoding="utf-8")

    if verbose:
        print(f"[报告] 已生成:")
        print(f"    {md_path}")
        print(f"    {csv_path}")
        print(f"    {html_path}")
    return {"md": str(md_path), "csv": str(csv_path), "html": str(html_path), "rows": len(rows)}


# ----------------------------------------------------------------------------
# GUI (tkinter)
# ----------------------------------------------------------------------------
def cmd_gui(scheme: dict) -> int:
    import tkinter as tk
    from tkinter import ttk, messagebox

    root = tk.Tk()
    try:
        ico = BASE_DIR / "manager.ico"
        if ico.exists():
            root.iconbitmap(str(ico))
    except Exception:
        pass
    root.title("Windows Sound Scheme Changer · " + scheme.get("scheme_name", "Custom"))
    root.geometry("1180x680")
    root.minsize(960, 520)

    state = {"scheme": scheme, "rows": []}

    top = ttk.Frame(root, padding=(10, 8))
    top.pack(fill="x")
    title_lbl = ttk.Label(top, text=scheme.get("scheme_name", ""), font=("Segoe UI", 11, "bold"))
    title_lbl.pack(side="left")
    status_lbl = ttk.Label(top, text="", foreground="#666")
    status_lbl.pack(side="right")

    btns = ttk.Frame(root, padding=(10, 0, 10, 6))
    btns.pack(fill="x")

    cols = ("idx", "kind", "event", "title", "source", "dur", "state")
    tree = ttk.Treeview(root, columns=cols, show="headings", selectmode="browse")
    headers = {"idx": ("#", 40), "kind": ("类别", 70), "event": ("Windows 事件 / 触发器", 260),
               "title": ("中文含义", 170), "source": ("新声音（游戏音频）", 250),
               "dur": ("时长", 60), "state": ("状态", 110)}
    for c, (txt, w) in headers.items():
        tree.heading(c, text=txt)
        tree.column(c, width=w, anchor="w", stretch=(c in ("event", "source", "title")))
    vsb = ttk.Scrollbar(root, orient="vertical", command=tree.yview)
    tree.configure(yscrollcommand=vsb.set)
    tree.pack(side="left", fill="both", expand=True, padx=(10, 0), pady=(0, 6))
    vsb.pack(side="left", fill="y", pady=(0, 6))
    tree.tag_configure("applied", foreground="#1b7f3b")
    tree.tag_configure("notapplied", foreground="#888")

    detail = ttk.Label(root, text="选中一行查看说明；双击试听转换后的 WAV。", foreground="#555", padding=(10, 4))
    detail.pack(fill="x", side="bottom")

    def refresh(keep_selection=True):
        rows = collect_status(scheme)
        state["rows"] = rows
        sel = tree.selection()
        sel_key = tree.item(sel[0], "values")[2] if sel else None
        tree.delete(*tree.get_children())
        for i, r in enumerate(rows, 1):
            if r["kind"] == "系统事件":
                st = "✅ 已应用" if r["applied"] else "⬜ 未应用"
                tag = "applied" if r["applied"] else "notapplied"
            else:
                st = "后台触发器" if r["wav_exists"] else "未准备"
                tag = "applied" if r["wav_exists"] else ""
            tree.insert("", "end", iid=str(i - 1), values=(
                i, r["kind"], r["display"], r["title"], Path(r["source"]).name,
                f"{r['duration']:.2f}s", st), tags=(tag,))
        ev = [r for r in rows if r["kind"] == "系统事件"]
        applied = sum(1 for r in ev if r["applied"])
        status_lbl.config(text=f"系统事件已应用 {applied}/{len(ev)} ｜ 原始备份: {'有' if BASELINE_BACKUP.exists() else '无'}")
        if keep_selection and sel_key:
            for i, r in enumerate(rows):
                if r["display"] == sel_key:
                    tree.selection_set(str(i))
                    break

    def run_bg(fn, label, done_msg):
        btns_state(False)

        def worker():
            try:
                res = fn()
                root.after(0, lambda: finished(True, res))
            except Exception as ex:  # noqa
                root.after(0, lambda ex=ex: finished(False, ex))

        def finished(ok, res):
            btns_state(True)
            refresh()
            if ok:
                msg = done_msg(res) if callable(done_msg) else done_msg
                detail.config(text=msg)
                if callable(done_msg):
                    messagebox.showinfo("完成", msg, parent=root)
            else:
                messagebox.showerror("出错", str(res), parent=root)

        import threading
        threading.Thread(target=worker, daemon=True).start()

    def btns_state(enabled):
        for b in (btn_prepare, btn_apply, btn_restore, btn_report):
            b.config(state="normal" if enabled else "disabled")

    def do_prepare():
        run_bg(lambda: prepare(scheme, verbose=False), "准备中",
               lambda res: f"WAV 准备完成：转换 {res['converted']} 个，跳过 {res['skipped']} 个（共 {res['total']} 个）")

    def do_apply():
        if not messagebox.askyesno("确认应用",
                                   "将把 Windows 系统事件音效替换为本方案。\n"
                                   "修改仅作用于当前用户注册表，首次应用会自动备份原始设置。\n\n继续？",
                                   parent=root):
            return
        run_bg(lambda: apply_scheme(scheme, verbose=False), "应用中",
               lambda res: f"已应用 {res['applied']} 个系统事件音效。原始备份：{res['baseline']}")

    def do_restore():
        if not BASELINE_BACKUP.exists():
            messagebox.showwarning("无备份", "尚无原始备份（还没有应用过方案）。", parent=root)
            return
        if not messagebox.askyesno("确认恢复", "将恢复原始 Windows 声音设置（不影响触发器守护程序）。继续？", parent=root):
            return
        run_bg(lambda: restore_scheme(verbose=False), "恢复中",
               lambda res: f"已恢复 {res['restored']} 个事件的原始音效")

    def do_report():
        run_bg(lambda: generate_report(scheme, verbose=False), "生成表单",
               lambda res: f"替换表单已生成:\n{res['md']}\n{res['csv']}\n{res['html']}")

    def play_selected(event=None):
        sel = tree.selection()
        if not sel:
            return
        r = state["rows"][int(sel[0])]
        if not r["wav_exists"]:
            detail.config(text="还没有生成 WAV，请先点“准备 WAV”。")
            return
        try:
            import winsound
            winsound.PlaySound(str(r["wav"]), winsound.SND_FILENAME | winsound.SND_ASYNC | winsound.SND_NODEFAULT)
        except Exception as ex:
            detail.config(text=f"播放失败: {ex}")

    def on_select(event=None):
        sel = tree.selection()
        if not sel:
            return
        r = state["rows"][int(sel[0])]
        detail.config(text=f"{r['display']}  ←  {r['source']} ｜ {r['why']}")

    btn_prepare = ttk.Button(btns, text="1. 准备 WAV（转换音频）", command=do_prepare)
    btn_apply = ttk.Button(btns, text="2. 应用到系统（自动备份）", command=do_apply)
    btn_restore = ttk.Button(btns, text="3. 恢复原始设置", command=do_restore)
    btn_report = ttk.Button(btns, text="4. 生成替换表单", command=do_report)
    for b in (btn_prepare, btn_apply, btn_restore, btn_report):
        b.pack(side="left", padx=(0, 6))
    ttk.Button(btns, text="🔄 刷新状态", command=refresh).pack(side="right")

    tree.bind("<<TreeviewSelect>>", on_select)
    tree.bind("<Double-1>", play_selected)

    refresh()
    root.mainloop()
    return 0


# ----------------------------------------------------------------------------
# main
# ----------------------------------------------------------------------------
def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Windows Sound Scheme Changer — 替换 Windows 系统音效")
    ap.add_argument("command", choices=["prepare", "backup", "apply", "restore", "status", "report", "gui"])
    ap.add_argument("--scheme", default=str(SCHEME_DEFAULT), help="方案 JSON 文件路径")
    ap.add_argument("--force", action="store_true", help="强制重新转换所有 WAV")
    ap.add_argument("--backup", default=None, help="restore 时指定备份文件")
    args = ap.parse_args(argv)
    scheme = load_scheme(args.scheme)

    if args.command == "prepare":
        r = prepare(scheme, force=args.force)
        return 1 if r["missing"] else 0
    if args.command == "backup":
        p = create_backup(scheme, BASELINE_BACKUP)
        print(f"[备份] 已保存当前设置到 {p}")
        return 0
    if args.command == "apply":
        apply_scheme(scheme)
        return 0
    if args.command == "restore":
        restore_scheme(args.backup)
        return 0
    if args.command == "status":
        return cmd_status(scheme)
    if args.command == "report":
        generate_report(scheme)
        return 0
    if args.command == "gui":
        return cmd_gui(scheme)
    return 0


if __name__ == "__main__":
    sys.exit(main())
