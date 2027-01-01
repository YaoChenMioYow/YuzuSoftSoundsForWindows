#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
千恋＊万花 · Windows 系统音效管理器
====================================
一个角色选择器：10 名角色（芦花 / 芳乃 / 茉子 / 丛雨 / 蕾娜 / 小春 / 三叶 /
廉太郎 / 玄十郎 / 安晴）+ 随机角色模式。

原理
----
- 方案模板 scheme_template.json 里，角色语音用 {char} 占位（如 voice/{char}_system.ogg）。
- 本程序把模板“渲染”成 scheme_map.json，再调用 win_sound_changer 转码 + 写注册表。
- 所有角色 × 所有标签的 WAV 在首次“应用”时一次性预转好（voice__<char>__<tag>.wav），
  之后切换角色只是改注册表指向，瞬间完成。
- 随机模式：
    * 守护程序自己播放的触发音（打开设置 / 记事本 / Win 键 / 自定义程序）→ 每次播放真正随机
    * 注册表事件（登录 / 注销 / UAC 等，由 Windows 自己播放）→ 守护程序每隔 N 秒
      轮换注册表指向，从而不同时刻听到不同角色（间隔可在界面里调）
- 自定义触发器：打开某个程序（按进程名）时播放一条语音——要么是已启用的角色语音标签（如 Code.exe → text，
  角色跟随当前设置），要么是用户自己的语音文件（ogg / mp3 / mov 等，复制到 custom_sounds/，ffmpeg 转成 WAV）。
  保存在 manager_state.json 的 custom_triggers，渲染成 type=process 的触发器交给守护程序。

用法
----
    python sound_manager.pyw                       # 打开图形界面
    python sound_manager.pyw set roka              # 切换到芦花
    python sound_manager.pyw set random --interval 30
    python sound_manager.pyw shuffle               # 随机模式重新洗牌
    python sound_manager.pyw status
    python sound_manager.pyw list
    python sound_manager.pyw tags                  # 自定义触发器可选的语音标签
    python sound_manager.pyw trigger list | add Code.exe text --note "VS Code" | add Steam.exe D:/Sfx/hello.mp3 | remove/enable/disable Code.exe
    python sound_manager.pyw daemon start|stop|restart|autostart|unautostart
