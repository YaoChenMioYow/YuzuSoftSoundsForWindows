# Windows Sound Scheme Changer — 千恋＊万花 系统音效（多角色可切换）

把 Windows 的系统事件音效整体替换成《千恋＊万花》角色的系统语音与游戏音效。
支持 **10 名角色一键切换** 和 **随机角色模式**，由管理程序统一控制。

> 日常使用只需要：双击 `启动管理器.cmd`（或 `python sound_manager.pyw`）打开图形界面。

## 目录结构

```
windows_sound_changer/
├── 启动管理器.cmd              ★ 双击打开图形界面
├── manager.ico                 原创图标，给桌面快捷方式用（右键快捷方式 → 属性 → 更改图标）
├── sound_manager.pyw          ★ 管理程序（GUI + CLI）：切换角色 / 随机角色 / 试听 / 应用 / 恢复 / 守护控制 / 自定义触发器
├── scheme_template.json       方案模板（角色语音用 {char} 占位）
├── scheme_map.json            渲染后的当前方案（由管理程序生成，勿手改；72 个事件 + 内置/自定义触发器）
├── manager_state.json         当前角色 / 模式 / 轮换间隔 / 随机池 / 自定义触发器
├── custom_sounds/             自定义触发器用的用户语音文件（ogg / mp3 / mov 等，添加时自动复制进来）
├── win_sound_changer.py       底层：转码 + 注册表写入 + 备份/恢复 + 替换表单（CLI + GUI）
├── settings_sound_daemon.pyw  后台守护程序（打开设置/记事本/开始菜单/登录/关机/自定义程序/程序退出/窗口最小化·最大化·还原 触发；随机模式轮换）
├── audio_snooper.py           音频会话监听器（排查“谁在出声”）
├── sound_fingerprint.py       系统通道发声指纹比对（排查零星怪声）
├── test_poll.py               守护程序前台识别自测（不抢焦点）
├── test_custom_trigger.py     自定义触发器自测（标签校验 / 渲染 / 守护识别，不抢焦点）
├── test_file_trigger.py       自定义语音文件自测（用 ffmpeg 生成 mp3/ogg/mov 样本测导入与转码，自动清理）
├── test_window_state.py       窗口最小化 / 最大化 / 还原音自测（用自己的测试窗口驱动守护逻辑，假播放器不发声）
├── test_window_merge.py       最小化 / 还原合并时间自测（批量合并一次、逐次操作每次都响；含真实 WinEvent hook）
├── test_silent_wav.py         静音事件 0 帧 WAV 自测（文件大小 44 字节 + 播放不建立活跃音频会话）
├── test_lifecycle.py          开始菜单 / 关机音 / 登录音 / 单实例 / 计划任务启停自测（加 --start-menu 会真实弹出一次开始菜单）
├── wav_cache/                 ffmpeg 转换好的 WAV（含 voice__<角色>__<标签>.wav 全部角色变体）
├── backup/baseline_backup.json 修改前的原始注册表设置备份
└── reports/替换表单.md|.csv|.html  替换表单（审核用，含“角色”列）
```

## 角色与随机模式

| 角色 id | 名字 | 角色 id | 名字 |
|---|---|---|---|
| roka | 芦花 | koharu | 小春 |
| yoshino | 芳乃 | mizuha | 三叶 |
| mako | 茉子 | rentarou | 廉太郎 |
| murasame | 丛雨 | genjurou | 玄十郎 |
| lena | 蕾娜 | yasuharu | 安晴 |

随角色变化的语音（每个角色都有同一套标签，映射依据见游戏 `sysse.ini`）：

| 用途 | 标签 | 例 |
|---|---|---|
| 打开 Windows 设置 | system | roka_system.ogg |
| 打开记事本 / 激活文档 | text | roka_text.ogg |
| 打开开始菜单 | senren（标题画面） | roka_senren.ogg |
| 登录 | yuzu（品牌开场） | roka_yuzu.ogg |
| 解锁 | load | roka_load.ogg |
| 注销 | goodbye | roka_goodbye.ogg |
| 退出 Windows | end | roka_end.ogg |
| UAC / 提问 | dialog | roka_dialog.ogg |

其余 60 多个事件用的是游戏系统音效（【システム】決定/カーソル、♪携帯メール 等），与角色无关。

