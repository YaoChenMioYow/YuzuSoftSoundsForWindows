# 千恋＊万花 · Windows 系统音效

> Senren＊Banka system voices for Windows —— 把 Windows 的系统事件音效整体替换成《千恋＊万花》角色的系统语音，
>带图形管理器：10 名角色一键切换、随机角色 + 随机池、“打开某程序播放某语音”的自定义触发器（也可用自己的语音文件）。

![主界面](docs/screenshot.png)

## 功能

- **72 个 Windows 系统事件**替换为游戏音效（`HKCU\AppEvents\Schemes\Apps`，仅当前用户，无需管理员，可一键恢复）
  - 登录 / 解锁 / 注销 / UAC / 退出 / 激活文档 → 当前角色的语音（`<角色>_yuzu / _load / _goodbye / _dialog / _end / _text`）
  - 通知 / 邮件 / 闹钟 / 来电 → 游戏手机音效；窗口 / 菜单 / 设备 → 游戏 UI 音
- **10 名角色**（芦花、芳乃、茉子、丛雨、蕾娜、小春、三叶、廉太郎、玄十郎、安晴）一键切换；所有角色 × 标签的 WAV
  首次应用时预转好，之后切换只需约 2–3 秒
- **随机角色模式** + **随机池**（只随机池内角色，池空 = 全部）：守护程序播放的触发音每次真随机；注册表事件由守护程序按间隔轮换
- **后台守护程序**（`settings_sound_daemon.pyw`）
  - 打开 Windows 设置 / 记事本 / 开始菜单真正拉起（不是按了 Win 键就响）→ 对应角色语音（含 Win11 UWP 设置窗口的识别，上升沿 + 轮询兜底）
  - 开机登录音 / 关机音由守护程序负责：登录音由计划任务启动的原生小助手 `YuzuLogonChime.exe` 监听系统 `WM_WTSSESSION_CHANGE`
    的 `WTS_SESSION_UNLOCK/LOGON`（输完 PIN 进入桌面那一刻立即播，python 守护冷启动要 8 秒赶不上，助手毫秒级启动并拉起守护；
    explorer 在锁屏界面时就已启动不能当信号；OpenInputDesktop 从 Winlogon 切到 Default 做轮询兜底，一次开机只播一次）；
    关机时在 WM_ENDSESSION 里同步播完告别音再放手，不会被系统切断（本机“播放 Windows 启动声音”是关闭的，注册表方式根本不响）
  - 真实程序退出音，三层合并去重（同名 2.5s / 全局 1.5s / 无窗口后台进程过滤）
  - 窗口最小化 / 最大化 / 还原音对所有程序一致（注册表事件只对走 WM_SYSCOMMAND 的程序发声，微信等自绘标题栏的程序
    根本不触发；已改为守护程序监听系统 WinEvent 统一播放，Win+D 之类批量动作只响一次；合并窗口缩短到 0.2s，人为逐次操作每次都响）
  - 静音事件用 0 帧 WAV（44 字节）：播放时不建立活跃音频会话，不会让 Wallpaper Engine 等“有程序出声就静音壁纸”的功能误判
  - **自定义触发器**：打开任意程序（按进程名）播放一条语音——要么是已启用的角色语音标签，要么是你自己的语音文件
    （ogg / mp3 / wav / flac / m4a / mp4 / mov / mkv 等，ffmpeg 取音轨转 WAV）
- **替换表单**（Markdown / CSV / HTML）列出每个事件替换成了什么、为什么，方便审核
- 保活：计划任务（登录即启动、崩溃 1 分钟内重启、每 5 分钟看门狗、无运行时长限制）、方案热重载、完整的备份 / 恢复

## 环境要求

- Windows 10 / 11（在 Windows 11 上开发验证）
- Python 3.10+，依赖：`pip install -r requirements.txt`（psutil、wmi、comtypes、pycaw、Pillow）
- [ffmpeg](https://ffmpeg.org/)（在 PATH 中，或 `D:\Application\ffmpeg-8.1-essentials_build\bin\`）
- 《千恋＊万花》游戏本体——需要用 GARbro 解包出音频（见下）

## 快速开始

1. **解包音频**：用 [GARbro](https://github.com/morkt/GARbro) 把游戏目录里的 `voice.xp3 / bgm.xp3 / data.xp3 / patch.xp3`
   解到本仓库旁边的 `extracted_audio/`（`tools/AudioExtractor.cs` 是调用 GARbro GameRes API 批量解包的小工具）。
   目录结构应为 `extracted_audio/voice/`、`extracted_audio/se/`、`extracted_audio/bgm/`、`extracted_audio/patch/`。
2. **安装依赖**：`pip install -r requirements.txt`
3. **打开管理器**：双击 `windows_sound_changer/启动管理器.cmd`，或
   ```powershell
   cd windows_sound_changer
   python sound_manager.pyw              # 图形界面
   python sound_manager.pyw set roka     # 命令行：切换到芦花
   ```

详细的目录结构、命令、机制说明与排查记录见 [windows_sound_changer/README.md](windows_sound_changer/README.md)。

## 目录结构

```
.
├── windows_sound_changer/
│   ├── sound_manager.pyw          ★ 管理器（GUI + CLI）：角色 / 随机池 / 自定义触发器 / 应用 / 恢复 / 守护控制
│   ├── win_sound_changer.py       底层：ffmpeg 转码 + 注册表写入 + 备份恢复 + 替换表单
│   ├── settings_sound_daemon.pyw  后台守护程序（打开设置 / 记事本 / 开始菜单 / 登录 / 关机 / 自定义程序 / 程序退出 触发）
│   ├── scheme_template.json       方案模板（角色语音用 {char} 占位）
│   ├── 启动管理器.cmd              双击打开图形界面
│   ├── manager.ico                原创图标（给桌面快捷方式用）
│   └── test_*.py                  自测脚本
├── tools/AudioExtractor.cs        GARbro GameRes API 批量解包工具（C# 源码）
├── scripts/                       解包辅助的 PowerShell 脚本
└── extracted_audio/               解包出的游戏音频（不入库）
```

## 说明

- 本仓库**不包含任何游戏素材**（语音、音乐、图片、图标）；运行时需要的音频请自行从正版游戏解包。
- 《千恋＊万花》及其语音的版权归 [Yuzu-soft](https://yuzu-soft.com/) 所有，本项目仅供个人学习与自用，请勿分发素材。
- 恢复原始系统音效：`python win_sound_changer.py restore`；停止守护：`python settings_sound_daemon.pyw --stop`。