"""
from __future__ import annotations

import argparse
import hashlib
import importlib.util
import json
import os
import random
import re
import shutil
import subprocess
import sys
import threading
import time
from pathlib import Path

BASE_DIR = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE_DIR))
import win_sound_changer as wsc  # noqa: E402

TEMPLATE = BASE_DIR / "scheme_template.json"
SCHEME = BASE_DIR / "scheme_map.json"
STATE = BASE_DIR / "manager_state.json"
CUSTOM_DIR = BASE_DIR / "custom_sounds"     # 用户自己的语音文件（自定义触发器用）

CHARACTERS = [
    ("roka", "芦花"), ("yoshino", "芳乃"), ("mako", "茉子"), ("murasame", "丛雨"),
    ("lena", "蕾娜"), ("koharu", "小春"), ("mizuha", "三叶"), ("rentarou", "廉太郎"),
    ("genjurou", "玄十郎"), ("yasuharu", "安晴"),
]
CHAR_NAME = dict(CHARACTERS)
CHAR_IDS = [c for c, _ in CHARACTERS]


def _load_daemon_module():
    spec = importlib.util.spec_from_file_location("settings_sound_daemon", BASE_DIR / "settings_sound_daemon.pyw")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


# ----------------------------------------------------------------------------
# 渲染 / 应用
# ----------------------------------------------------------------------------
def load_template() -> dict:
    return json.loads(TEMPLATE.read_text(encoding="utf-8"))


# 语音标签的中文说明（来自游戏 sysse.ini 的 sysvo.format.* 定义）
TAG_DESC = {
    "system": "系统设置页", "text": "文本设置页", "senren": "标题画面", "yuzu": "品牌开场",
    "load": "读取存档", "save": "保存存档", "goodbye": "游戏结束时", "end": "退出确认",
    "dialog": "确认对话框", "backlog": "回顾日志", "jump": "跳转确认", "reset": "初始化确认",
    "extra": "额外模式", "after": "后日谈", "window": "窗口设置", "game": "游戏设置",
    "sound": "声音设置", "mouse": "鼠标手势", "shortcut": "快捷键", "voice": "收藏语音",
    "tittle": "标题",
}


def enabled_tags() -> list[str]:
    """当前方案里已启用（会被转码、有 WAV）的语音标签。自定义触发器只能从中选。"""
    tpl = load_template()
    seen = []
    for sec in ("events", "triggers"):
        for it in tpl[sec]:
            t = it.get("tag")
            if it.get("char_variant") and t and t not in seen:
                seen.append(t)
    return sorted(seen)


def tag_option(tag: str) -> str:
    """下拉框显示文本：'text — 文本设置页'"""
    return f"{tag} — {TAG_DESC.get(tag, '')}".rstrip(" —")


def tag_from_option(opt: str) -> str:
    return opt.split(" — ")[0].strip().lower()


# 自定义语音文件：ffmpeg 能解码的常见音频 / 视频容器（取其音轨）
AUDIO_EXT = {".ogg", ".opus", ".mp3", ".wav", ".flac", ".m4a", ".aac", ".mp4", ".mov", ".mkv", ".wma", ".aiff", ".aif", ".ape"}
AUDIO_FILETYPES = [
    ("音频 / 视频文件", "*.ogg *.opus *.mp3 *.wav *.flac *.m4a *.aac *.mp4 *.mov *.mkv *.wma *.aiff *.aif *.ape"),
    ("所有文件", "*.*"),
]


def custom_file_wav_name(fname: str) -> str:
    """自定义语音文件对应的 WAV 名（按文件名生成，与程序无关）：custom__<名字>_<hash>.wav"""
    safe = re.sub(r"[^A-Za-z0-9_-]+", "_", Path(fname).stem)[:40].strip("_") or "custom"
    return f"custom__{safe}_{hashlib.md5(fname.encode('utf-8')).hexdigest()[:6]}.wav"


def ensure_custom_wav(fname: str) -> Path:
    """把 custom_sounds/<fname> 转成 wav_cache 里的 WAV（已存在且较新则跳过）。失败抛 RuntimeError。"""
    src = CUSTOM_DIR / fname
    if not src.exists():
        raise FileNotFoundError(f"自定义语音文件不存在：{src}")
    dst = wsc.WAV_DIR / custom_file_wav_name(fname)
    try:
        wsc.convert_one(wsc.find_ffmpeg(), src, dst, wsc.DEFAULT_CONVERT, force=False)
    except Exception:
        try:
            dst.unlink()          # 不留半截文件
        except OSError:
            pass
        raise
    return dst


def import_custom_file(src) -> tuple[str, bool]:
    """把用户选的语音文件复制进 custom_sounds/，并立刻转一次确认 ffmpeg 能解码。
    返回 (custom_sounds/ 里的文件名, 是否是新复制的)。失败抛 ValueError。"""
    src = Path(src)
    if not src.exists():
        raise ValueError(f"文件不存在：{src}")
    if src.suffix.lower() not in AUDIO_EXT:
        raise ValueError(f"不支持的格式 {src.suffix}，支持：{' '.join(sorted(AUDIO_EXT))}")
    CUSTOM_DIR.mkdir(parents=True, exist_ok=True)
    dst = CUSTOM_DIR / src.name
    was_copied = False
    if dst.resolve() != src.resolve():
        if dst.exists() and dst.stat().st_size != src.stat().st_size:
            i = 2                                   # 同名但内容不同 → 加序号
            while (CUSTOM_DIR / f"{src.stem}-{i}{src.suffix}").exists():
                i += 1
            dst = CUSTOM_DIR / f"{src.stem}-{i}{src.suffix}"
        if not dst.exists():
            shutil.copy2(src, dst)
            was_copied = True
    try:
        ensure_custom_wav(dst.name)
    except Exception as ex:
        if was_copied:
            try:
                dst.unlink()
            except OSError:
                pass
        raise ValueError(f"ffmpeg 无法解码 {src.name}（{str(ex).strip().splitlines()[-1] if str(ex).strip() else ex}）")
    return dst.name, was_copied


def custom_wav_cleanup(fname: str) -> None:
    """删除自定义语音文件转出的 WAV（文件不再使用时）。"""
    try:
        (wsc.WAV_DIR / custom_file_wav_name(fname)).unlink()
    except OSError:
        pass


def normalize_exe(exe: str) -> str:
    """用户输入 → 进程名：去路径、小写、缺 .exe 则补上。"""
    exe = (exe or "").strip().replace("/", "\\")
    exe = exe.split("\\")[-1].strip().strip('"').lower()
    if exe and "." not in exe:
        exe += ".exe"
    return exe


def normalize_custom_triggers(items) -> list[dict]:
    """校验自定义触发器：exe 合法；语音要么是已启用的 tag，要么是 custom_sounds/ 里的文件（只记文件名）；
    同一程序只保留一条。"""
    tags = set(enabled_tags())
    out, seen = [], set()
    for it in items or []:
        if not isinstance(it, dict):
            continue
        exe = normalize_exe(it.get("exe", ""))
        if not exe or exe in seen:
            continue
        note = (it.get("note") or "").strip()
        enabled = bool(it.get("enabled", True))
        fname = wsc.path_basename(it.get("file") or "").strip()
        if fname:
            seen.add(exe)
            out.append({"id": f"custom:{exe}", "exe": exe, "file": fname, "enabled": enabled, "note": note})
            continue
        tag = (it.get("tag") or "").strip().lower()
        if tag not in tags:
            continue
        seen.add(exe)
        out.append({"id": f"custom:{exe}", "exe": exe, "tag": tag, "enabled": enabled, "note": note})
    return out


def state_custom_triggers() -> list[dict]:
    return normalize_custom_triggers(load_state().get("custom_triggers"))


def write_state_custom_triggers(items) -> None:
    st = load_state()
    st["custom_triggers"] = normalize_custom_triggers(items)
    STATE.write_text(json.dumps(st, ensure_ascii=False, indent=2), encoding="utf-8")


def scheme_custom_triggers(sch: dict) -> list[dict]:
    """从已渲染的方案里提取自定义触发器（与 state_custom_triggers() 同构，便于比较是否已应用）。"""
    out = []
    for t in sch.get("triggers", []):
        if t.get("custom"):
            d = {"id": t.get("id"), "exe": (t.get("match") or "").lower(),
                 "enabled": t.get("enabled", True), "note": t.get("note") or ""}
            if t.get("file"):
                d["file"] = t["file"]
            else:
                d["tag"] = (t.get("tag") or "").lower()
            out.append(d)
    return out


def render(mode: str, character: str | None, rotate_interval: int = 30,
           assignments: dict | None = None, seed: int | None = None, pool=None,
           custom: list | None = None) -> dict:
    """把模板渲染成具体方案。mode='fixed' 用指定角色；mode='random' 每个语音事件从随机池里随机分配。
    custom=None 时从 manager_state.json 读取自定义触发器（打开某程序播放某语音标签）。"""
    tpl = load_template()
    rng = random.Random(seed)
    pool = normalize_pool(pool)
    choices = pool_choices(pool)
    custom = state_custom_triggers() if custom is None else normalize_custom_triggers(custom)
    custom_items = []
    for c in custom:
        name = c["note"] or c["exe"]
        if c.get("file"):
            # 用户自己的语音文件：源文件是绝对路径，WAV 按文件名生成；与角色无关
            custom_items.append({
                "id": c["id"], "type": "process", "match": c["exe"], "special": None,
                "title_zh": f"打开 {name}", "source": str(CUSTOM_DIR / c["file"]),
                "tag": "", "char_variant": False, "custom": True, "enabled": c["enabled"],
                "note": c["note"], "file": c["file"], "wav_name": custom_file_wav_name(c["file"]),
                "why": f"自定义触发器：前台窗口进入 {c['exe']} 时，播放自定义语音文件 {c['file']}（与角色无关）",
            })
            continue
        custom_items.append({
            "id": c["id"], "type": "process", "match": c["exe"], "special": None,
            "title_zh": f"打开 {name}", "source": f"voice/{{char}}_{c['tag']}.ogg",
            "tag": c["tag"], "char_variant": True, "custom": True, "enabled": c["enabled"],
            "note": c["note"],
            "why": f"自定义触发器：前台窗口进入 {c['exe']} 时，播放当前角色的 {c['tag']} 语音（{TAG_DESC.get(c['tag'], '')}）",
        })
    out = {k: v for k, v in tpl.items() if k not in ("events", "triggers", "scheme_name_template")}
    display = "随机角色" if mode == "random" else CHAR_NAME.get(character or "", character)
    out["scheme_name"] = tpl.get("scheme_name_template", "千恋＊万花 · {char_name} Windows 系统音效方案").format(char_name=display)
    out["mode"] = mode
    out["character"] = character if mode == "fixed" else None
    out["characters"] = CHAR_IDS
    out["random_rotate_interval"] = int(rotate_interval) if mode == "random" else 0
    out["random_pool"] = pool if mode == "random" else []      # 空列表 = 全部角色
    for section in ("events", "triggers"):
        items = []
        source_list = tpl[section] + (custom_items if section == "triggers" else [])
        for raw in source_list:
            item = dict(raw)
            if item.get("char_variant"):
                ident = item.get("key") or item.get("id")
                if mode == "fixed":
                    c = character
                else:
                    c = (assignments or {}).get(ident) or rng.choice(choices)
                item["source"] = item["source"].replace("{char}", c)
                item["character"] = c
                item["wav_name"] = wsc.voice_variant_wav_name(c, item["tag"])
                item["why"] = item["why"].replace("{char_name}", CHAR_NAME.get(c, c))
            items.append(item)
        out[section] = items
    return out


def normalize_pool(pool) -> list[str]:
    """校验随机池：去重、按 CHARACTERS 顺序排列、忽略非法 id。空列表 = 全部角色。"""
    if not pool:
        return []
    if isinstance(pool, str):
        pool = [x.strip() for x in pool.replace("，", ",").split(",") if x.strip()]
    wanted = {str(x).strip().lower() for x in pool}
    return [cid for cid in CHAR_IDS if cid in wanted]


def pool_choices(pool) -> list[str]:
    """实际参与随机的角色列表：池为空则回退到全部角色。"""
    return list(pool) if pool else list(CHAR_IDS)


def pool_label(pool) -> str:
    pool = normalize_pool(pool)
    if not pool:
        return f"全部 {len(CHAR_IDS)} 名角色（池为空）"
    return "、".join(CHAR_NAME.get(c, c) for c in pool) + f"（{len(pool)} 人）"


def current_scheme() -> dict:
    return json.loads(SCHEME.read_text(encoding="utf-8")) if SCHEME.exists() else {}


def save_state(mode: str, character: str | None, rotate_interval: int, pool=None,
               custom: list | None = None) -> None:
    custom = state_custom_triggers() if custom is None else normalize_custom_triggers(custom)
    STATE.write_text(json.dumps({
        "mode": mode, "character": character, "rotate_interval": rotate_interval,
        "random_pool": normalize_pool(pool),
        "custom_triggers": custom,
        "updated_at": time.strftime("%Y-%m-%d %H:%M:%S"),
    }, ensure_ascii=False, indent=2), encoding="utf-8")


def load_state() -> dict:
    if STATE.exists():
        try:
            return json.loads(STATE.read_text(encoding="utf-8"))
        except Exception:
            pass
    sch = current_scheme()
    return {"mode": sch.get("mode", "fixed"), "character": sch.get("character") or "roka",
            "rotate_interval": sch.get("random_rotate_interval", 30),
            "random_pool": normalize_pool(sch.get("random_pool"))}


def apply_mode(mode: str, character: str | None = None, rotate_interval: int = 30,
               assignments: dict | None = None, verbose: bool = True, pool=None) -> dict:
    """渲染 → 写 scheme_map.json → 转码 → 写注册表。返回统计信息。"""
    character = character or load_state().get("character") or "roka"
    if mode == "fixed" and character not in CHAR_IDS:
        raise SystemExit(f"[错误] 未知角色 '{character}'，可选：{', '.join(CHAR_IDS)} 或 random")
    pool = normalize_pool(pool)
    scheme = render(mode, character, rotate_interval, assignments, pool=pool)
    # 原子写入，避免守护程序读到半截文件
    tmp = SCHEME.with_suffix(".json.tmp")
    tmp.write_text(json.dumps(scheme, ensure_ascii=False, indent=2), encoding="utf-8")
    os.replace(tmp, SCHEME)
    # 运行期字段（不写入文件）
    scheme["_path"] = str(SCHEME)
    scheme["_audio_root"] = wsc.WORKSPACE / "extracted_audio"
    prep = wsc.prepare(scheme, verbose=verbose)
    res = wsc.apply_scheme(scheme, verbose=verbose, no_prepare=True)
    save_state(mode, character, rotate_interval, pool)
    try:                        # 登录音助手配置：候选 WAV 跟随当前角色 / 随机池
        _load_daemon_module().write_logon_chime_ini(scheme)
    except Exception as ex:
        print(f"[管理器] 警告：写 logon_chime.ini 失败: {ex}")
    if verbose:
        if mode == "random":
            print(f"[管理器] 已切换到随机角色模式（随机池：{pool_label(pool)}；注册表每 {rotate_interval}s 轮换；触发器每次播放随机）")
        else:
            print(f"[管理器] 已切换到角色 {CHAR_NAME.get(character, character)} ({character})")
        if prep.get("missing"):
            print(f"[管理器] 警告：{len(prep['missing'])} 个源文件缺失")
        for key, src, err in prep.get("failed", []):
            print(f"[管理器] 警告：{key} 的自定义语音无法解码，已跳过：{src}")
            print(f"          {err}")
    return {"prepared": prep, "applied": res, "mode": mode, "character": character}


# ----------------------------------------------------------------------------
# 守护程序控制
# ----------------------------------------------------------------------------
def daemon_running() -> bool:
    try:
        return bool(_load_daemon_module().is_running())
    except Exception:
        return False


_AUTOSTART_CACHE = (0.0, "")


def autostart_text() -> str:
    """自启方式（计划任务 / HKCU Run / 未设置），结果缓存 10 秒：schtasks 查询较慢，而状态栏刷新很频繁。"""
    global _AUTOSTART_CACHE
    if time.time() - _AUTOSTART_CACHE[0] < 10:
        return _AUTOSTART_CACHE[1]
    try:
        txt = _load_daemon_module().autostart_status()
    except Exception:
        txt = "未知"
    _AUTOSTART_CACHE = (time.time(), txt)
    return txt


def start_daemon() -> bool:
    """启用计划任务（看门狗保活），并直接拉起 pythonw 守护程序。
    不通过 schtasks /run：任务动作是登录音助手 YuzuLogonChime.exe，手动启动没必要多拉一个助手进程。"""
    try:
        dm = _load_daemon_module()
        if dm.task_installed():
            dm.enable_task(True)
        cmd = dm.autostart_command()
        DETACHED_PROCESS, CREATE_NO_WINDOW = 0x00000008, 0x00000200
        subprocess.Popen(cmd, creationflags=DETACHED_PROCESS | CREATE_NO_WINDOW,
                         cwd=str(BASE_DIR), close_fds=True)
        for _ in range(20):
            time.sleep(0.25)
            if daemon_running():
                return True
        return daemon_running()
    except Exception as ex:
        print(f"[守护] 启动失败: {ex}")
        return False


def stop_daemon() -> bool:
    try:
        return _load_daemon_module().stop_running()
    except Exception as ex:
        print(f"[守护] 停止失败: {ex}")
        return False


def restart_daemon() -> bool:
    stop_daemon()
    time.sleep(0.6)
    return start_daemon()


# ----------------------------------------------------------------------------
# 状态文本
# ----------------------------------------------------------------------------
def status_text() -> str:
    sch = current_scheme()
    rows = wsc.collect_status({**sch, "_audio_root": wsc.WORKSPACE / "extracted_audio"})
    ev = [r for r in rows if r["kind"] == "系统事件"]
    applied = sum(1 for r in ev if r["applied"])
    if sch.get("mode") == "random":
        pool = normalize_pool(sch.get("random_pool"))
        who = f"随机角色（池：{len(pool) or len(CHAR_IDS)} 人，每 {sch.get('random_rotate_interval', 30)}s 轮换）"
    else:
        c = sch.get("character", "?")
        who = f"{CHAR_NAME.get(c, c)} ({c})"
    return (f"当前：{who} ｜ 系统事件已应用 {applied}/{len(ev)} ｜ "
            f"守护程序：{'运行中' if daemon_running() else '未运行'}（自启：{autostart_text()}）")


# ----------------------------------------------------------------------------
# GUI 配色与样式
# ----------------------------------------------------------------------------
FONT = "Microsoft YaHei UI"
C = {
    "bg": "#F4F1F3", "card": "#FFFFFF", "border": "#E6DEE3", "text": "#2D2A2E", "muted": "#8B8389",
    "primary": "#D8436F", "primary_dark": "#B9325A", "primary_soft": "#FFF0F5",
    "head1": "#E25A82", "head2": "#9B2750",           # 标题栏渐变
    "col": "#7A6670", "heading": "#F3EBEF", "row_alt": "#FAF7F9",
    "silent": "#A9A1A7", "random": "#8E24AA",
}


def _mix(a: str, b: str, t: float) -> str:
    """两个 #rrggbb 颜色按 t 线性插值。"""
    ca = [int(a[i:i + 2], 16) for i in (1, 3, 5)]
    cb = [int(b[i:i + 2], 16) for i in (1, 3, 5)]
    return "#%02x%02x%02x" % tuple(int(round(ca[i] + (cb[i] - ca[i]) * t)) for i in range(3))