**随机角色模式**的实现与限制：
- 守护程序自己播放的触发音（打开设置 / 记事本 / 开始菜单 / 登录 / 关机）→ **每次播放真正随机**
- 注册表事件（登录 / 注销 / UAC / 退出 / 解锁 / 激活文档）由 Windows 自己播放，第三方程序拦不到
  “每一次播放”，所以由守护程序**每隔 N 秒轮换注册表指向**（界面里可调，默认 30s，0 = 不轮换），
  不同时刻触发就会听到不同角色。

**随机池**：只随机池内的角色；池为空则随机全部 10 名角色。
- 图形界面：每个角色行右侧的复选框 = 是否进随机池（“全选进池” / “清空随机池”一键操作），改完点“应用”生效
- 命令行：`sound_manager.pyw set random --pool roka,mako,murasame`、`pool set a b c`、`pool clear`、`pool`（查看）
- 随机模式下改池会立即重新应用；固定角色模式下只保存，切到随机模式时生效
- 所有角色 × 标签的 WAV 在首次“应用”时一次性预转好，之后切换角色只改注册表指向，约 2–3 秒完成。

## 自定义触发器：打开某程序时播放指定语音

例：**打开 VS Code 播放 `xxx_text`**（VS Code 的进程名是 `Code.exe`）。

语音有两种来源（添加/编辑时单选）：

1. **程序内已启用的角色语音**：只能从 `dialog / end / goodbye / load / senren / system / text / yuzu` 里选，
   不新造语音文件；自定义触发器只是“程序 → 语音标签”的映射，角色跟随当前设置
   （固定角色 → 该角色；随机模式 → 每次播放从随机池随机）。例如 `Code.exe → text`
   实际播放的是 `voice__<当前角色>__text.wav`。
2. **自定义语音文件**：用自己的音频，支持 ffmpeg 能解码的主流格式：
   `ogg / opus / mp3 / wav / flac / m4a / aac / mp4 / mov / mkv / wma / aiff / ape`（视频容器取音轨）。
   选中的文件会**复制到 `custom_sounds/`**（同名不同内容自动加序号），并立刻用 ffmpeg 转成
   `wav_cache/custom__<名字>_<hash>.wav`（48 kHz 立体声，统一 −8 dB）校验能否解码；
   与角色无关，切换角色不影响。文件解码失败会明确报错、不会让整个应用失败。

- 守护程序在该程序窗口**成为前台**时播放（上升沿触发：从别的窗口切到它才响，在其内部切换窗口不重复响；
  与打开设置/记事本同一套识别，支持 UWP 应用，如设置/商店按真正的内容进程匹配）。
- 同一个程序只能有一条；可以**停用**而不删除。

图形界面：点守护程序按钮行右侧的 **“🔧 自定义触发器…”** → 添加 / 编辑 / 删除 / 启用停用 / 试听，
关闭时会询问是否立即应用（应用 = 写入方案并重启守护程序）。
添加时程序名可以直接输入，也可以下拉选正在运行的程序，或点“3 秒后抓取前台程序”后切到目标窗口；
选“自定义语音文件”后点“浏览…”选文件（列表里显示为 📁 文件名）。

```powershell
& $py sound_manager.pyw tags                                  # 可选的语音标签及含义
& $py sound_manager.pyw trigger list                          # 已配置的自定义触发器
& $py sound_manager.pyw trigger add Code.exe text --note "VS Code"   # 打开 VS Code 播放 text 语音
& $py sound_manager.pyw trigger add Steam.exe "D:\Sfx\hello.mp3" --note "Steam"   # 自定义语音文件（按扩展名自动识别）
& $py sound_manager.pyw trigger disable Code.exe              # 停用 / enable 启用 / remove 删除
```

命令行增删改后立即重新应用并重启守护程序（前提是已经应用过方案）。
配置保存在 `manager_state.json` 的 `custom_triggers`（`tag` 或 `file` 二选一，`file` 只记 `custom_sounds/` 里的文件名），
渲染进 `scheme_map.json` 的 triggers（`"custom": true`，id 形如 `custom:code.exe`），替换表单里也会列出。
删除触发器不会删 `custom_sounds/` 里的文件，不再用的可手动删除。

## 常用命令

