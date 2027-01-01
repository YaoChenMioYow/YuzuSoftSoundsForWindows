# 千恋＊万花 · Windows 系统音效（C# / Blazor Hybrid）

> Senren＊Banka system voices for Windows —— 把 Windows 的系统事件音效整体替换为《千恋＊万花》角色的系统语音。
> 支持角色切换、随机池、自定义程序触发器、后台守护，以及首次启动自动解包游戏音频。

![界面预览](https://github.com/YaoChenMioYow/YuzuSoftSoundsForWindows/blob/main/docs/screenshot.png?raw=true)

本版本已将项目主体从 Python/tkinter 重写为 **.NET 10（C#）+ WPF + Blazor Hybrid（Razor 组件）+ Microsoft Fluent UI Blazor 4.14**，并集成 GARbro 解包工具。
界面遵循 Fluent 2 与 Argus 的“Less is more”精简风格：原生 Windows 标题栏（显示当前页标题）、`FluentDesignTheme`（`Mode="System"` 跟随系统深浅色、唯一强调色 `#0F6CBD`）、`FluentNavMenu` / `FluentNavLink` 侧边导航（2px 细竖线 + 中性底色选中态）、`FluentDataGrid` 紧凑表格、可折叠的底部守护状态栏。
原 Python 实现完整保留在 `windows_sound_changer/` 中作为参考，未删除。

## 功能

- **72 个 Windows 系统事件**替换为游戏音效（`HKCU\AppEvents\Schemes\Apps`，仅当前用户、无需管理员、一键备份 / 恢复）
  - 其中 11 个事件使用 **0 帧静音 WAV（44 字节）**：播放时不建立活跃音频会话，不会导致 Wallpaper Engine 等误判“有程序在播放声音”
  - 登录 / 解锁 / 注销 / UAC / 退出 / 激活文档 → 当前角色的语音（`yuzu / load / goodbye / dialog / end / text`）
  - 通知 / 邮件 / 闹钟 / 来电 → 游戏手机音效；窗口 / 菜单 / 设备 → 游戏 UI 音
- **10 名角色**（芦花 roka、芳乃 yoshino、茉子 mako、丛雨 murasame、蕾娜 lena、小春 koharu、三叶 mizuha、廉太郎 rentarou、玄十郎 genjurou、安晴 yasuharu）一键切换
  - 所有角色 × 标签的 WAV 在首次应用时预转好（`voice__<char>__<tag>.wav`），之后切换只需改注册表指向
- **随机角色模式 + 随机池**：只从池内随机，池为空回退到全部角色；守护程序播放的触发音每次真随机，注册表事件按间隔轮换
- **自定义程序触发器**：打开任意程序（按进程名）时播放语音——可以是已启用的角色语音标签（如 `code.exe → text`），也可以是你自己的音频/视频文件（ogg / mp3 / wav / flac / m4a / mp4 / mov / mkv 等，ffmpeg 取音轨转 WAV）
- **C# 后台守护程序**（`YuzuSoftSoundsForWindows.Daemon.exe`）
  - 打开设置 / 记事本 / 自定义程序（前台上升沿 + 150ms 轮询兜底 UWP 子窗口）
  - 开始菜单真正拉起才响（`StartMenuExperienceHost` 的 CoreWindow uncloak，WinEvent + 轮询）
  - 开机登录 / 解锁音：`WTS_SESSION_UNLOCK` / `WTS_SESSION_LOGON` + `OpenInputDesktop`（Winlogon→Default）兜底，命名互斥量 + 本次开机标记保证一次开机只播一次
  - 关机 / 注销音：隐藏顶层窗口在 `WM_ENDSESSION` 中**同步播放**（系统会等待窗口处理完消息，不会播到一半被切断）
  - 窗口最小化 / 还原：WinEvent `MINIMIZESTART / MINIMIZEEND`（合并窗口 0.2s / 同窗口防抖 0.25s）；最大化 / 取消最大化：前台 `IsZoomed` 边沿（冷却 0.45s）
  - 真实程序退出音：三层合并（ignore 名单 / 可见窗口快照过滤 / 同名 2.5s + 全局 1.5s 窗口）
  - 方案文件热重载、命名管道状态接口（`\\.\pipe\YuzuSoftSoundsForWindows.Daemon`）、单实例互斥量
  - 保活计划任务 `YuzuSoftSoundDaemon`：登录触发 + 每 5 分钟看门狗 + 崩溃 1 分钟重启 × 999 + 无运行时长上限
- **首次启动自动解包**：集成 GARbro 解包助手，首次运行选择游戏目录后自动提取 `voice / bgm / data(se) / patch` 四个档案
- **替换表单**：Markdown / CSV / HTML 三种格式（HTML 内置 `<audio>` 可直接试听转换后的 WAV）

## 下载（Releases 绿色便携版）

前往仓库的 [**Releases**](https://github.com/YaoChenMioYow/YuzuSoftSoundsForWindows/releases) 页面下载最新的 `YuzuSoftSoundsForWindows-v*-win-x64.zip`：

1. 解压到任意非中文特殊字符过深的路径（如 `D:\Apps\YuzuSoftSoundsForWindows\`）。
2. 压缩包已包含自包含的 .NET 10 运行时与内置解包助手（`extractor/`），**无需安装 .NET 运行时**；需要 Windows 10/11 自带的 WebView2 运行时（Win11 默认有）。
3. 双击 `YuzuSoftSoundsForWindows.exe` 启动：
   - 首次启动进入介绍页与音频准备页，选择你的《千恋＊万花》游戏根目录（含 `voice.xp3 / bgm.xp3 / data.xp3` 与 `SenrenBanka.exe`）自动解包。
   - 解包完成后进入管理界面，选择角色点击「应用当前选择」即可替换系统音效。
4. 下次启动：若你不想再看介绍页，可在介绍页、音频准备页或「设置 → 个性化」勾选 **「不再显示引导页」**，以后打开直接进入管理界面（若音频尚未就绪会自动打开音频准备页，可在设置页关闭此选项恢复引导）。
5. 首次应用转码需要 **ffmpeg**：把 `ffmpeg.exe` 与 `ffprobe.exe` 放到程序同目录（或系统 PATH，或设环境变量 `FFMPEG`）。

绿色便携包**不包含**任何《千恋＊万花》游戏音频素材；解包底层使用 GARbro（MIT 许可）。

## 环境要求

从源码构建：
- Windows 10 / 11（x64）
- **.NET 10 SDK**
- **Microsoft Edge WebView2 Runtime**（Windows 11 默认已安装）

图标说明：窗口标题栏、任务栏与可执行文件图标优先使用 `windows_sound_changer/manager_roka.ico`（构建时从 `src/YuzuSoftSoundsForWindows/Assets/manager_roka.ico` 条件嵌入；该文件派生自游戏 CG，已通过 `.gitignore` 排除不入库）。没有该文件的仓库克隆会回退到原创的 `Assets/manager.ico`，绿色发布包也使用原创图标以确保不含游戏 CG 素材。
- **ffmpeg / ffprobe**（在 PATH 中，或放在 `D:\Application\ffmpeg-8.1-essentials_build\bin\`、`C:\ffmpeg\bin\`、`C:\Program Files\ffmpeg\bin\`，或设置环境变量 `FFMPEG`）
- **GARbro 程序集**（不入库）：放在 `tools/GARbro/` 下，需包含：
  - `GameRes.dll`、`ArcFormats.dll`、`ArcLegacy.dll`、`ArcExtra.dll`
  - `NAudio.dll`、`Net20.dll`、`ICSharpCode.SharpZipLib.dll`、`NVorbis.dll`（解包助手编译与运行所需）
  - `GameData\Formats.dat`
- 《千恋＊万花》正版游戏目录（包含 `voice.xp3 / bgm.xp3 / data.xp3 / patch.xp3` 与 `SenrenBanka.exe`）

> GARbro 程序集版权归 morkt 所有（MIT 许可），可从 https://github.com/morkt/GARbro 的 Releases 下载 `GARbro-1.5.44` 并解压到 `tools/GARbro/`。

## 构建与运行

```powershell
# 还原依赖 + 构建整个解决方案（含解包助手与守护程序）
dotnet build YuzuSoftSoundsForWindows.sln -c Release

# 运行测试（19 个单元 / 集成测试）
dotnet test tests/YuzuSoftSoundsForWindows.Tests/YuzuSoftSoundsForWindows.Tests.csproj

# 启动主程序（WPF + Blazor Hybrid）
dotnet run --project src/YuzuSoftSoundsForWindows -c Release
```

构建主程序后会自动把以下内容复制到主程序输出目录（如 `bin/Release/net10.0-windows10.0.19041.0/`）：

- `extractor/`：解包助手 `YuzuArchiveExtractor.exe`（.NET Framework 4.8，由 Windows 自带运行时执行）+ GARbro DLL 与 `Formats.dat`
- `YuzuSoftSoundsForWindows.Daemon.exe` 及其依赖 dll（守护程序，也放在同目录下）
- `templates/scheme_template.json`

也可以用命令行直接操作：

```powershell
$app = "src/YuzuSoftSoundsForWindows/bin/Release/net10.0-windows10.0.19041.0/YuzuSoftSoundsForWindows.exe"
& $app --cli status                                      # 查看当前角色 / 应用状态 / 守护状态 / 音频就绪情况
& $app --cli apply --char murasame                       # 切换到丛雨并应用（自动转码 + 写注册表 + 重启守护）
& $app --cli apply --char random --pool roka,lena --interval 30
& $app --cli extract --game "E:\Game\千恋＊万花" --out ".\extracted_audio"
& $app --cli restore                                     # 恢复原始系统音效并停止守护
```

守护程序本身也支持命令行：

```powershell
$daemon = "src/YuzuSoftSoundsForWindows/bin/Release/net10.0-windows10.0.19041.0/YuzuSoftSoundsForWindows.Daemon.exe"
& $daemon --status             # 查看是否运行、自启方式
& $daemon --install            # 安装开机自启计划任务（失败回退 HKCU Run）
& $daemon --remove-autostart   # 删除自启计划任务
& $daemon --stop               # 停止守护并暂停计划任务（防止看门狗把它拉起来）
```

## 首次使用端到端流程

1. **第 1 页 Home（项目介绍）**
   - 展示项目功能、三步流程，以及“本仓库不包含任何游戏素材，音频将从你拥有的正版游戏目录本地解包”的说明。
   - 点击 **「开始使用」**（或顶栏第 2 步）进入 Setup。
2. **第 2 页 Setup（音频准备）**
   - 自动检测 `extracted_audio/`（可用环境变量 `YUZU_AUDIO_ROOT` 覆盖）下的 `voice / bgm / se / patch`。
   - 就绪条件：`voice` 与 `bgm` 有可用音频文件，且方案需要的 10 角色 × 8 标签共 **80 个角色语音文件齐全**。
   - **已就绪**：显示「音频已就绪」与文件统计，点击 **「进入管理界面」**。
   - **未就绪**：点击 **「选择游戏目录…」**（WPF `OpenFolderDialog`）选择包含 `voice.xp3` 的游戏根目录，或在输入框粘贴路径点「校验并解包」：
     - 校验目录是否存在、`voice.xp3 / bgm.xp3 / data.xp3` 是否存在、`SenrenBanka.exe` 是否存在（GARbro 用它识别 YuzuSoft 加密方案）。
     - 校验失败显示具体缺失项并允许重新选择；校验通过**自动开始解包**。
     - 解包过程中显示整体进度条、当前档案与进度、当前文件名、实时日志（可折叠）和 **「取消解包」** 按钮（取消会杀掉解包子进程）。
     - 输出到 `extracted_audio/` 下约定子目录：`voice.xp3 → voice/`、`bgm.xp3 → bgm/`、`data.xp3 → se/`、`patch.xp3 → patch/`。
     - 解包完成后重新扫描校验，确认就绪后自动进入第 3 页。
3. **第 3 页 Dashboard（管理界面）**
   - 左侧侧边导航：**概览 / 角色选择 / 随机池 / 触发器 / 守护程序 / 替换表单 / 恢复（危险区）**。
   - **角色选择**：10 张角色卡片 + 随机角色卡片，显示角色中文名、id、语音数量和当前选中态，底部有各标签的试听。
   - **随机池**：卡片右上角勾选是否进池，支持全选 / 清空、轮换间隔设置。
   - **触发器**：增删改查自定义程序触发器（支持 3 秒倒计时抓取前台程序、试听、自定义语音文件导入与转码验证）；列表展示内置触发器。
   - **概览**：当前角色与事件应用状态、未应用更改提示、可搜索/分类筛选的替换预览表（点击行查看理由、双击或点 ▶ 试听）。
   - **守护程序**：启停 / 重启 / 安装或取消开机自启（计划任务）、查看守护日志。
   - **替换表单**：生成并打开 Markdown / CSV / HTML，页面内可预览 Markdown。
   - **恢复**：恢复原始系统音效（二次确认，详细说明后果）、停止守护程序、管理开机自启。

## 目录结构

```
.
├── YuzuSoftSoundsForWindows.sln
├── src/
│   ├── YuzuSoftSoundsForWindows.Shared/        共享模型（Scheme / Trigger / State / Progress / Result），无平台依赖
│   ├── YuzuSoftSoundsForWindows.Core/          核心服务与接口（全部平台能力通过接口注入）
│   │   ├── Services/
│   │   │   ├── SoundSchemeService.cs           ISoundSchemeService：模板渲染、随机池、自定义触发器规范化
│   │   │   ├── AudioPrepService.cs             IAudioPrepService：ffmpeg 转码缓存、0 帧静音 WAV、自定义语音导入
│   │   │   ├── RegistrySoundService.cs         IRegistrySoundService：HKCU AppEvents 读写、备份/恢复
│   │   │   ├── SoundManagerService.cs          ISoundManagerService：应用、恢复、状态汇总、MD/CSV/HTML 表单
│   │   │   ├── GarbroExtractorService.cs       IArchiveExtractorService：目录校验、就绪检测、调用解包助手
│   │   │   ├── DaemonControlService.cs         IDaemonControlService：守护启停、计划任务、命名管道查询
│   │   │   └── AudioPlayerService.cs           试听播放
│   │   └── Interop/NativeMethods.cs            Win32 P/Invoke（WinEvent / DWM / WTS / PlaySound 等）
│   ├── YuzuSoftSoundsForWindows.ExtractorHelper/
│   │   └── Program.cs                          解包助手（.NET Framework 4.8，直接引用 GARbro GameRes API）
│   ├── YuzuSoftSoundsForWindows.Daemon/        后台守护程序（C# 重写，对应 settings_sound_daemon.pyw）
│   │   ├── DaemonCore.cs                       前台 / 最小化 / 最大化 / 开始菜单 / 登录 / 关机 / 退出合并 / 轮换
│   │   ├── PlayerAndExitWatcher.cs             播放器、ExitMerger 合并器、进程退出监听
│   │   ├── DaemonPipeServer.cs                 命名管道状态服务
│   │   └── DaemonAutostart.cs                  计划任务 XML 与安装/卸载
│   └── YuzuSoftSoundsForWindows/               WPF + Blazor Hybrid 主程序（net10.0-windows10.0.19041.0）
│       ├── MainWindow.xaml                     宿主 Window，内含 BlazorWebView
│       ├── Program.cs                          DI 注入 + WPF 启动 + --cli 命令行
│       ├── Platform/FolderPickerService.cs     WPF OpenFolderDialog / OpenFileDialog 实现
│       ├── Components/Pages/                   Home.razor / Setup.razor / Dashboard.razor
│       ├── Components/Shared/                  Shell（顶栏 + 侧边导航）、ConfirmDialog、CustomTriggerEditor
│       ├── AppState.cs                         页面导航状态、音频就绪缓存、Toast 服务
│       └── wwwroot/                            index.html、纯 CSS 设计系统（app.css）、少量 JS
├── tests/YuzuSoftSoundsForWindows.Tests/       xUnit 测试（路径校验、备份恢复、渲染、WAV、合并器、解包）
├── tools/
│   ├── AudioExtractor.cs                       原解包工具源码（保留）
│   └── GARbro/                                 GARbro 程序集（.gitignore 排除，不入库）
├── windows_sound_changer/                      原 Python 实现（完整保留，作参考）+ 运行时共享数据目录
│   └── scheme_template.json                    72 事件与触发器模板（C# 版本共用此文件）
└── extracted_audio/                            解包出的游戏音频（.gitignore 排除，不入库）
```

## 运行时数据目录约定

C# 版本默认沿用 `windows_sound_changer/` 作为数据目录（`DataDir`），与旧 Python 版共享：
`scheme_map.json`、`manager_state.json`、`wav_cache/`、`backup/baseline_backup.json`、`reports/`、`custom_sounds/`、`daemon.log`。

解包音频默认放在工作区根的 `extracted_audio/`。

可用环境变量覆盖目录：
- `YUZU_WORKSPACE`：项目/工作区根目录
- `YUZU_DATA_DIR`：数据目录（默认 `<workspace>/windows_sound_changer`）
- `YUZU_AUDIO_ROOT`：解包音频目录（默认 `<workspace>/extracted_audio`）
- `YUZU_START_PAGE`：启动时强制打开的页面（`home` / `setup` / `dashboard`，主要用于调试与自动化测试）

> 注意：如果你在同一台机器上从 Python 版切换到 C# 版，建议在 C# 管理器里点一次「应用当前选择」（或「启动守护程序」），
> 它会把保活计划任务 `YuzuSoftSoundDaemon` 的执行程序更新为 C# 的 `YuzuSoftSoundsForWindows.Daemon.exe`
> （原先 Python 版的任务动作指向 `YuzuLogonChime.exe` + `pythonw.exe`）。切换回旧 Python 版时执行
> `python windows_sound_changer/settings_sound_daemon.pyw --install` 即可恢复旧计划任务。

## 说明与版权

- 本仓库**不包含任何游戏音频、图像素材**；`.gitignore` 已排除 `extracted_audio/` 与 `tools/GARbro` 二进制。
- 《千恋＊万花》及其语音的版权归 [Yuzu-soft](https://yuzu-soft.com/) 所有，本项目仅供个人学习与自用，请勿分发素材。
- 解包工具底层使用 GARbro（MIT 许可）的 GameRes 程序集，通过独立的 .NET Framework 4.8 子进程运行，不影响游戏目录里的任何文件（只读取 `.xp3` 并写到 `extracted_audio/`）。