def apply_style(style) -> None:
    """扁平化配色：clam 主题 + 千恋粉主色 + 白卡片。"""
    try:
        style.theme_use("clam")
    except Exception:
        pass
    style.configure(".", font=(FONT, 9), background=C["bg"], foreground=C["text"])
    style.configure("TFrame", background=C["bg"])
    style.configure("Card.TFrame", background=C["card"])
    style.configure("TLabel", background=C["bg"], foreground=C["text"])
    style.configure("Card.TLabel", background=C["card"], foreground=C["text"])
    style.configure("Section.TLabel", font=(FONT, 10, "bold"), background=C["card"], foreground=C["text"])
    style.configure("Col.TLabel", font=(FONT, 8, "bold"), background=C["card"], foreground=C["col"])
    style.configure("Hint.TLabel", foreground=C["muted"], background=C["bg"], font=(FONT, 8))
    style.configure("CardHint.TLabel", foreground=C["muted"], background=C["card"], font=(FONT, 8))
    style.configure("TRadiobutton", background=C["card"], font=(FONT, 10), focuscolor=C["card"], padding=(0, 1))
    style.map("TRadiobutton", background=[("active", C["card"])], foreground=[("active", C["primary_dark"])])
    style.configure("TCheckbutton", background=C["card"], focuscolor=C["card"])
    style.map("TCheckbutton", background=[("active", C["card"])])
    for st in ("TRadiobutton", "TCheckbutton"):      # clam 的指示器：白底细边，选中用主色
        try:
            style.configure(st, upperbordercolor="#D5C9CF", lowerbordercolor="#D5C9CF",
                             indicatorbackground="#FFFFFF", indicatorforeground=C["primary"])
            style.map(st, indicatorbackground=[("disabled", "#F1EDEF")], indicatorforeground=[("disabled", "#B4ACB1")])
        except Exception:
            pass
    style.configure("TButton", font=(FONT, 9), padding=(12, 6), background=C["card"], foreground=C["text"],
                    borderwidth=1, bordercolor=C["border"], lightcolor=C["card"], darkcolor=C["card"],
                    focuscolor=C["bg"], relief="flat")
    style.map("TButton", background=[("disabled", "#F1EDEF"), ("active", "#F6EEF2")],
              foreground=[("disabled", "#B4ACB1"), ("active", C["primary_dark"])],
              bordercolor=[("disabled", C["border"]), ("active", "#EBC7D3")],
              lightcolor=[("active", "#F6EEF2")], darkcolor=[("active", "#F6EEF2")])
    style.configure("Small.TButton", font=(FONT, 8), padding=(9, 4))
    style.configure("Soft.TButton", background=C["primary_soft"], foreground=C["primary_dark"],
                    bordercolor="#F3C9D6", lightcolor=C["primary_soft"], darkcolor=C["primary_soft"])
    style.map("Soft.TButton", background=[("active", "#FBE3EB")], lightcolor=[("active", "#FBE3EB")],
              darkcolor=[("active", "#FBE3EB")], foreground=[("active", C["primary_dark"])])
    style.configure("Primary.TButton", font=(FONT, 10, "bold"), padding=(18, 8), background=C["primary"],
                    foreground="#FFFFFF", bordercolor=C["primary"], lightcolor=C["primary"],
                    darkcolor=C["primary"], focuscolor=C["bg"])
    style.map("Primary.TButton", background=[("disabled", "#EBB9C8"), ("active", C["primary_dark"])],
              foreground=[("disabled", "#FBE9EF")],
              bordercolor=[("disabled", "#EBB9C8"), ("active", C["primary_dark"])],
              lightcolor=[("disabled", "#EBB9C8"), ("active", C["primary_dark"])],
              darkcolor=[("disabled", "#EBB9C8"), ("active", C["primary_dark"])])
    style.configure("Treeview", background=C["card"], fieldbackground=C["card"], foreground=C["text"],
                    rowheight=28, borderwidth=0, relief="flat", font=(FONT, 9))
    style.map("Treeview", background=[("selected", C["primary_soft"])], foreground=[("selected", C["text"])])
    style.configure("Treeview.Heading", background=C["heading"], foreground="#6E5A64", font=(FONT, 9, "bold"),
                    relief="flat", borderwidth=0, padding=(8, 7), lightcolor=C["heading"], darkcolor=C["heading"])
    style.map("Treeview.Heading", background=[("active", "#EBDDE3")], lightcolor=[("active", "#EBDDE3")],
              darkcolor=[("active", "#EBDDE3")])
    style.configure("TEntry", padding=5, fieldbackground=C["card"], foreground=C["text"], bordercolor=C["border"],
                    lightcolor=C["card"], darkcolor=C["card"], insertcolor=C["text"])
    style.map("TEntry", bordercolor=[("focus", C["primary"])], lightcolor=[("focus", C["primary"])],
              darkcolor=[("focus", C["primary"])])
    style.configure("TCombobox", padding=5, arrowsize=14, background=C["card"], fieldbackground=C["card"],
                    foreground=C["text"], bordercolor=C["border"], lightcolor=C["card"], darkcolor=C["card"],
                    arrowcolor=C["muted"])
    style.map("TCombobox", fieldbackground=[("readonly", C["card"]), ("disabled", "#F1EDEF")],
              foreground=[("disabled", "#B4ACB1")], bordercolor=[("focus", C["primary"])],
              lightcolor=[("focus", C["primary"])], darkcolor=[("focus", C["primary"])],
              arrowcolor=[("focus", C["primary"])])
    style.configure("TSpinbox", padding=(4, 4), arrowsize=12, fieldbackground=C["card"], bordercolor=C["border"],
                    lightcolor=C["card"], darkcolor=C["card"], arrowcolor=C["muted"])
    for name in ("Vertical.TScrollbar", "Horizontal.TScrollbar"):
        style.configure(name, background="#D5C9CF", troughcolor=C["card"], bordercolor=C["card"],
                        lightcolor=C["card"], darkcolor=C["card"], arrowsize=12)
        style.map(name, background=[("active", "#C4B5BC")], lightcolor=[("active", "#C4B5BC")],
                  darkcolor=[("active", "#C4B5BC")])
    for opt, val in (("font", (FONT, 9)), ("background", C["card"]), ("foreground", C["text"]),
                     ("selectBackground", C["primary_soft"]), ("selectForeground", C["text"]), ("relief", "flat")):
        style.master.option_add(f"*TCombobox*Listbox.{opt}", val)