```powershell
cd E:\Project\YuzuSoftSoundsForWindows\windows_sound_changer
$py = "D:\Application\Python3148\python.exe"     # 守护/管理依赖 psutil、wmi，用这个解释器

& $py sound_manager.pyw                          # 图形界面
& $py sound_manager.pyw set murasame             # 切换到丛雨
& $py sound_manager.pyw set random --interval 30 # 随机角色（每 30s 轮换）
& $py sound_manager.pyw set random --pool roka,mako   # 随机池：只随机芦花/茉子（--pool none 清空 = 全部）
& $py sound_manager.pyw pool                      # 查看 / set <id...> / clear
& $py sound_manager.pyw shuffle                  # 随机模式重新洗牌
& $py sound_manager.pyw status                   # 当前角色 / 应用情况 / 守护状态
& $py sound_manager.pyw list                     # 列出角色
& $py sound_manager.pyw tags                     # 自定义触发器可选的语音标签
& $py sound_manager.pyw trigger list             # 自定义触发器 list / add <exe> <tag> [--note 备注] / remove|enable|disable <exe>
& $py sound_manager.pyw daemon restart           # 守护程序 start|stop|restart|autostart|unautostart

# 底层工具
python win_sound_changer.py status     # 查看应用状态
python win_sound_changer.py prepare    # 重新转换 WAV
python win_sound_changer.py apply      # 应用替换（自动备份原始设置）
python win_sound_changer.py restore    # 恢复原始系统音效
python win_sound_changer.py report     # 生成替换表单

# 音频排查
& $py audio_snooper.py --duration 30
```

## 替换范围

- **72 个系统事件**（`HKCU\AppEvents\Schemes\Apps`，仅当前用户，无需管理员）
  - 登录/解锁/注销/UAC/退出/激活文档 → 当前角色的语音（`<角色>_yuzu / _load / _goodbye / _dialog / _end / _text`）
  - 通知/邮件/短信/闹钟/来电 → 游戏手机音效（♪携帯メール / ♪アラーム / ♪携帯電話着信…）
  - 窗口/菜单/设备/语音识别 → 游戏系统 UI 音（【システム】決定/カーソル/切替/キャンセル）
- **9 个内置后台触发器**（守护程序负责）+ 任意数量的**自定义触发器**（打开某程序 → 已启用的语音标签，见上文）
  - 打开 Windows 设置 → `<角色>_system.ogg`（游戏“系统设置”页语音）
  - 打开记事本 → `<角色>_text.ogg`（游戏“文本”页语音）
  - **开始菜单真正拉起**（Win 键 / 任务栏按钮 / Ctrl+Esc 都算；Win 键被游戏吃掉没弹出菜单时不响）→ `<角色>_senren.ogg`
  - 开机登录 → `<角色>_yuzu.ogg`；关机 / 注销 → `<角色>_goodbye.ogg`（见下文“保活”）
  - 真实程序退出（三层合并去重）→ 【システム】キャンセル（与角色无关）
  - 窗口最小化（任意程序、任意方式）→ 【システム】切替２；窗口还原 → 【システム】カーソル１；窗口最大化 → 【システム】切替１

## 语音映射依据（来自游戏文件）

游戏 `sysse.ini`（patch.xp3）定义了系统语音的命名规则：
`sysvo.format.option = %s_system`、`%s_text`、`%s_title = %s_senren`、
`%s_load`、`%s_save`、`%s_end`、`%s_goodbye`、`%s_dialog`、`%s_yuzu`（品牌）等，
`%s` 为角色前缀（芦花 = `roka`）。本方案的映射与游戏内语义一一对应。

## 已知行为与排查记录

- **程序退出音已做三层合并**（守护程序 `program-exit` 触发器）：
  1. 同名合并 —— 同一程序的多个退出信号在 2.5s 内只播一次（多窗口/多子进程）
  2. 全局合并 —— 不同程序 1.5s 内接连退出只播一次
  3. 过滤 —— 无可见窗口的后台辅助进程 + 常驻名单（ignore）不算程序退出
  注册表 `Close` 事件已改为静音（零帧 WAV，见下条，PlaySound 通道无法按程序合并，
  且 WorkBuddy 会每 5 秒误触发一次该事件，静音后假信号完全无声）。
  合并参数/忽略名单在 `scheme_map.json` triggers → program-exit 里调整。
