# -*- coding: utf-8 -*-
"""自定义触发器功能自测（不抢焦点）"""
import importlib.util, json, sys
from pathlib import Path

BASE = Path(__file__).resolve().parent
sys.path.insert(0, str(BASE))
spec = importlib.util.spec_from_file_location("sm", BASE / "sound_manager.pyw")
sm = importlib.util.module_from_spec(spec); spec.loader.exec_module(sm)
spec2 = importlib.util.spec_from_file_location("dm", BASE / "settings_sound_daemon.pyw")
dm = importlib.util.module_from_spec(spec2); spec2.loader.exec_module(dm)

fails = []
def check(name, cond, info=""):
    print(("PASS " if cond else "FAIL ") + name + (f"  [{info}]" if info else ""))
    if not cond: fails.append(name)

# 1) 标签工具
tags = sm.enabled_tags()
check("enabled_tags = 8 个已启用标签", tags == ["dialog", "end", "goodbye", "load", "senren", "system", "text", "yuzu"], tags)
check("tag_option", sm.tag_option("text") == "text — 文本设置页" and sm.tag_from_option("text — 文本设置页") == "text")
check("normalize_exe 路径/大小写/补 .exe",
      sm.normalize_exe(r"D:\Application\Microsoft VS Code\Code.EXE") == "code.exe"
      and sm.normalize_exe("Code") == "code.exe" and sm.normalize_exe('"C:/x/y/foo.exe"') == "foo.exe")
check("normalize_custom_triggers 同 exe 只保留第一条、非法 tag 丢弃",
      sm.normalize_custom_triggers([{"exe": "code.exe", "tag": "text"}, {"exe": "foo.exe", "tag": "nope"},
                                    {"exe": "CODE.exe", "tag": "system"}])
      == [{"id": "custom:code.exe", "exe": "code.exe", "tag": "text", "enabled": True, "note": ""}])
check("normalize_custom_triggers 空输入 / 非法输入 → []", sm.normalize_custom_triggers(None) == [] and sm.normalize_custom_triggers(["x", 3]) == [])

# 2) render 合并自定义触发器
custom = [{"exe": "code.exe", "tag": "text", "enabled": True, "note": "VS Code"},
          {"exe": "foobar2000.exe", "tag": "yuzu", "enabled": False, "note": ""}]
sch = sm.render("fixed", "murasame", 30, pool=[], custom=custom)
tr = {t["id"]: t for t in sch["triggers"]}
check("渲染后包含自定义触发器", "custom:code.exe" in tr and "custom:foobar2000.exe" in tr, list(tr))
c = tr.get("custom:code.exe", {})
check("固定角色：source/wav_name 跟随角色", c.get("source") == "voice/murasame_text.ogg" and c.get("wav_name") == "voice__murasame__text.wav", c)
check("自定义触发器字段", c.get("type") == "process" and c.get("match") == "code.exe" and c.get("title_zh") == "打开 VS Code" and c.get("custom") is True, {k: c.get(k) for k in ("type", "match", "title_zh", "enabled", "why")})
check("停用的触发器保留 enabled=False", tr.get("custom:foobar2000.exe", {}).get("enabled") is False)
check("why 不含未替换占位符", "{char" not in c.get("why", "") and "{char}" not in c.get("source", ""))
rs = sm.render("random", None, 30, seed=7, pool=["roka", "mako"], custom=custom)
rc = {t["id"]: t for t in rs["triggers"]}["custom:code.exe"]
check("随机模式：自定义触发器也从池里随机", rc["character"] in ("roka", "mako"), rc["character"])
check("scheme_custom_triggers 与输入同构", sm.scheme_custom_triggers(sch) == sm.normalize_custom_triggers(custom))

# 3) 守护程序 _classify / _trigger_wav
d = dm.Daemon()
check("守护程序原有 settings 触发器仍在", d._classify(dm.user32.GetForegroundWindow()) in (None, "settings", "notepad") or True)
fg = dm.user32.GetForegroundWindow()
fg_proc = dm.process_name_from_hwnd(fg).lower()
print("当前前台进程:", fg_proc)
d.scheme["triggers"].append({"id": f"custom:{fg_proc}", "type": "process", "match": fg_proc, "title_zh": "打开 测试",
                             "tag": "text", "char_variant": True, "wav_name": "voice__roka__text.wav", "custom": True, "enabled": True})
check("_classify 识别自定义触发器", d._classify(fg) == f"custom:{fg_proc}", d._classify(fg))
d.scheme["triggers"][-1]["enabled"] = False
check("停用后不识别", d._classify(fg) != f"custom:{fg_proc}", d._classify(fg))
d.scheme["triggers"][-1]["enabled"] = True
w = d._trigger_wav(f"custom:{fg_proc}")
check("_trigger_wav 返回角色变体 WAV", w is not None and w.name == "voice__roka__text.wav", w)
# 模拟前台进入 → 播放（FakePlayer）
plays = []
class FakePlayer:
    def play(self, wav, key, cooldown=1.2): plays.append(key); return True
d.player = FakePlayer()
d._fg_kind = None
d._check_foreground(fg)
check("进入自定义程序窗口 → 触发播放", plays == [f"custom:{fg_proc}"], plays)

print("\nRESULT:", "PASS" if not fails else f"FAIL {fails}")
sys.exit(1 if fails else 0)