def set_window_icon(window) -> None:
    """窗口 / 对话框的标题栏与任务栏图标：原创的 manager.ico（没有就跳过）。"""
    ico = BASE_DIR / "manager.ico"
    try:
        if ico.exists():
            window.iconbitmap(str(ico))
    except Exception:
        pass


def run_gui() -> int:
    import tkinter as tk
    from tkinter import ttk, messagebox

    root = tk.Tk()
    root.title("千恋＊万花 · Windows 系统音效管理器")
    root.geometry("1200x800")
    root.minsize(1000, 700)
    root.configure(bg=C["bg"])
    set_window_icon(root)

    style = ttk.Style(root)
    apply_style(style)

    state = {
        "sel": tk.StringVar(value="roka"),      # 'random' 或角色 id（单选，只用一个变量）
        "interval": tk.StringVar(value="30"),
        "pool_vars": {},                        # 角色 id -> BooleanVar（是否在随机池里）
        "busy": False,
        "rows": [],
        "status": "",
    }
    st = load_state()
    state["sel"].set("random" if st.get("mode") == "random" else (st.get("character") or "roka"))
    state["interval"].set(str(st.get("rotate_interval", 30)))
    init_pool = set(normalize_pool(st.get("random_pool")))

    # ---------- 顶部：渐变标题栏 ----------
    header = tk.Canvas(root, height=88, bg=C["head2"], highlightthickness=0, bd=0)
    header.pack(fill="x")
    header_items = {}

    def draw_header(w=None, h=None):
        w = int(w or header.winfo_width())
        h = int(h or header.winfo_height())
        if w < 2:
            return
        header.delete("all")
        x = 0
        while x <= w:
            header.create_line(x, 0, x, h, fill=_mix(C["head1"], C["head2"], x / max(1, w)), width=4)
            x += 4
        # 右侧装饰：比渐变略亮的两个圆（边缘超出画布），保持文字对比度
        for cx, cy, r, t in ((w - 70, 4, 125, 0.07), (w - 262, 106, 72, 0.05)):
            header.create_oval(cx - r, cy - r, cx + r, cy + r, fill=_mix(C["head2"], "#FFFFFF", t), outline="")
        header.create_text(26, 32, anchor="w", fill="#FFFFFF", font=(FONT, 15, "bold"),
                           text="千恋＊万花 · Windows 系统音效管理器")
        header.create_text(26, 62, anchor="w", fill="#FBD6E1", font=(FONT, 8),
                           text="Senren＊Banka system voices for Windows   ·   角色切换 / 随机池 / 自定义程序语音")
        header_items["status"] = header.create_text(w - 26, 46, anchor="e", fill="#FDEDF2", font=(FONT, 9),
                                                     text=state.get("status", ""))

    class _CanvasText:
        """给画布上的状态文字一个像 Label 的 configure(text=...) 接口（重绘后项目号会变，按名字取）"""

        def configure(self, **kw):
            if "text" in kw:
                state["status"] = kw["text"]
            if "text" in kw and header_items.get("status") is not None:
                header.itemconfigure(header_items["status"], text=state["status"])

    header.bind("<Configure>", lambda e: draw_header(e.width, e.height))
    draw_header(1200, 88)
    status_lbl = _CanvasText()

    # 底部提示先于主体 pack，保证它总能拿到需要的高度
    hint = ttk.Label(root, text="", style="Hint.TLabel", padding=(18, 0, 18, 10))
    hint.pack(fill="x", side="bottom")

    # ---------- 主体 ----------
    body = tk.Frame(root, bg=C["bg"], padx=16, pady=14)
    body.pack(fill="both", expand=True)

    def card(parent, padding=14):
        """白底 + 细边框的卡片；返回 (卡片, 内部 ttk.Frame)。"""
        f = tk.Frame(parent, bg=C["card"], highlightbackground=C["border"], highlightthickness=1, bd=0)
        inner = ttk.Frame(f, style="Card.TFrame", padding=padding)
        inner.pack(fill="both", expand=True)
        return f, inner

    def hsep(parent):
        tk.Frame(parent, bg=C["border"], height=1, bd=0, highlightthickness=0).pack(fill="x", pady=10)

    # 左：角色选择
    left, left_in = card(body, padding=(14, 12))
    left.pack(side="left", fill="y", padx=(0, 14))
    ttk.Label(left_in, text="角色选择", style="Section.TLabel").pack(anchor="w")
    ttk.Label(left_in, text="单选一名角色，或使用随机模式", style="CardHint.TLabel").pack(anchor="w", pady=(2, 10))

    chars_box = ttk.Frame(left_in, style="Card.TFrame")
    chars_box.pack(fill="x")
    ttk.Radiobutton(chars_box, text="🎲  随机角色", value="random",
                    variable=state["sel"], command=lambda: on_change()).grid(row=0, column=0, columnspan=2, sticky="w", pady=(0, 1))
    ttk.Label(chars_box, text="从右侧打勾的随机池里随机", style="CardHint.TLabel").grid(row=1, column=0, columnspan=2, sticky="w", padx=(22, 0), pady=(0, 10))
    ttk.Label(chars_box, text="固定角色（单选）", style="Col.TLabel").grid(row=2, column=0, columnspan=2, sticky="w", pady=(0, 4))
    ttk.Label(chars_box, text="随机池", style="Col.TLabel").grid(row=2, column=2, sticky="w", padx=(6, 0), pady=(0, 4))
    for i, (cid, cname) in enumerate(CHARACTERS, start=3):
        ttk.Radiobutton(chars_box, text=cname, value=cid,
                        variable=state["sel"], command=lambda: on_change()).grid(row=i, column=0, sticky="w", pady=1)
        ttk.Label(chars_box, text=cid, style="CardHint.TLabel").grid(row=i, column=1, sticky="e", padx=(2, 10))
        var = tk.BooleanVar(value=(cid in init_pool))
        state["pool_vars"][cid] = var
        ttk.Checkbutton(chars_box, variable=var, command=lambda: on_change()).grid(row=i, column=2, padx=(6, 0), pady=1)
    chars_box.columnconfigure(0, weight=1)

    hsep(left_in)
    pool_btns = ttk.Frame(left_in, style="Card.TFrame")
    pool_btns.pack(fill="x")
    ttk.Button(pool_btns, text="全选进池", style="Small.TButton", command=lambda: set_pool_all(True)).pack(side="left")
    ttk.Button(pool_btns, text="清空随机池", style="Small.TButton", command=lambda: set_pool_all(False)).pack(side="left", padx=(6, 0))

    hsep(left_in)
    rand_box = ttk.Frame(left_in, style="Card.TFrame")
    rand_box.pack(fill="x")
    ttk.Label(rand_box, text="随机模式：注册表轮换间隔", style="Card.TLabel").pack(anchor="w")
    spin_row = ttk.Frame(rand_box, style="Card.TFrame")
    spin_row.pack(fill="x", pady=(6, 2))
    ttk.Spinbox(spin_row, from_=0, to=600, increment=5, width=6, textvariable=state["interval"]).pack(side="left")
    ttk.Label(spin_row, text="秒", style="Card.TLabel").pack(side="left", padx=(6, 0))
    ttk.Label(rand_box, text="0 = 不轮换；守护程序播放的触发音每次都随机", style="CardHint.TLabel", wraplength=230, justify="left").pack(anchor="w")

    hsep(left_in)
    listen_btn = ttk.Button(left_in, text="▶  试听当前选择的系统设置语音", style="Soft.TButton",
                            command=lambda: preview_selected())
    listen_btn.pack(fill="x")
    ttk.Label(left_in, text="双击右侧列表行可试听对应声音", style="CardHint.TLabel").pack(anchor="w", pady=(6, 0))

    # 右：操作 + 预览
    right = ttk.Frame(body, style="TFrame")
    right.pack(side="left", fill="both", expand=True)

    btns = ttk.Frame(right, style="TFrame")
    btns.pack(fill="x", pady=(0, 8))
    apply_btn = ttk.Button(btns, text="✔  应用当前选择", style="Primary.TButton", command=lambda: do_apply())
    apply_btn.pack(side="left")
    shuffle_btn = ttk.Button(btns, text="🔀  重新洗牌", command=lambda: do_shuffle())
    shuffle_btn.pack(side="left", padx=(8, 0))
    restore_btn = ttk.Button(btns, text="↩  恢复原始系统音效", command=lambda: do_restore())
    restore_btn.pack(side="left", padx=(8, 0))

    dbtns = ttk.Frame(right, style="TFrame")
    dbtns.pack(fill="x", pady=(0, 10))
    ttk.Button(dbtns, text="▶ 启动守护程序", style="Small.TButton", command=lambda: do_daemon("start")).pack(side="left")
    ttk.Button(dbtns, text="■ 停止守护程序", style="Small.TButton", command=lambda: do_daemon("stop")).pack(side="left", padx=(6, 0))
    ttk.Button(dbtns, text="↻ 重启守护程序", style="Small.TButton", command=lambda: do_daemon("restart")).pack(side="left", padx=(6, 0))
    ttk.Button(dbtns, text="📄 替换表单", style="Small.TButton", command=lambda: open_report()).pack(side="left", padx=(18, 0))
    ttk.Button(dbtns, text="📂 打开目录", style="Small.TButton", command=lambda: os.startfile(BASE_DIR)).pack(side="left", padx=(6, 0))
    ttk.Button(dbtns, text="🔧 自定义触发器…", style="Small.TButton", command=lambda: open_custom_dialog()).pack(side="left", padx=(18, 0))

    # 预览表（卡片）
    cols = ("kind", "event", "title", "char", "wav", "dur")
    table_card, table = card(right, padding=(0, 0, 0, 2))
    table_card.pack(fill="both", expand=True)
    tree = ttk.Treeview(table, columns=cols, show="headings", selectmode="browse")
    heads = {"kind": ("类别", 64), "event": ("Windows 事件 / 触发器", 230), "title": ("中文含义", 160),
             "char": ("角色", 80), "wav": ("播放文件", 215), "dur": ("时长", 56)}
    for c, (txt, w) in heads.items():
        tree.heading(c, text=txt)
        tree.column(c, width=w, minwidth=(w if c in ("kind", "char", "dur") else 80),
                    anchor="w", stretch=c in ("event", "title", "wav"))
    vsb = ttk.Scrollbar(table, orient="vertical", command=tree.yview)
    hsb = ttk.Scrollbar(table, orient="horizontal", command=tree.xview)
    tree.configure(yscrollcommand=vsb.set, xscrollcommand=hsb.set)
    tree.grid(row=0, column=0, sticky="nsew")
    vsb.grid(row=0, column=1, sticky="ns")
    hsb.grid(row=1, column=0, sticky="ew")
    table.rowconfigure(0, weight=1)
    table.columnconfigure(0, weight=1)
    tree.tag_configure("variant", background="#FFF3F7")
    tree.tag_configure("silent", foreground=C["silent"])
    tree.tag_configure("random", foreground=C["random"])
    tree.tag_configure("alt", background=C["row_alt"])

    # ---------- 行为 ----------
    def set_busy(b: bool, text: str = ""):
        state["busy"] = b
        for w in (apply_btn, shuffle_btn, restore_btn):
            w.configure(state="disabled" if b else "normal")
        root.configure(cursor="watch" if b else "")
        if text:
            hint.configure(text=text)
        root.update_idletasks()

    def set_pool_all(flag: bool) -> None:
        for var in state["pool_vars"].values():
            var.set(flag)
        on_change()

    def current_pool() -> list[str]:
        return [cid for cid, _ in CHARACTERS if state["pool_vars"][cid].get()]

    def selection():
        """返回 (mode, character, interval, pool)。单选变量 sel 为 'random' 或角色 id。"""
        try:
            itv = max(0, int(state["interval"].get() or 0))
        except ValueError:
            itv = 30
        sel = state["sel"].get()
        pool = current_pool()
        if sel == "random":
            return "random", load_state().get("character") or "roka", itv, pool
        return "fixed", sel, itv, pool

    def is_dirty() -> bool:
        """界面上的选择是否与已应用的方案不一致（提示用户点“应用”）。"""
        sch = current_scheme()
        mode, char, itv, pool = selection()
        if mode != sch.get("mode", "fixed"):
            return True
        if state_custom_triggers() != scheme_custom_triggers(sch):
            return True
        if mode == "random":
            return (normalize_pool(pool) != normalize_pool(sch.get("random_pool"))
                    or itv != int(sch.get("random_rotate_interval", 30) or 0))
        return char != sch.get("character")

    def preview_scheme() -> dict:
        mode, char, itv, pool = selection()
        return render(mode, char, itv, pool=pool)

    def refresh_table():
        mode, char, itv, pool = selection()
        sch = preview_scheme()
        sch["_audio_root"] = wsc.WORKSPACE / "extracted_audio"
        rows = wsc.collect_status(sch)

        # 排序：角色语音事件 → 触发器 → 其余系统事件（随角色不变的那些）
        def order(r):
            if r["kind"] == "系统事件" and r.get("char_variant"):
                return 0
            if r["kind"] == "触发器":
                return 1
            return 2
        rows = sorted(rows, key=order)
        state["rows"] = rows
        tree.delete(*tree.get_children())
        rnd = mode == "random"
        cname = lambda c: CHAR_NAME.get(c, c)  # noqa: E731
        alt = False
        for r in rows:
            if r["kind"] == "触发器" and not r.get("char_variant"):
                who, tag, wav_disp = "—", (), Path(r["wav"]).name
            elif r.get("custom") and not r.get("enabled", True):
                who, tag, wav_disp = "—", "silent", Path(r["wav"]).name + "（已停用）"
            elif r.get("char_variant"):
                who = f"随机·{len(pool_choices(pool))}人" if rnd else cname(r.get("character", ""))
                tag = "random" if rnd else "variant"
                wav_disp = f"voice__<随机>__{r.get('tag', '')}.wav" if rnd else Path(r["wav"]).name
            else:
                silent = bool(r.get("silent")) or not r["wav_exists"]
                who, tag = "—", ("silent" if silent else ())
                wav_disp = Path(r["wav"]).name + ("（静音）" if silent else "")
                alt = not alt if not tag else alt       # 普通行斑马纹
                if not tag and alt:
                    tag = "alt"
            tree.insert("", "end", values=(r["kind"], r["display"], r["title"], who, wav_disp, f"{r['duration']:.2f}s"),
                        tags=(tag,) if tag else ())
        status_lbl.configure(text=status_text())
        if mode == "random":
            text = (f"随机池：{pool_label(pool)}。注册表事件每 {itv}s 轮换一次角色；"
                    f"打开设置 / 记事本 / Win 键的触发音每次播放都在池内随机。紫色行 = 随角色变化的语音。")
        else:
            text = (f"预览：{CHAR_NAME.get(char, char)} ({char})。粉色行 = 随角色切换的语音；"
                    f"其余为游戏音效，所有角色相同。灰色 = 已静音事件。")
        if is_dirty():
            text = "● 有尚未应用的更改，点“✔ 应用当前选择”生效。  " + text
        hint.configure(text=text)

    def on_change():
        if state["busy"]:
            return
        shuffle_btn.configure(state="normal" if state["sel"].get() == "random" else "disabled")
        refresh_table()

    def run_bg(fn, label, done):
        set_busy(True, label)

        def worker():
            try:
                res = fn()
                root.after(0, lambda: finished(True, res))
            except Exception as ex:
                root.after(0, lambda ex=ex: finished(False, ex))

        def finished(ok, res):
            set_busy(False)
            refresh_table()
            if ok:
                msg = done(res) if callable(done) else done
                hint.configure(text=msg)
                messagebox.showinfo("完成", msg, parent=root)
            else:
                messagebox.showerror("出错", str(res), parent=root)

        threading.Thread(target=worker, daemon=True).start()

    def apply_now():
        mode, char, itv, pool = selection()

        def job():
            apply_mode(mode, char, itv, verbose=False, pool=pool)
            restart_daemon()
            return mode
        run_bg(job, "正在转码并写入注册表…",
               lambda m: ("已切换到随机角色模式。\n随机池：%s\n注册表每 %d 秒轮换一次；打开设置 / Win 键等触发音每次播放随机。"
                          % (pool_label(pool), itv) if m == "random" else
                          f"已切换到 {CHAR_NAME.get(char, char)} ({char})。\n守护程序已重启以加载新方案。"))

    def do_apply():
        mode, char, _, pool = selection()
        who = (f"随机角色（池：{pool_label(pool)}）" if mode == "random"
               else f"{CHAR_NAME.get(char, char)} ({char})")
        if not messagebox.askyesno("应用", f"将把 Windows 系统音效切换为：{who}\n\n"
                                        "首次切换可能需要转码（约几十秒），之后切换瞬间完成。\n继续？", parent=root):
            return
        apply_now()

    def do_shuffle():
        if state["sel"].get() != "random":
            return
        _, char, itv, pool = selection()

        def job():
            apply_mode("random", char, itv, verbose=False, pool=pool)
            restart_daemon()
            return True
        run_bg(job, "正在重新洗牌…", "已重新随机分配各事件的角色的初始指向；之后守护程序会按间隔继续轮换。")

    def do_restore():
        if not messagebox.askyesno("恢复", "将恢复 Windows 原始系统音效设置（不影响守护程序）。继续？", parent=root):
            return

        def job():
            wsc.restore_scheme(verbose=False)
            stop_daemon()
            return True
        run_bg(job, "正在恢复…", "已恢复原始系统音效，并停止守护程序。")

    def do_daemon(action):
        def job():
            if action == "start":
                ok = start_daemon()
            elif action == "stop":
                ok = stop_daemon()
            else:
                ok = restart_daemon()
            return (action, ok)
        run_bg(job, f"正在{ {'start': '启动', 'stop': '停止', 'restart': '重启'}[action] }守护程序…",
               lambda r: f"守护程序已{'启动' if r[1] else '启动失败'}。" if r[0] == "start" else
               (f"守护程序已{'停止' if r[1] else '停止（可能本来就没在运行）'}。" if r[0] == "stop" else
                f"守护程序已{'重启' if r[1] else '重启失败'}。"))

    def open_report():
        p = wsc.generate_report({**current_scheme(), "_audio_root": wsc.WORKSPACE / "extracted_audio"}, verbose=False)
        os.startfile(p["html"])

    def play(wav: Path):
        if not wav.exists():
            hint.configure(text=f"还没有生成 {wav.name}，请先点“应用”。")
            return
        try:
            import winsound
            winsound.PlaySound(str(wav), winsound.SND_FILENAME | winsound.SND_ASYNC | winsound.SND_NODEFAULT)
            hint.configure(text=f"正在播放：{wav.name}")
        except Exception as ex:
            hint.configure(text=f"播放失败：{ex}")

    def preview_selected():
        mode, char, _, pool = selection()
        if mode == "random":
            c = random.choice(pool_choices(pool))
            play(wsc.WAV_DIR / wsc.voice_variant_wav_name(c, "system"))
            hint.configure(text=f"随机抽到：{CHAR_NAME.get(c, c)} ({c}) —— {c}_system")
        else:
            play(wsc.WAV_DIR / wsc.voice_variant_wav_name(char, "system"))

    def on_row_double(event=None):
        sel = tree.selection()
        if not sel:
            return
        r = state["rows"][int(sel[0])]
        mode, char, _, pool = selection()
        if mode == "random" and r.get("char_variant"):
            c = random.choice(pool_choices(pool))
            wav = wsc.WAV_DIR / wsc.voice_variant_wav_name(c, r["tag"])
            hint.configure(text=f"随机抽到：{CHAR_NAME.get(c, c)} ({c})")
        else:
            wav = Path(r["wav"])
        play(wav)

    # ---------------- 自定义触发器：打开某程序 → 播放已启用的语音 ----------------
    UWP_SYSTEM_PROCS = {"applicationframehost.exe", "textinputhost.exe", "runtimebroker.exe",
                        "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe",
                        "sihost.exe", "dwm.exe"}

    def program_name_of(hwnd) -> str:
        """窗口对应的程序名（小写）。UWP 应用的顶层窗口属于 ApplicationFrameHost，取子窗口里
        出现最多的非系统进程（如设置的 systemsettings.exe）。"""
        dm = _load_daemon_module()
        name = (dm.process_name_from_hwnd(hwnd) or "").lower()
        if name == "applicationframehost.exe":
            counts = {}
            for p in dm.window_processes(hwnd):
                if p not in UWP_SYSTEM_PROCS:
                    counts[p] = counts.get(p, 0) + 1
            if counts:
                name = max(counts, key=counts.get)
        return name

    def list_windowed_processes() -> list[str]:
        """当前有可见窗口的进程名（小写），用于下拉选择。"""
        try:
            dm = _load_daemon_module()
            import ctypes
            names = set()

            def _cb(h, l):
                try:
                    if dm.user32.IsWindowVisible(h):
                        buf = ctypes.create_unicode_buffer(256)
                        dm.user32.GetWindowTextW(h, buf, 256)
                        if buf.value.strip():
                            n = program_name_of(h)
                            if n:
                                names.add(n)
                except Exception:
                    pass
                return True
            dm.user32.EnumWindows(dm.EnumWindowsProc(_cb), 0)
            return sorted(names)
        except Exception:
            return []

    def preview_tag(tag: str) -> None:
        mode, char, _, pool = selection()
        c = char if mode == "fixed" else random.choice(pool_choices(pool))
        play(wsc.WAV_DIR / wsc.voice_variant_wav_name(c, tag))

    def preview_file(fname: str, parent=None) -> None:
        """试听自定义语音文件（必要时先用 ffmpeg 转成 WAV）。"""
        try:
            play(ensure_custom_wav(fname))
        except Exception as ex:
            messagebox.showerror("无法播放", f"ffmpeg 无法解码 {fname}：{str(ex).strip()}", parent=parent or root)

    def preview_trigger(c: dict, parent=None) -> None:
        if c.get("file"):
            preview_file(c["file"], parent)
        else:
            preview_tag(c["tag"])

    def custom_edit_dialog(parent, existing: dict | None = None) -> dict | None:
        """添加/编辑一条自定义触发器。返回 {'exe', 'tag' 或 'file', 'enabled', 'note'} 或 None。"""
        dlg = tk.Toplevel(parent)
        dlg.title("自定义触发器：打开程序时播放语音" + ("（编辑）" if existing else "（添加）"))
        dlg.transient(parent)
        dlg.grab_set()
        dlg.resizable(False, False)
        dlg.configure(bg=C["bg"])
        set_window_icon(dlg)
        tags = enabled_tags()
        use_file = bool(existing and existing.get("file"))
        exe_var = tk.StringVar(value=existing["exe"] if existing else "")
        tag_var = tk.StringVar(value=tag_option(existing["tag"]) if (existing and not use_file) else tag_option(tags[0]))
        file_var = tk.StringVar(value=existing["file"] if use_file else "")
        src_var = tk.StringVar(value="file" if use_file else "tag")
        note_var = tk.StringVar(value=existing["note"] if existing else "")
        enabled_var = tk.BooleanVar(value=existing["enabled"] if existing else True)
        grab_lbl_var = tk.StringVar(value="")
        file_hint_var = tk.StringVar(value="")
        copied: list = []            # 本次对话框里新复制进 custom_sounds/ 的文件，没保存就清理掉

        f = ttk.Frame(dlg, padding=14)
        f.pack(fill="both", expand=True)
        f.columnconfigure(1, weight=1)
        ttk.Label(f, text="程序（进程名）：").grid(row=0, column=0, sticky="w", pady=(0, 2))
        exe_box = ttk.Combobox(f, textvariable=exe_var, width=38, values=list_windowed_processes())
        exe_box.grid(row=0, column=1, sticky="ew", padx=(8, 0), pady=(0, 2))
        ttk.Label(f, text="直接输入，或从下拉框里选一个正在运行的程序（例如 VS Code 是 Code.exe）",
                  style="Hint.TLabel").grid(row=1, column=1, sticky="w", padx=(8, 0))
        grab_var = tk.StringVar(value="🔗 3 秒后抓取前台程序（点完请切到目标程序窗口）")

        def on_grab(v):
            if isinstance(v, int):
                grab_var.set(f"⏳ {abs(int(v))} … 请在倒计时内切到目标程序窗口")
                grab_btn.configure(state="disabled")
            else:
                grab_btn.configure(state="normal")
                grab_var.set("🔗 3 秒后抓取前台程序（点完请切到目标程序窗口）")
                dlg.lift(); dlg.focus_force()
                if v:
                    exe_var.set(v)
                    grab_lbl_var.set(f"已抓取：{v}")
                else:
                    grab_lbl_var.set("抓取失败，请手动输入")

        def start_grab():
            def _post(v):
                try:
                    dlg.after(0, on_grab, v)
                except Exception:
                    pass            # 对话框已经关了

            def _t():
                for i in (3, 2, 1):
                    _post(-i)
                    time.sleep(1.0)
                try:
                    dm = _load_daemon_module()
                    name = program_name_of(dm.user32.GetForegroundWindow())
                except Exception:
                    name = ""
                _post(name)
            threading.Thread(target=_t, daemon=True).start()

        grab_btn = ttk.Button(f, textvariable=grab_var, command=start_grab)
        grab_btn.grid(row=2, column=1, sticky="w", padx=(8, 0), pady=(6, 12))
        ttk.Label(f, textvariable=grab_lbl_var, style="Hint.TLabel").grid(row=2, column=1, sticky="e", padx=(8, 0), pady=(6, 12))

        # ---- 语音来源：程序内已启用的角色语音 / 用户自己的语音文件 ----
        ttk.Label(f, text="播放的语音：").grid(row=3, column=0, sticky="nw", pady=(0, 2))
        src_box = ttk.Frame(f)
        src_box.grid(row=3, column=1, sticky="w", padx=(8, 0), pady=(0, 4))
        ttk.Radiobutton(src_box, text="程序内已启用的角色语音", value="tag", variable=src_var,
                        command=lambda: on_src_change()).pack(side="left")
        ttk.Radiobutton(src_box, text="自定义语音文件", value="file", variable=src_var,
                        command=lambda: on_src_change()).pack(side="left", padx=(14, 0))

        tag_box = ttk.Combobox(f, textvariable=tag_var, state="readonly", width=38,
                               values=[tag_option(t) for t in tags])
        tag_box.grid(row=4, column=1, sticky="ew", padx=(8, 0), pady=(0, 2))
        tag_hint = ttk.Label(f, text="角色跟随当前设置（固定角色 / 随机池）", style="Hint.TLabel")
        tag_hint.grid(row=5, column=1, sticky="w", padx=(8, 0))

        file_row = ttk.Frame(f)
        file_row.grid(row=4, column=1, sticky="ew", padx=(8, 0), pady=(0, 2))
        ttk.Entry(file_row, textvariable=file_var, state="readonly", width=34).pack(side="left", fill="x", expand=True)
        ttk.Button(file_row, text="浏览…", command=lambda: on_browse()).pack(side="left", padx=(6, 0))
        file_hint = ttk.Label(f, textvariable=file_hint_var, style="Hint.TLabel", wraplength=460, justify="left")
        file_hint.grid(row=5, column=1, sticky="w", padx=(8, 0))

        def on_src_change():
            if src_var.get() == "file":
                tag_box.grid_remove(); tag_hint.grid_remove()
                file_row.grid(); file_hint.grid()
            else:
                file_row.grid_remove(); file_hint.grid_remove()
                tag_box.grid(); tag_hint.grid()
            update_file_hint()

        def update_file_hint():
            fname = file_var.get().strip()
            if not fname:
                file_hint_var.set("支持 ogg / opus / mp3 / wav / flac / m4a / mp4 / mov / mkv / wma 等，取音轨转成 WAV；文件会复制到 custom_sounds/")
                return
            p = CUSTOM_DIR / fname
            if not p.exists():
                file_hint_var.set(f"{fname}（文件不存在，请重新选择）")
                return
            dur = wsc.source_duration(p)
            file_hint_var.set(f"{fname}（{p.stat().st_size // 1024} KB" + (f"，{dur:.1f} 秒" if dur else "") + "）")

        def on_browse():
            from tkinter import filedialog
            p = filedialog.askopenfilename(parent=dlg, title="选择语音文件", filetypes=AUDIO_FILETYPES)
            if not p:
                return
            try:
                fname, was_copied = import_custom_file(p)
            except Exception as ex:
                messagebox.showerror("无法使用", str(ex), parent=dlg)
                return
            if was_copied:
                copied.append(fname)
            file_var.set(fname)
            update_file_hint()

        on_src_change()

        ttk.Label(f, text="备注（可选）：").grid(row=7, column=0, sticky="w", pady=(8, 2))
        ttk.Entry(f, textvariable=note_var, width=40).grid(row=7, column=1, sticky="ew", padx=(8, 0), pady=(8, 2))
        ttk.Checkbutton(f, text="启用这条触发器", variable=enabled_var).grid(row=8, column=1, sticky="w", padx=(8, 0), pady=(6, 0))

        def discard_copied(keep=None):
            """清理这次对话框里复制进来却没用上的文件及其 WAV。"""
            for fname in list(copied):
                if fname == keep:
                    continue
                try:
                    (CUSTOM_DIR / fname).unlink()
                except OSError:
                    pass
                custom_wav_cleanup(fname)
            copied.clear()

        def do_preview():
            if src_var.get() == "file":
                if file_var.get().strip():
                    preview_file(file_var.get().strip(), dlg)
                else:
                    messagebox.showinfo("试听", "请先选择语音文件。", parent=dlg)
            else:
                preview_tag(tag_from_option(tag_var.get()))

        btns = ttk.Frame(f)
        btns.grid(row=9, column=0, columnspan=2, sticky="e", pady=(16, 0))
        ttk.Button(btns, text="▶ 试听", command=lambda: do_preview()).pack(side="left", padx=(0, 6))
        ttk.Button(btns, text="确定", style="Primary.TButton", command=lambda: on_ok()).pack(side="left", padx=(0, 6))
        ttk.Button(btns, text="取消", command=lambda: on_cancel()).pack(side="left")

        result = {}

        def on_ok():
            exe = normalize_exe(exe_var.get())
            if not exe:
                messagebox.showwarning("提示", "请填写程序名（例如 Code.exe），或用“抓取前台程序”按钮。", parent=dlg)
                return
            r = {"exe": exe, "enabled": bool(enabled_var.get()), "note": note_var.get().strip()}
            if src_var.get() == "file":
                fname = file_var.get().strip()
                if not fname or not (CUSTOM_DIR / fname).exists():
                    messagebox.showwarning("提示", "请选择一个语音文件（点“浏览…”）。", parent=dlg)
                    return
                r["file"] = fname
            else:
                tag = tag_from_option(tag_var.get())
                if tag not in tags:
                    messagebox.showwarning("提示", f"语音标签必须是已启用的：{', '.join(tags)}", parent=dlg)
                    return
                r["tag"] = tag
            others = [c for c in state_custom_triggers() if c["exe"] == exe and not (existing and existing["exe"] == exe)]
            if others:
                what = others[0].get("tag") or others[0].get("file")
                if not messagebox.askyesno("已存在", f"{exe} 已经有一条触发器（{what}），要替换成这条吗？", parent=dlg):
                    return
            discard_copied(keep=r.get("file"))
            result.update(r)
            dlg.destroy()

        def on_cancel():
            discard_copied()
            dlg.destroy()

        dlg.protocol("WM_DELETE_WINDOW", on_cancel)
        dlg.bind("<Return>", lambda e: on_ok())
        dlg.bind("<Escape>", lambda e: on_cancel())
        dlg.wait_window()
        return result or None

    def open_custom_dialog():
        before = state_custom_triggers()
        dlg = tk.Toplevel(root)
        dlg.title("自定义触发器：打开某程序时播放语音")
        dlg.transient(root)
        dlg.grab_set()
        dlg.geometry("780x400")
        set_window_icon(dlg)
        dlg.configure(bg=C["bg"])
        f = ttk.Frame(dlg, padding=12)
        f.pack(fill="both", expand=True)
        ttk.Label(f, text="当某个程序的窗口成为前台时播放语音：可以选程序里已启用的角色语音（角色跟随当前设置），"
                          "也可以用自己的语音文件（ogg / mp3 / mov 等主流格式，取音轨）。双击行可编辑。",
                  style="Hint.TLabel").pack(anchor="w", pady=(0, 8))
        # 按钮栏先于表格 pack 到底部，表格只会被压缩、按钮不会被挤出窗口
        bb = ttk.Frame(f)
        bb.pack(side="bottom", fill="x", pady=(10, 0))
        cols = ("exe", "sound", "enabled", "note")
        tv = ttk.Treeview(f, columns=cols, show="headings", selectmode="browse")
        for c, (txt, w) in {"exe": ("程序（进程名）", 190), "sound": ("播放的语音", 300),
                            "enabled": ("启用", 60), "note": ("备注", 180)}.items():
            tv.heading(c, text=txt)
            tv.column(c, width=w, anchor="w", stretch=(c in ("sound", "note")))
        tv.pack(fill="both", expand=True)
        vsb = ttk.Scrollbar(f, orient="vertical", command=tv.yview)
        tv.configure(yscrollcommand=vsb.set)
        vsb.pack(side="right", fill="y")

        def sound_label(c: dict) -> str:
            return f"📁 {c['file']}" if c.get("file") else tag_option(c["tag"])

        def refresh():
            tv.delete(*tv.get_children())
            for c in state_custom_triggers():
                tv.insert("", "end", values=(c["exe"], sound_label(c), "✓" if c["enabled"] else "—", c["note"]))
        refresh()

        def selected() -> dict | None:
            sel = tv.selection()
            if not sel:
                return None
            exe = tv.item(sel[0], "values")[0]
            return next((c for c in state_custom_triggers() if c["exe"] == exe), None)

        def update(fn):
            items = state_custom_triggers()
            items = fn(items)
            if items is not None:
                write_state_custom_triggers(items)
                refresh()

        def on_add():
            r = custom_edit_dialog(dlg)
            if r:
                update(lambda items: [c for c in items if c["exe"] != r["exe"]] + [r])

        def on_edit():
            cur = selected()
            if not cur:
                return
            r = custom_edit_dialog(dlg, cur)
            if r:
                update(lambda items: [c for c in items if c["exe"] not in (cur["exe"], r["exe"])] + [r])

        def on_remove():
            cur = selected()
            if cur and messagebox.askyesno("删除", f"删除“打开 {cur['note'] or cur['exe']} 播放 {sound_label(cur)}”这条触发器？", parent=dlg):
                update(lambda items: [c for c in items if c["exe"] != cur["exe"]])

        def on_toggle():
            cur = selected()
            if cur:
                cur = dict(cur, enabled=not cur["enabled"])
                update(lambda items: [c for c in items if c["exe"] != cur["exe"]] + [cur])

        def on_preview():
            cur = selected()
            if cur:
                preview_trigger(cur, dlg)

        ttk.Button(bb, text="＋ 添加", style="Soft.TButton", command=lambda: on_add()).pack(side="left")
        ttk.Button(bb, text="✎ 编辑", command=lambda: on_edit()).pack(side="left", padx=(6, 0))
        ttk.Button(bb, text="✕ 删除", command=lambda: on_remove()).pack(side="left", padx=(6, 0))
        ttk.Button(bb, text="启用/停用", command=lambda: on_toggle()).pack(side="left", padx=(6, 0))
        ttk.Button(bb, text="▶ 试听", command=lambda: on_preview()).pack(side="left", padx=(18, 0))
        ttk.Button(bb, text="关闭", command=lambda: dlg.destroy()).pack(side="right")
        tv.bind("<Double-1>", lambda e: on_edit())
        dlg.wait_window()
        if state_custom_triggers() != before:
            refresh_table()
            if messagebox.askyesno("应用", "自定义触发器已保存。是否现在就应用（写入方案并重启守护程序）？", parent=root):
                apply_now()

    tree.bind("<Double-1>", on_row_double)
    root.after(300, on_change)
    root.protocol("WM_DELETE_WINDOW", root.destroy)
    root.mainloop()
    return 0