- **窗口最小化 / 最大化 / 还原音改由守护程序统一播放**（触发器 `minimize` / `restore` / `maximize`）：
  注册表的 `Minimize / Maximize / RestoreUp / RestoreDown` 事件**只在程序走 WM_SYSCOMMAND 路径时才发声**——
  Chrome 系程序、标准标题栏按钮会响，而微信这类自绘标题栏、直接调 `ShowWindow(SW_MINIMIZE)` 的程序根本不触发
  注册表事件（任务栏点最小化之所以响，是资源管理器代为触发）。实验确认后把 4 个注册表事件静音，守护程序改监听
  系统事件 `EVENT_SYSTEM_MINIMIZESTART / MINIMIZEEND`（任何方式的最小化 / 恢复都会收到），最大化 / 取消最大化
  则轮询前台窗口的 `IsZoomed` 边沿（150ms）。
  **合并时间已缩短到不跟手**：`global_window` 0.2s 只合并同一批量动作（Win+D 显示桌面 / 还原全部里多个窗口的
  事件几乎同毫秒到达），`same_window` 0.25s 是同窗口重复信号的防抖，`cooldown` 0.15s；实测人为逐次操作
  （间隔 ≥0.2s）每次都响。任务栏、桌面、开始菜单等外壳窗口和无标题的工具窗口不算。
  自测：`test_window_state.py`、`test_window_merge.py`。
- **静音事件用 0 帧 WAV（44 字节，只有文件头）**：实验发现 0.35s 全零采样的“静音 WAV”播放时，
  Windows 仍会建立一个约 0.35s 的**活跃音频会话**（active samples≈12）——Wallpaper Engine 的
  “其它应用发声时静音壁纸”会据此误以为有程序在出声，导致壁纸声音断断续续。改成 0 帧后播放时完全不建立
  音频会话（5 次实测 active=0、peak=0），对其它应用无感。`prepare` 会识别旧的 0.35s 静音 WAV（大小≠44 字节）
  并强制重建；空字符串虽也无会话但部分路径会回退成默认提示音，故不用。自测：`test_silent_wav.py`。
- **开始菜单音不再是“按了 Win 键就响”**（触发器 `startmenu`）：Win10/11 的开始菜单宿主窗口
  （`StartMenuExperienceHost.exe` 的 `Windows.UI.Core.CoreWindow`，标题“开始”）常驻、关闭时被 shell cloak，打开时 uncloak。
  守护程序用 WinEvent（`EVENT_OBJECT_UNCLOAKED / CLOAKED`）立即捕获 + 150ms 轮询兜底，只在菜单真正出现的那一刻播放，
  所以无论 Win 键、任务栏按钮还是 Ctrl+Esc 打开都会响，Win 键被游戏吃掉、菜单没弹出来时不响。
- **登录 / 关机音由守护程序负责，而不是注册表**（触发器 `logon` / `logoff`）：
  - 开机音不响的根因：本机“播放 Windows 启动声音”是关闭的（`HKLM\...\LogonUI\BootAnimation\DisableStartupSound=1`），
    Windows 根本不播 `WindowsLogon` 注册表项。
  - 登录音时机（2027-01-01 第三次修正，最终方案）：**计划任务的动作是原生 C# 小助手 `YuzuLogonChime.exe`**（毫秒级启动，
    源码 `logon_chime_helper.cs`，与仓库一起分发）。它一启动就：
    1. 立即在后台拉起 `pythonw` 守护程序（其余功能照旧由守护程序负责）；
    2. 自己注册 `WTSRegisterSessionNotification`，收到 `WM_WTSSESSION_CHANGE` 的 `WTS_SESSION_UNLOCK (0x8)`（输完 PIN 解锁）
       或 `WTS_SESSION_LOGON (0x20)`（无锁屏直接登录）→ 立刻用 `winmm PlaySound` 同步播登录音（设备未就绪每 150ms 重试，最长 20s）；
       `OpenInputDesktop` 从 `Winlogon` 切到 `Default` 也做 100ms 轮询兜底；
    3. 用命名互斥量 `Local\YuzuSoftLogonChime` + `daemon.logon_marker`（判定：文件修改时间 >= 本次开机时间）
       与守护程序互斥，一次开机只播一次（Win+L 再解锁不重复）；写 `chime_helper.log`。
    助手仅在**开机后 120 秒内启动**时才注册 WTS 并等待解锁（那才是登录触发）；看门狗每 5 分钟拉起的助手
    （开机已超过 120 秒）只负责拉起守护程序后立刻退出——否则 Win+L 解锁会被看门狗助手误播。等待解锁最长 1 小时。
    为什么还要助手而不是守护程序自己监听：实测计划任务 22:33:47 触发、Python 守护程序 22:33:55 才起来
    （登录高压下 pythonw 冷启动要 ~8 秒），用户输 PIN 的解锁通知在它注册 WTS 之前就到了 → 漏播（“干脆不播放”）。
    助手启动 32ms 就拉起守护程序、自己 0.3 秒内已注册好 WTS，赶得上解锁瞬间。
    除此之外守护程序自己仍保留 WTS 监听 + 桌面切换兜底（助手不存在或失败时由它补播）。
    - 已修正的两次错误时机（留作记录）：① 按 explorer 创建时间判定“刚登录”——Win11 在 PIN 锁屏界面时 explorer 已在后台启动
      （22:22:30），导致输 PIN 前就响；② 少用 WTS 但 python 启动太慢，解锁通知到了还没注册，干脆不响。
    - 配置：`logon_chime.ini`（第 1 行 pythonw.exe，第 2 行 settings_sound_daemon.pyw，第 3 行起候选登录音 WAV；
      随机模式列出随机池各角色的 yuzu WAV，助手随机挑一条）。`install_autostart` / 管理器“应用”时会按当前角色重写该文件。
  - 关机音被切断的根因：系统在注销时**异步**播 `WindowsLogoff`，放一半会话就被结束。现在守护程序持有一个隐藏的顶层窗口，
    在 `WM_ENDSESSION` 里**同步**播放（`PlaySound` 阻塞到播完才返回，系统会等它处理完消息再继续），告别音 1 秒多，远在系统
    给应用的宽限期内。
  - 因此 `WindowsLogon` / `WindowsLogoff` 两个注册表事件改为静音（避免双重播放），随机模式下这两个音也每次真随机。
  - 已废弃的做法（留作记录）：HKCU Run + `--chime` 快速通道（Run 键在 Win11 的 PIN 界面阶段不执行，实测未运行；已从 CLI 与
    `install_autostart` 移除并清掉 Run 键）。
