using System.Globalization;
using System.Net;
using System.Text;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

public interface ISoundManagerService
{
    WorkspacePaths Paths { get; }
    ISoundSchemeService Schemes { get; }
    IAudioPrepService Audio { get; }
    IRegistrySoundService Registry { get; }

    SchemeDocument? CurrentScheme();
    AppStatus GetStatus();
    Task<ApplyResult> ApplyModeAsync(string mode, string? character, int rotateInterval,
        IReadOnlyList<string>? pool, IReadOnlyList<CustomTrigger>? custom,
        IProgress<PrepareProgress>? progress = null, CancellationToken ct = default);
    Task<PrepareResult> PrepareCurrentAsync(SchemeDocument scheme, bool force = false,
        IProgress<PrepareProgress>? progress = null, CancellationToken ct = default);
    void WriteSchemeFile(SchemeDocument scheme);
    (int Applied, List<string> Warnings) ApplySchemeToRegistry(SchemeDocument scheme, bool createBaseline = true);
    RestoreResult RestoreBaseline();
    bool HasBaselineBackup { get; }
    List<SoundStatusRow> CollectStatus(SchemeDocument scheme);
    ReportResult GenerateReport(SchemeDocument scheme);
    string? PlayWavPath(SoundStatusRow row);
}

public sealed class SoundManagerService : ISoundManagerService
{
    private readonly WorkspacePaths _paths;
    private readonly ISoundSchemeService _schemes;
    private readonly IAudioPrepService _audio;
    private readonly IRegistrySoundService _registry;

    public SoundManagerService(WorkspacePaths paths, ISoundSchemeService schemes,
        IAudioPrepService audio, IRegistrySoundService registry)
    {
        _paths = paths;
        _schemes = schemes;
        _audio = audio;
        _registry = registry;
    }

    public WorkspacePaths Paths => _paths;
    public ISoundSchemeService Schemes => _schemes;
    public IAudioPrepService Audio => _audio;
    public IRegistrySoundService Registry => _registry;
    public bool HasBaselineBackup => File.Exists(_paths.BaselineBackup);

    public SchemeDocument? CurrentScheme() => _schemes.CurrentScheme();

    public void WriteSchemeFile(SchemeDocument scheme)
    {
        Directory.CreateDirectory(_paths.DataDir);
        var tmp = _paths.SchemePath + ".tmp";
        File.WriteAllText(tmp, JsonDefaults.Serialize(scheme), new UTF8Encoding(false));
        File.Move(tmp, _paths.SchemePath, overwrite: true);
    }

    public async Task<PrepareResult> PrepareCurrentAsync(SchemeDocument scheme, bool force = false,
        IProgress<PrepareProgress>? progress = null, CancellationToken ct = default)
    {
        return await _audio.PrepareAsync(scheme, force, progress, ct);
    }

    public async Task<ApplyResult> ApplyModeAsync(string mode, string? character, int rotateInterval,
        IReadOnlyList<string>? pool, IReadOnlyList<CustomTrigger>? custom,
        IProgress<PrepareProgress>? progress = null, CancellationToken ct = default)
    {
        var state = _schemes.LoadState();
        if (string.IsNullOrEmpty(character)) character = state.Character ?? _schemes.DefaultCharacter;
        if (string.Equals(mode, "fixed", StringComparison.OrdinalIgnoreCase) &&
            !CharacterCatalog.Ids.Contains(character))
        {
            throw new InvalidOperationException($"未知角色 '{character}'，可选：{string.Join(", ", CharacterCatalog.Ids)} 或 random");
        }
        var customList = custom != null ? _schemes.NormalizeCustomTriggers(custom) : state.CustomTriggers;
        var normalizedPool = _schemes.NormalizePool(pool ?? state.RandomPool).ToList();
        var scheme = _schemes.Render(mode, character, rotateInterval, pool: normalizedPool, custom: customList);
        WriteSchemeFile(scheme);

        var prep = await _audio.PrepareAsync(scheme, force: false, progress, ct);
        var (applied, warnings) = ApplySchemeToRegistry(scheme);
        _schemes.SaveState(new ManagerState
        {
            Mode = mode == "random" ? "random" : "fixed",
            Character = character,
            RotateInterval = rotateInterval,
            RandomPool = normalizedPool,
            CustomTriggers = customList.ToList(),
        });
        return new ApplyResult
        {
            Applied = applied,
            Total = scheme.Events.Count,
            BaselineBackup = _paths.BaselineBackup,
            Warnings = warnings,
            Prepare = prep,
        };
    }