# ----------------------------------------------------------------------------
# CLI
# ----------------------------------------------------------------------------
def cmd_status() -> int:
    print(status_text())
    sch = current_scheme()
    if sch.get("mode") == "random":
        print(f"随机模式：随机池 {pool_label(sch.get('random_pool'))}；注册表轮换间隔 {sch.get('random_rotate_interval', 30)}s")
    else:
        rows = wsc.collect_status({**sch, "_audio_root": wsc.WORKSPACE / "extracted_audio"})
        for r in rows:
            if r["kind"] == "触发器" and r.get("custom") and not r.get("char_variant"):
                print(f"  {r['display']:34s} {'文件':10s} 播放: {wsc.path_basename(r.get('source', ''))}")
            elif r.get("char_variant"):
                if r["kind"] == "触发器":
                    print(f"  {r['display']:34s} {r.get('tag',''):10s} 播放: {CHAR_NAME.get(r.get('character',''), r.get('character',''))}")
                else:
                    cur = r.get("current_char") or "-"
                    print(f"  {r['display']:34s} {r.get('tag',''):10s} 注册表当前指向: {cur}")
    return 0


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="千恋＊万花 · Windows 系统音效管理器")
    sub = ap.add_subparsers(dest="cmd")
    sp = sub.add_parser("set", help="切换角色：set <角色id|random> [--interval N] [--pool a,b,c]")
    sp.add_argument("target")
    sp.add_argument("--interval", type=int, default=None, help="随机模式注册表轮换间隔（秒）")
    sp.add_argument("--pool", default=None,
                    help="随机池，逗号分隔的角色 id；'all'=全部，'none'/''=清空（池空则随机全部角色）")
    sub.add_parser("shuffle", help="随机模式重新洗牌")
    pp = sub.add_parser("pool", help="随机池：pool            查看\n"
                                     "          pool set a b c  设置\n"
                                     "          pool clear       清空（=随机全部角色）")
    pp.add_argument("action", nargs="?", default="show", choices=["show", "set", "clear"])
    pp.add_argument("ids", nargs="*", help="set 时要放进随机池的角色 id")
    sub.add_parser("status", help="查看当前状态")
    sub.add_parser("list", help="列出角色")
    sub.add_parser("tags", help="列出自定义触发器可选的语音标签")
    tp = sub.add_parser("trigger", help="自定义触发器：trigger list\n"
                                        "               trigger add <exe> <tag> [--note 备注]\n"
                                        "               trigger add <exe> <语音文件> [--note 备注]  （ogg/mp3/mov 等，复制到 custom_sounds/）\n"
                                        "               trigger remove <exe>\n"
                                        "               trigger enable|disable <exe>")
    tp.add_argument("action", choices=["list", "add", "remove", "enable", "disable"])
    tp.add_argument("exe", nargs="?", help="程序进程名，如 Code.exe")
    tp.add_argument("tag", nargs="?", help="语音标签（见 tags 命令）或自定义语音文件路径")
    tp.add_argument("--note", default="", help="备注")
    tp.add_argument("--file", default=None, help="明确把 <tag> 位置上的参数当作语音文件路径")
    dp = sub.add_parser("daemon", help="守护程序控制")
    dp.add_argument("action", choices=["start", "stop", "restart", "autostart", "unautostart"])
    ap.add_argument("--gui", action="store_true", help="打开图形界面（默认）")
    args = ap.parse_args(argv)

    if args.cmd is None or args.gui:
        return run_gui()

    if args.cmd == "set":
        st = load_state()
        itv = args.interval if args.interval is not None else st.get("rotate_interval", 30)
        pool = st.get("random_pool") or []
        if args.pool is not None:
            if args.pool.strip().lower() in ("all", "*"):
                pool = list(CHAR_IDS)
            elif args.pool.strip().lower() in ("none", ""):
                pool = []
            else:
                pool = normalize_pool(args.pool)
                bad = [x for x in args.pool.split(",") if x.strip() and x.strip().lower() not in CHAR_IDS]
                if bad:
                    raise SystemExit(f"[错误] 未知角色 id：{', '.join(bad)}；可选：{', '.join(CHAR_IDS)}")
        if args.target == "random":
            apply_mode("random", st.get("character") or "roka", itv, pool=pool)
        else:
            apply_mode("fixed", args.target, itv, pool=pool)
        restart_daemon()
        return 0
    if args.cmd == "shuffle":
        st = load_state()
        apply_mode("random", st.get("character") or "roka", st.get("rotate_interval", 30),
                   pool=st.get("random_pool") or [])
        restart_daemon()
        return 0
    if args.cmd == "pool":
        st = load_state()
        if args.action == "set":
            bad = [x for x in args.ids if x.lower() not in CHAR_IDS]
            if bad:
                raise SystemExit(f"[错误] 未知角色 id：{', '.join(bad)}；可选：{', '.join(CHAR_IDS)}")
            pool = normalize_pool(args.ids)
            # 若当前就是随机模式，立刻按新池重新应用；否则只记住，等切换到随机模式时使用
            if (current_scheme().get("mode") == "random"):
                apply_mode("random", st.get("character") or "roka", st.get("rotate_interval", 30), pool=pool)
                restart_daemon()
                print(f"随机池已设置并应用：{pool_label(pool)}")
            else:
                save_state(st.get("mode", "fixed"), st.get("character") or "roka",
                           st.get("rotate_interval", 30), pool)
                print(f"随机池已保存（当前为固定角色模式，切换到随机模式时生效）：{pool_label(pool)}")
        elif args.action == "clear":
            if current_scheme().get("mode") == "random":
                apply_mode("random", st.get("character") or "roka", st.get("rotate_interval", 30), pool=[])
                restart_daemon()
            else:
                save_state(st.get("mode", "fixed"), st.get("character") or "roka",
                           st.get("rotate_interval", 30), [])
            print(f"随机池已清空 → 随机时使用 {pool_label([])}")
        else:
            print(f"随机池：{pool_label(st.get('random_pool'))}")
        return 0
    if args.cmd == "status":
        return cmd_status()
    if args.cmd == "list":
        for cid, cname in CHARACTERS:
            mark = "  ← 当前" if current_scheme().get("character") == cid and current_scheme().get("mode") != "random" else ""
            print(f"  {cid:10s} {cname}{mark}")
        print("  random      随机角色")
        return 0
    if args.cmd == "tags":
        for t in enabled_tags():
            print(f"  {t:10s} {TAG_DESC.get(t, '')}")
        return 0
    if args.cmd == "trigger":
        tags = enabled_tags()
        items = state_custom_triggers()
        if args.action == "list":
            if not items:
                print("（没有自定义触发器）")
            for c in items:
                sound = f"📁 {c['file']}" if c.get("file") else c["tag"]
                print(f"  {c['exe']:28s} {sound:36s} {'启用' if c['enabled'] else '停用'}  {c['note']}")
            return 0
        if not args.exe:
            raise SystemExit("[错误] 需要指定程序进程名，例如：trigger add Code.exe text")
        exe = normalize_exe(args.exe)
        if args.action == "add":
            arg = (args.tag or "").strip()
            cur = next((c for c in items if c["exe"] == exe), None)
            note = args.note or (cur.get("note") if cur else "")
            if args.file or (arg and (Path(arg).suffix.lower() in AUDIO_EXT or Path(arg).exists())):
                try:
                    fname, _ = import_custom_file(args.file or arg)
                except Exception as ex:
                    raise SystemExit(f"[错误] {ex}")
                entry = {"exe": exe, "file": fname, "enabled": True, "note": note}
                print(f"已添加：打开 {exe} 播放自定义语音 {fname}")
            else:
                tag = arg.lower()
                if tag not in tags:
                    raise SystemExit(f"[错误] 语音标签必须是已启用的之一：{', '.join(tags)}（用 tags 命令查看），"
                                     f"或者给出语音文件路径（{' '.join(sorted(AUDIO_EXT))}）")
                entry = {"exe": exe, "tag": tag, "enabled": True, "note": note}
                print(f"已添加：打开 {exe} 播放 {tag}（{TAG_DESC.get(tag, '')}）")
            items = [c for c in items if c["exe"] != exe] + [entry]
        elif args.action == "remove":
            items = [c for c in items if c["exe"] != exe]
            print(f"已删除 {exe} 的触发器")
        else:
            flag = args.action == "enable"
            items = [dict(c, enabled=flag) if c["exe"] == exe else c for c in items]
            print(f"已{'启用' if flag else '停用'} {exe} 的触发器")
        write_state_custom_triggers(items)
        # 立即按当前角色/模式重新应用并重启守护程序
        st = load_state()
        if current_scheme().get("mode"):
            apply_mode(st.get("mode", "fixed"), st.get("character") or "roka",
                       st.get("rotate_interval", 30), pool=st.get("random_pool") or [], verbose=False)
            restart_daemon()
            print("已应用并重启守护程序")
        return 0
    if args.cmd == "daemon":
        dm = _load_daemon_module()
        if args.action == "start":
            print("运行中" if start_daemon() else "启动失败")
        elif args.action == "stop":
            print("已停止" if stop_daemon() else "没有正在运行的守护进程")
        elif args.action == "restart":
            print("运行中" if restart_daemon() else "重启失败")
        elif args.action == "autostart":
            dm.install_autostart()
        else:
            dm.remove_autostart()
        return 0
    return run_gui()


if __name__ == "__main__":
    sys.exit(main())