- **保活：计划任务**（`--install` / `daemon autostart`，任务名 `YuzuSoftSoundDaemon`）：
  登录触发器（立即，不延迟）+ 每 5 分钟看门狗（已在运行则由命名互斥量直接静默退出）+ 崩溃后 1 分钟内自动重启（最多 999 次）
  + 不限制运行时长（默认 72 小时会被 Task Scheduler 停掉）+ 电池模式也运行。
  **“停止守护程序”会同时暂停计划任务**（否则 1～5 分钟内会被拉起来），“启动”会重新启用；管理器状态栏显示
  “自启：计划任务·已启用 / 计划任务·已停用”。
- **已静音的 11 个注册表事件**（`silent: true`）：Close、Open、
  `MenuCommand`、`SystemAsterisk`、`SystemNotification`（见下），
  `Minimize`、`Maximize`、`RestoreUp`、`RestoreDown`（见上），
  `WindowsLogon`、`WindowsLogoff`（见上，改由守护程序播放）。
  静音值是 0 帧 WAV（见上条“静音事件用 0 帧 WAV”）。前五个的原因：这些事件被本机后台程序频繁误触发（WorkBuddy 每 5 秒触发 Close；
  另有后台程序触发 Open/Menu/系统通知类，每次约 0.68s 提示音），而注册表 PlaySound
  通道无法区分“真实用户操作”和“后台程序触发”，故改为静音。静音后连续 3.5 分钟监听
  系统通道为 0 次发声。真实退出的反馈由守护程序合并触发器提供。
- Windows 11 “设置”是 WinUI/UWP 应用，不触发传统 `AppEvents\Open` 事件，
  所以“打开设置播放 roka_system”由守护程序监听前台窗口实现（含 UWP ApplicationFrameHost 包装）。
  识别方式：前台事件 hook（快速路径）+ 150ms 轮询（兜底），上升沿触发。原因是设置窗口的边框
  （ApplicationFrameHost）先成为前台、SystemSettings 子窗口要晚几百毫秒才挂上，只靠前台事件
  会漏掉（用户自己冷启动打开必漏）。停留在设置期间不会重复播放。
  自测：`D:\Application\Python3148\python.exe test_poll.py`（不抢前台焦点，模拟切换）。

## 恢复

```powershell
python win_sound_changer.py restore     # 恢复 72 个事件原始设置
python settings_sound_daemon.pyw --stop             # 停守护
python settings_sound_daemon.pyw --remove-autostart # 取消自启
```