    public (int Applied, List<string> Warnings) ApplySchemeToRegistry(SchemeDocument scheme, bool createBaseline = true)
    {
        var warnings = new List<string>();
        if (createBaseline && !File.Exists(_paths.BaselineBackup))
        {
            try
            {
                var backup = _registry.CreateBackup(scheme, _paths.SchemePath);
                Directory.CreateDirectory(_paths.BackupDir);
                File.WriteAllText(_paths.BaselineBackup, JsonDefaults.Serialize(backup), new UTF8Encoding(false));
            }
            catch (Exception ex)
            {
                warnings.Add($"建立原始备份失败：{ex.Message}");
            }
        }
        int applied = 0;
        foreach (var ev in scheme.Events)
        {
            var wav = Path.Combine(_paths.WavDir, AudioPaths.EventWavName(ev.Key, ev));
            if (!File.Exists(wav))
            {
                warnings.Add($"{ev.Key} 缺少 WAV，跳过：{wav}");
                continue;
            }
            try
            {
                _registry.WriteValue(AudioPaths.KeyToRegSubkey(ev.Key), wav);
                applied++;
            }
            catch (Exception ex)
            {
                warnings.Add($"写入 {ev.Key} 注册表失败：{ex.Message}");
            }
        }
        var schemeName = string.IsNullOrEmpty(scheme.SchemeName) ? "Custom Sound Scheme" : scheme.SchemeName!;
        try
        {
            _registry.WriteValue(AudioPaths.RegSchemesKey, schemeName);
            _registry.WriteValue($@"{AudioPaths.RegNamesKey}\{schemeName}", schemeName);
        }
        catch (Exception ex)
        {
            warnings.Add($"设置方案名称失败（不影响音效替换）：{ex.Message}");
        }
        return (applied, warnings);
    }

    public RestoreResult RestoreBaseline()
    {
        if (!File.Exists(_paths.BaselineBackup))
            throw new InvalidOperationException($"找不到备份文件：{_paths.BaselineBackup}");
        var backup = JsonDefaults.Deserialize<BackupDocument>(File.ReadAllText(_paths.BaselineBackup))
                     ?? throw new InvalidOperationException("备份文件格式无效");
        _registry.RestoreBackup(backup);
        return new RestoreResult { Restored = backup.Events.Count, Backup = _paths.BaselineBackup };
    }

    public AppStatus GetStatus()
    {
        var sch = CurrentScheme();
        var applied = 0;
        var total = 0;
        if (sch != null)
        {
            total = sch.Events.Count;
            foreach (var ev in sch.Events)
            {
                var wav = Path.Combine(_paths.WavDir, AudioPaths.EventWavName(ev.Key, ev));
                var cur = _registry.ReadValue(AudioPaths.KeyToRegSubkey(ev.Key));
                var curPath = cur.Value ?? "";
                if (!cur.Existed) continue;
                if (AudioPaths.NormPath(curPath) == AudioPaths.NormPath(wav)) applied++;
                else if (sch.ModeOrDefault == "random" && ev.CharVariant == true)
                {
                    var name = AudioPaths.PathBaseName(curPath);
                    if (name.StartsWith("voice__", StringComparison.OrdinalIgnoreCase) &&
                        name.EndsWith("__" + (ev.Tag ?? "") + ".wav", StringComparison.OrdinalIgnoreCase))
                        applied++;
                }
            }
        }
        string statusLine;
        if (sch == null)
        {
            statusLine = "尚未应用方案";
        }
        else if (sch.ModeOrDefault == "random")
        {
            var pool = _schemes.NormalizePool(sch.RandomPool);
            var who = $"随机角色（池：{pool.Count} / {CharacterCatalog.Ids.Count} 人，每 {sch.RandomRotateInterval ?? 30}s 轮换）";
            // 池为空 = 全部角色
            if (pool.Count == 0) who = $"随机角色（池：全部 {CharacterCatalog.Ids.Count} 人，每 {sch.RandomRotateInterval ?? 30}s 轮换）";
            statusLine = $"当前：{who} ｜ 系统事件已应用 {applied}/{total}";
        }
        else
        {
            var c = sch.Character ?? "?";
            statusLine = $"当前：{CharacterCatalog.NameOf(c)} ({c}) ｜ 系统事件已应用 {applied}/{total}";
        }
        return new AppStatus
        {
            Mode = sch?.ModeOrDefault ?? "fixed",
            Character = sch?.Character,
            AppliedEvents = applied,
            TotalEvents = total,
            HasBaselineBackup = HasBaselineBackup,
            StatusLine = statusLine,
        };
    }

    public List<SoundStatusRow> CollectStatus(SchemeDocument scheme)
    {
        var baselineEvents = new Dictionary<string, BackupEventEntry>();
        try
        {
            if (File.Exists(_paths.BaselineBackup))
            {
                var b = JsonDefaults.Deserialize<BackupDocument>(File.ReadAllText(_paths.BaselineBackup));
                if (b?.Events != null) baselineEvents = b.Events;
            }
        }
        catch
        {
            baselineEvents = new Dictionary<string, BackupEventEntry>();
        }

        var rows = new List<SoundStatusRow>();
        var randomMode = scheme.ModeOrDefault == "random";
        foreach (var ev in scheme.Events)
        {
            var key = ev.Key;
            var wav = Path.Combine(_paths.WavDir, AudioPaths.EventWavName(key, ev));
            var cur = _registry.ReadValue(AudioPaths.KeyToRegSubkey(key));
            var curPath = cur.Value ?? "";
            var applied = cur.Existed && AudioPaths.NormPath(curPath) == AudioPaths.NormPath(wav);
            var currentChar = "";
            if (ev.CharVariant == true)
            {
                var name = AudioPaths.PathBaseName(curPath);
                if (name.StartsWith("voice__", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = name[..^4].Split("__");
                    if (parts.Length == 3) currentChar = parts[1];
                }
                if (randomMode && !string.IsNullOrEmpty(currentChar))
                    applied = name.Equals(AudioPaths.VoiceVariantWavName(currentChar, ev.Tag ?? ""), StringComparison.OrdinalIgnoreCase);
            }
            var orig = baselineEvents.TryGetValue(key, out var origInfo) ? origInfo.Value : cur.Value;
            var sourcePath = AudioPaths.ResolveSource(_paths.AudioRoot, ev.Source);
            double duration;
            if (ev.Silent == true) duration = 0;
            else if (File.Exists(wav)) duration = AudioTools.WavDuration(wav);
            else duration = AudioTools.SourceDuration(sourcePath);
            rows.Add(new SoundStatusRow
            {
                Kind = "系统事件",
                Key = key,
                Display = key.Replace("/", "\\"),
                Title = ev.TitleZh,
                Source = ev.Source,
                SourcePath = sourcePath,
                CharVariant = ev.CharVariant == true,
                Tag = ev.Tag ?? "",
                Character = ev.Character ?? "",
                Silent = ev.Silent == true,
                CurrentChar = currentChar,
                WavPath = wav,
                WavRel = "../wav_cache/" + Path.GetFileName(wav),
                Duration = duration,
                Why = (ev.Why ?? "").Replace("{char_name}", string.IsNullOrEmpty(ev.Character) ? "随机角色" : CharacterCatalog.NameOf(ev.Character)),
                Original = orig ?? "",
                Current = curPath,
                Applied = applied,
                WavExists = File.Exists(wav),
            });
        }

        foreach (var tr in scheme.Triggers)
        {
            var tid = tr.Id;
            var wav = Path.Combine(_paths.WavDir, AudioPaths.TriggerWavName(tid, tr));
            var enabled = tr.Enabled ?? true;
            string display = tr.Custom == true
                ? $"自定义: {tr.Match}" + (enabled ? "" : "（已停用）")
                : $"trigger:{tid} ({tr.Match})";
            var sourcePath = AudioPaths.ResolveSource(_paths.AudioRoot, tr.Source);
            double duration;
            if (File.Exists(wav)) duration = AudioTools.WavDuration(wav);
            else duration = AudioTools.SourceDuration(sourcePath);
            rows.Add(new SoundStatusRow
            {
                Kind = "触发器",
                Key = $"trigger:{tid}",
                Display = display,
                Title = tr.TitleZh,
                Enabled = enabled,
                Custom = tr.Custom == true,
                Source = tr.Source,
                SourcePath = sourcePath,
                CharVariant = tr.CharVariant == true,
                Tag = tr.Tag ?? "",
                Character = tr.CharVariant == true ? (randomMode ? "随机" : tr.Character ?? "") : "",
                CurrentChar = "",
                WavPath = wav,
                WavRel = "../wav_cache/" + Path.GetFileName(wav),
                Duration = duration,
                Why = (tr.Why ?? "").Replace("{char_name}", string.IsNullOrEmpty(tr.Character) ? "随机角色" : CharacterCatalog.NameOf(tr.Character)),
                Original = "(后台触发器，不写入注册表)",
                Current = "",
                Applied = null,
                WavExists = File.Exists(wav),
            });
        }
        return rows;
    }

    public ReportResult GenerateReport(SchemeDocument scheme)
    {
        Directory.CreateDirectory(_paths.ReportDir);
        var rows = CollectStatus(scheme);
        var events = rows.Where(r => r.Kind == "系统事件").ToList();
        var triggers = rows.Where(r => r.Kind == "触发器").ToList();
        var appliedEvents = events.Count(r => r.Applied == true);
        var now = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        var schemeName = scheme.SchemeName ?? "";

        var csvPath = Path.Combine(_paths.ReportDir, "替换表单.csv");
        using (var sw = new StreamWriter(csvPath, false, new UTF8Encoding(true)))
        {
            sw.WriteLine(CsvRow("序号", "类别", "Windows事件/触发器", "中文说明", "原系统声音", "角色", "新声音源文件",
                "输出WAV", "时长(秒)", "状态", "替换理由/对应关系"));
            var idx = 1;
            foreach (var r in rows)
            {
                var status = r.Kind == "系统事件" ? (r.Applied == true ? "已应用" : "未应用") : "需后台守护程序";
                sw.WriteLine(CsvRow(idx.ToString(), r.Kind, r.Display, r.Title,
                    string.IsNullOrEmpty(r.Original) ? "" : Path.GetFileName(r.Original),
                    string.IsNullOrEmpty(r.Character) ? (r.CharVariant ? "" : "—") : r.Character,
                    r.Source, Path.GetFileName(r.WavPath), r.Duration.ToString("F2", CultureInfo.InvariantCulture), status, r.Why));
                idx++;
            }
        }

        var md = new List<string>
        {
            $"# Windows 系统音效替换表单 — {schemeName}",
            "",
            $"- 生成时间：{now}",
            "- 方案文件：`windows_sound_changer/scheme_map.json`",
            "- 注册表位置：`HKCU\\AppEvents\\Schemes\\Apps`（仅当前用户，无需管理员权限）",
        };
        if (scheme.ModeOrDefault == "random")
        {
            var pool = scheme.RandomPool ?? new List<string>();
            var poolTxt = pool.Count > 0 ? string.Join("、", pool) + $"（{pool.Count} 人）" : "全部角色（池为空）";
            md.Add($"- 角色模式：**随机角色**（随机池：{poolTxt}；守护程序每 {scheme.RandomRotateInterval ?? 30} 秒轮换注册表指向；触发器每次播放随机）");
        }
        else
        {
            md.Add($"- 角色模式：固定角色 **{scheme.Character}**");
        }
        md.Add($"- 系统事件：共 {events.Count} 项，已应用 {appliedEvents} 项");
        md.Add($"- 后台触发器：{triggers.Count} 项（打开设置 / 打开记事本 / 开始菜单 / 登录 / 关机 / 程序退出 / 窗口最小化·最大化·还原 / 自定义程序）");
        md.Add("- 音频缓存：`windows_sound_changer/wav_cache/`（48 kHz 立体声 16-bit PCM WAV，统一 -6 dB）");
        md.Add("- 原始设置备份：`windows_sound_changer/backup/baseline_backup.json`");
        md.Add("");
        md.Add("> 说明：原系统声音列取自修改前备份；状态“已应用”表示注册表 .Current 已指向 wav_cache 中的新音频。");
        md.Add("> 文件名里的「→」表示语义对应关系；「原系统声音」为空表示 Windows 默认该事件没有声音。");
        md.Add("");
        md.Add("## 一、系统事件替换表");
        md.Add("");
        md.Add("| # | Windows 事件 | 中文含义 | 原系统声音 | 角色 | 新声音（游戏音频） | 时长 | 注册表状态 | 对应理由 |");
        md.Add("|---|---|---|---|---|---|---|---|---|");
        var i = 1;
        foreach (var r in events)
        {
            var orig = string.IsNullOrEmpty(r.Original) ? "（无）" : Path.GetFileName(r.Original);
            var srcName = Path.GetFileName(r.SourcePath);
            var status = r.Applied == true ? "✅ 已应用" : "⬜ 未应用";
            md.Add($"| {i} | `{r.Display}` | {r.Title} | {orig} | {(string.IsNullOrEmpty(r.Character) ? "—" : r.Character)} | `{srcName}`（{r.Source}） | {r.Duration.ToString("F2", CultureInfo.InvariantCulture)}s | {status} | {r.Why} |");
            i++;
        }
        md.Add("");
        md.Add("## 二、后台触发器（设置 / 记事本 / 开始菜单 / 登录 / 关机 / 程序退出 / 窗口状态 / 自定义程序）");
        md.Add("");
        md.Add("| # | 触发器 | 触发条件 | 角色 | 播放音频 | 时长 | 说明 |");
        md.Add("|---|---|---|---|---|---|---|");
        i = 1;
        foreach (var r in triggers)
        {
            md.Add($"| {i} | {r.Title} | `{r.Key}` | {(string.IsNullOrEmpty(r.Character) ? "—" : r.Character)} | `{Path.GetFileName(r.SourcePath)}`（{r.Source}） | {r.Duration.ToString("F2", CultureInfo.InvariantCulture)}s | {r.Why} |");
            i++;
        }
        md.Add("");
        md.Add("## 三、程序退出音合并机制");
        md.Add("");
        md.Add("关闭程序（Close）注册表事件已改为静音（零帧 WAV，见 §三.1）：Windows 的 PlaySound 通道拿不到");
        md.Add("『哪个程序在退出』的信息，无法做系统级合并，且部分常驻软件（如 WorkBuddy）会周期性误触发该事件。");
        md.Add("退出音改由守护程序的 `program-exit` 触发器负责（监听真实进程销毁），三层合并：");
        md.Add("");
        md.Add("1. **同名合并**：同一程序的多个退出信号（多窗口/多子进程）在 merge_window（默认 2.5s）内只播一次");
        md.Add("2. **全局合并**：不同程序在 global_window（默认 1.5s）内接连退出也只播一次");
        md.Add("3. **过滤**：从未拥有可见窗口的后台辅助进程 + 常驻进程名单（ignore）不算『程序退出』");
        md.Add("");
        md.Add("合并参数与忽略名单在 `scheme_map.json` 的 triggers → program-exit 里调整，改完 `apply` 并重启守护程序生效。");
        md.Add("");
        md.Add("### 1. 静音事件为什么用 0 帧 WAV（而不是 0.35s 静音 WAV）");
        md.Add("");
        md.Add("实测 0.35s 全零采样的“静音 WAV”在播放时，Windows 仍会在默认播放设备上建立一个约 0.35s 的**活跃音频会话**；");
        md.Add("Wallpaper Engine 的“其它应用发声时静音壁纸”等功能据此判断“有程序在出声”，导致壁纸声音断断续续。");
        md.Add("改为 44 字节、0 帧的 WAV 后，播放时不会建立任何音频会话（active=0，peak=0），对其它程序完全无感。");
        md.Add("`prepare` 会把旧的静音事件 WAV 自动重建为 0 帧；空字符串虽同样无声，但部分系统路径会回退成默认提示音，故不用。");
        md.Add("");
        md.Add("## 四、如何恢复原始系统音效");
        md.Add("");
        md.Add("```powershell");
        md.Add("cd <项目目录>/windows_sound_changer");
        md.Add("dotnet run --project ../src/YuzuSoftSoundsForWindows -- restore");
        md.Add("```");
        md.Add("");
        md.Add("也可在管理器「恢复」页一键恢复；停止守护程序与取消开机自启同样在该页操作。");
        var mdPath = Path.Combine(_paths.ReportDir, "替换表单.md");
        File.WriteAllText(mdPath, string.Join("\n", md) + "\n", new UTF8Encoding(false));

        var htmlPath = Path.Combine(_paths.ReportDir, "替换表单.html");
        File.WriteAllText(htmlPath, BuildHtmlReport(scheme, rows, events, triggers, appliedEvents, now, schemeName), new UTF8Encoding(false));
        return new ReportResult { MarkdownPath = mdPath, CsvPath = csvPath, HtmlPath = htmlPath, Rows = rows.Count };
    }

    private static string CsvRow(params string[] fields) =>
        string.Join(",", fields.Select(f => "\"" + (f ?? "").Replace("\"", "\"\"") + "\""));

    private static string BuildHtmlReport(SchemeDocument scheme, List<SoundStatusRow> rows,
        List<SoundStatusRow> events, List<SoundStatusRow> triggers, int appliedEvents, string now, string schemeName)
    {
        static string Esc(string? s) => WebUtility.HtmlEncode(s ?? "");
        static string OrigDisp(SoundStatusRow r) => string.IsNullOrEmpty(r.Original) ? "（无）" : Path.GetFileName(r.Original);

        const string css = """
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
.small { font-size: 12px; color: #777; }
audio { height: 28px; width: 170px; vertical-align: middle; }
""";

        var he = new StringBuilder();
        he.Append("<!DOCTYPE html><html lang='zh-CN'><head><meta charset='utf-8'>");
        he.Append($"<title>Windows 系统音效替换表单 — {Esc(schemeName)}</title><style>{css}</style></head><body>");
        he.Append($"<h1>Windows 系统音效替换表单 — {Esc(schemeName)}</h1>");
        he.Append($"<div class='sub'>生成时间：{now} ｜ 注册表：<code>HKCU\\AppEvents\\Schemes\\Apps</code>（仅当前用户） ｜ "
                  + $"系统事件 {events.Count} 项，已应用 {appliedEvents} 项 ｜ 后台触发器 {triggers.Count} 项</div>");
        he.Append("<div class='sub'>每行右侧 <audio> 可直接试听转换后的 WAV（点击播放）。若浏览器禁止加载本地音频，可到 <code>windows_sound_changer/wav_cache/</code> 用播放器打开同名 wav。</div>");

        string Table(List<SoundStatusRow> list, bool includeStatus)
        {
            var sb = new StringBuilder();
            sb.Append("<table><thead><tr><th>#</th><th>Windows 事件 / 触发器</th><th>中文含义</th><th>原系统声音</th><th>角色</th><th>新声音（游戏音频）</th><th>时长</th><th>试听</th>");
            if (includeStatus) sb.Append("<th>状态</th>");
            sb.Append("<th>对应理由</th></tr></thead><tbody>");
            var idx = 1;
            foreach (var r in list)
            {
                var status = includeStatus
                    ? (r.Applied == true ? "<span class='ok'>✅ 已应用</span>" : "<span class='no'>⬜ 未应用</span>")
                    : "";
                var audio = r.WavExists
                    ? $"<audio controls preload='none' src='{Esc(r.WavRel)}'></audio>"
                    : "<span class='small'>未生成</span>";
                sb.Append($"<tr><td>{idx}</td><td><code>{Esc(r.Display)}</code></td><td>{Esc(r.Title)}</td>"
                          + $"<td>{Esc(OrigDisp(r))}</td><td>{Esc(string.IsNullOrEmpty(r.Character) ? (r.CharVariant ? "" : "—") : r.Character)}</td>"
                          + $"<td><code>{Esc(Path.GetFileName(r.SourcePath))}</code><div class='small'>{Esc(r.Source)}</div></td>"
                          + $"<td style='white-space:nowrap'>{r.Duration.ToString("F2", CultureInfo.InvariantCulture)}s</td>"
                          + $"<td>{audio}</td><td>{status}</td><td>{Esc(r.Why)}</td></tr>");
                idx++;
            }
            sb.Append("</tbody></table>");
            return sb.ToString();
        }

        he.Append("<h2>一、系统事件替换表（写入 HKCU\\AppEvents\\Schemes\\Apps）</h2>");
        he.Append(Table(events, true));
        he.Append("<h2>二、后台触发器（打开设置 / 打开记事本 / 开始菜单 / 登录 / 关机 / 程序退出 / 窗口状态 / 自定义程序）</h2>");
        he.Append(Table(triggers, false));
        he.Append("<h2>三、恢复原始音效</h2>");
        he.Append("<p>在管理器「恢复」页点击“恢复原始系统音效”，或执行 <code>dotnet run --project src/YuzuSoftSoundsForWindows -- restore</code> 即可恢复全部原系统音效。</p>");
        he.Append("</body></html>");
        return he.ToString();
    }

    public string? PlayWavPath(SoundStatusRow row) => File.Exists(row.WavPath) ? row.WavPath : null;
}
