using System.Text;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

public interface IArchiveExtractorService
{
    /// <summary>校验游戏目录：是否存在、是否有 voice.xp3 等档案、是否含游戏 exe。</summary>
    ExtractValidationResult ValidateGameDirectory(string? gameDir);

    /// <summary>检测解包产物是否就绪（extracted_audio 下 voice/bgm 等是否有足够音频）。</summary>
    AudioReadiness CheckReadiness();

    /// <summary>扫描任意目录里的音频文件数量与体积。</summary>
    DirectoryInspection InspectDirectory(string? dir);

    /// <summary>每个角色在 extracted_audio/voice 下的语音文件数。</summary>
    IReadOnlyDictionary<string, int> VoiceCountByCharacter();

    /// <summary>异步解包游戏目录中的音频档案到输出目录。支持进度、日志与取消。</summary>
    Task<ExtractResult> ExtractAsync(string gameDir, string outputDir,
        IProgress<ExtractProgress>? progress = null, CancellationToken ct = default);
}

public sealed class GarbroExtractorService : IArchiveExtractorService
{
    /// <summary>约定解包的档案与输出子目录。</summary>
    public static readonly (string Archive, string SubDir, bool Required)[] Archives =
    {
        ("voice.xp3", "voice", true),
        ("bgm.xp3", "bgm", true),
        ("data.xp3", "se", true),
        ("patch.xp3", "patch", false),
    };

    private readonly WorkspacePaths _paths;

    /// <summary>测试 / 部署可覆盖的解包助手路径（留空则按输出目录约定自动查找）。</summary>
    public string? HelperPathOverride { get; set; }

    /// <summary>测试 / 部署可覆盖的 GARbro 目录。</summary>
    public string? GarbroDirOverride { get; set; }

    public GarbroExtractorService(WorkspacePaths paths) => _paths = paths;

    public ExtractValidationResult ValidateGameDirectory(string? gameDir)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var archives = new List<string>();
        var dir = (gameDir ?? "").Trim().Trim('"');

        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
        {
            errors.Add("目录不存在，请重新选择《千恋＊万花》的游戏安装目录。");
            return new ExtractValidationResult { IsValid = false, GameDirectory = dir, Errors = errors };
        }

        foreach (var (archive, _, required) in Archives)
        {
            var path = Path.Combine(dir, archive);
            if (File.Exists(path))
            {
                archives.Add(archive);
            }
            else if (required)
            {
                errors.Add($"缺少音频档案 {archive}。请选择包含 voice.xp3 / bgm.xp3 / data.xp3 的游戏根目录。");
            }
            else
            {
                warnings.Add($"未找到 {archive}，将跳过补丁音效（不影响核心功能）。");
            }
        }

        if (archives.Count == 0)
            errors.Add("所选目录里没有找到任何《千恋＊万花》音频档案（voice.xp3 / bgm.xp3 / data.xp3）。");

        var hasGameExe = File.Exists(Path.Combine(dir, "SenrenBanka.exe"));
        if (!hasGameExe)
        {
            if (archives.Count > 0)
                warnings.Add("目录中未找到 SenrenBanka.exe：GARbro 可能需要它识别加密方案，若解包失败请确认选择的是游戏根目录。");
            if (archives.Count > 0 && !errors.Any(e => e.Contains("语音", StringComparison.Ordinal)))
                errors.Add("无法识别游戏本体：目录中缺少 SenrenBanka.exe，GARbro 无法为加密 XP3 选择正确的解密方案。");
        }

        return new ExtractValidationResult
        {
            IsValid = errors.Count == 0,
            GameDirectory = dir,
            Errors = errors,
            Warnings = warnings,
            Archives = archives,
        };
    }

    public AudioReadiness CheckReadiness()
    {
        var root = _paths.AudioRoot;
        var voiceDir = Path.Combine(root, "voice");
        var bgmDir = Path.Combine(root, "bgm");
        var seDir = Path.Combine(root, "se");
        var patchDir = Path.Combine(root, "patch");

        var voiceCount = CountAudioFiles(voiceDir, recursive: false);
        var bgmCount = CountAudioFiles(bgmDir, recursive: false);
        var seCount = CountAudioFiles(seDir, recursive: false);
        var patchCount = CountAudioFiles(patchDir, recursive: false);

        // 方案用到哪些角色×标签是硬性要求：缺一个就应用不了对应语音
        var required = new List<string>();
        foreach (var ch in CharacterCatalog.Ids)
        {
            foreach (var tag in RequiredVariantTags)
                required.Add($"{ch}_{tag}.ogg");
        }
        var missing = required.Where(f => !File.Exists(Path.Combine(voiceDir, f))).ToList();

        // 最少要求：voice 与 bgm 目录有可用音频，且方案所需的角色语音文件齐全
        var ready = voiceCount > 0 && bgmCount > 0 && missing.Count == 0;
        var summary = ready
            ? $"音频已就绪：voice {voiceCount} 个、bgm {bgmCount} 个、se {seCount} 个、patch {patchCount} 个"
            : $"音频未就绪：voice {voiceCount} 个（需要方案用到的 {required.Count} 个角色×标签语音）、bgm {bgmCount} 个";

        return new AudioReadiness
        {
            IsReady = ready,
            AudioRoot = root,
            VoiceCount = voiceCount,
            BgmCount = bgmCount,
            SeCount = seCount,
            PatchCount = patchCount,
            RequiredVoiceCount = required.Count,
            MissingRequiredCount = missing.Count,
            MissingRequired = missing,
            Summary = summary,
        };
    }

    /// <summary>模板里所有角色语音标签（与 scheme_template.json 保持一致：dialog/end/goodbye/load/senren/system/text/yuzu）。</summary>
    public static readonly string[] RequiredVariantTags =
        { "dialog", "end", "goodbye", "load", "senren", "system", "text", "yuzu" };

    public DirectoryInspection InspectDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
            return new DirectoryInspection { Exists = false, Path = dir ?? "" };
        long bytes = 0;
        int count = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                if (!AudioPaths.ArchiveAudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)) continue;
                count++;
                try { bytes += new FileInfo(f).Length; } catch { }
            }
        }
        catch
        {
            // ignore
        }
        return new DirectoryInspection { Exists = true, Path = dir, AudioFileCount = count, TotalBytes = bytes };
    }

    public IReadOnlyDictionary<string, int> VoiceCountByCharacter()
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var voiceDir = Path.Combine(_paths.AudioRoot, "voice");
        foreach (var ch in CharacterCatalog.Ids) result[ch] = 0;
        if (!Directory.Exists(voiceDir)) return result;
        try
        {
            foreach (var f in Directory.EnumerateFiles(voiceDir, "*.ogg", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileNameWithoutExtension(f);
                var idx = name.IndexOf('_');
                if (idx <= 0) continue;
                var prefix = name[..idx].ToLowerInvariant();
                if (result.ContainsKey(prefix)) result[prefix]++;
            }
        }
        catch
        {
            // ignore
        }
        return result;
    }

    private static int CountAudioFiles(string dir, bool recursive)
    {
        if (!Directory.Exists(dir)) return 0;
        try
        {
            return Directory.EnumerateFiles(dir, "*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Count(f => AudioPaths.ArchiveAudioExtensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        }
        catch
        {
            return 0;
        }
    }

    public async Task<ExtractResult> ExtractAsync(string gameDir, string outputDir,
        IProgress<ExtractProgress>? progress = null, CancellationToken ct = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        void Log(string msg, string stage = "extracting")
            => progress?.Report(new ExtractProgress { Stage = stage, Message = msg, IsLog = true });

        var validation = ValidateGameDirectory(gameDir);
        progress?.Report(new ExtractProgress
        {
            Stage = "validating",
            Message = validation.IsValid ? "游戏目录校验通过" : string.Join("；", validation.Errors),
            IsLog = true,
        });
        if (!validation.IsValid)
        {
            foreach (var err in validation.Errors) Log("错误：" + err, "failed");
            return new ExtractResult { Success = false, Error = string.Join("；", validation.Errors), Duration = sw.Elapsed };
        }
        foreach (var warn in validation.Warnings) Log("提示：" + warn, "validating");

        string? helper;
        if (!string.IsNullOrEmpty(HelperPathOverride))
        {
            helper = File.Exists(HelperPathOverride) ? HelperPathOverride : null;
            if (helper == null)
            {
                string err = "指定的解包助手不存在：" + HelperPathOverride;
                Log("错误：" + err, "failed");
                return new ExtractResult { Success = false, Error = err, Duration = sw.Elapsed };
            }
        }
        else
        {
            helper = ResolveHelper(out var helperError);
            if (helper == null)
            {
                Log("错误：" + helperError, "failed");
                return new ExtractResult { Success = false, Error = helperError, Duration = sw.Elapsed };
            }
        }
        var garbroDir = GarbroDirOverride
                        ?? Path.Combine(Path.GetDirectoryName(helper)!, "garbro");
        if (!File.Exists(Path.Combine(garbroDir, "GameRes.dll")))
        {
            // 助手输出目录通常自带 GARbro 程序集与 GameData/Formats.dat
            var helperDir = Path.GetDirectoryName(helper)!;
            if (File.Exists(Path.Combine(helperDir, "GameRes.dll")) &&
                File.Exists(Path.Combine(helperDir, "GameData", "Formats.dat")))
                garbroDir = helperDir;
            else
                garbroDir = _paths.GarbroDir;
        }
        if (!File.Exists(Path.Combine(garbroDir, "GameRes.dll")))
        {
            const string err = "找不到 GARbro 程序集（GameRes.dll / ArcFormats.dll）。请确认 tools/GARbro/ 下已放置 GARbro 文件。";
            Log("错误：" + err, "failed");
            return new ExtractResult { Success = false, Error = err, Duration = sw.Elapsed };
        }

        var archivePaths = new List<(string Path, string SubDir)>();
        foreach (var (archive, sub, _) in Archives)
        {
            var p = Path.Combine(validation.GameDirectory, archive);
            if (File.Exists(p)) archivePaths.Add((p, sub));
        }
        if (archivePaths.Count == 0)
        {
            const string err = "未找到可解包的音频档案。";
            Log("错误：" + err, "failed");
            return new ExtractResult { Success = false, Error = err, Duration = sw.Elapsed };
        }

        Directory.CreateDirectory(outputDir);
        Log($"解包助手：{Path.GetFileName(helper)}；GARbro：{garbroDir}");
        Log($"输出目录：{outputDir}");
        Log("将解包：" + string.Join("、", archivePaths.Select(a => Path.GetFileName(a.Path))));

        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = helper,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(helper)!,
        };
        psi.ArgumentList.Add("--garbro");
        psi.ArgumentList.Add(garbroDir);
        psi.ArgumentList.Add("--out");
        psi.ArgumentList.Add(outputDir);
        psi.ArgumentList.Add("--archives");
        foreach (var a in archivePaths) psi.ArgumentList.Add(a.Path);

        using var proc = new System.Diagnostics.Process { StartInfo = psi };
        try
        {
            if (!proc.Start())
            {
                const string err = "无法启动解包助手进程。";
                Log("错误：" + err, "failed");
                return new ExtractResult { Success = false, Error = err, Duration = sw.Elapsed };
            }
        }
        catch (Exception ex)
        {
            var err = "无法启动解包助手：" + ex.Message;
            Log("错误：" + err, "failed");
            return new ExtractResult { Success = false, Error = err, Duration = sw.Elapsed };
        }

        var archiveResults = new List<ExtractArchiveResult>();
        var currentArchive = "";
        var currentIndex = 0;
        var archiveCount = archivePaths.Count;
        long completedFiles = 0;
        long totalArchiveFiles = 0;
        var helperErrors = new List<string>();
        int totalFiles = 0;
        long totalBytes = 0;
        int totalErrors = 0;
        bool done = false;

        var cancelledLocal = 0;
        void KillHelperTree()
        {
            try
            {
                if (!proc.HasExited) proc.Kill(entireProcessTree: true);
            }
            catch { }
        }

        using var reg = ct.Register(() =>
        {
            System.Threading.Interlocked.Exchange(ref cancelledLocal, 1);
            KillHelperTree();
        });

        try
        {
            while (!ct.IsCancellationRequested)
            {
                string? line;
                try
                {
                    // 不用 ReadLineAsync(ct)：取消时直接由 KillHelperTree 杀掉子进程，使阻塞的 ReadLine 自然 EOF 返回
                    line = await proc.StandardOutput.ReadLineAsync();
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    break;
                }
                if (line == null) break;
                if (string.IsNullOrEmpty(line)) continue;
                var parts = line.Split('\t');
                switch (parts[0])
                {
                    case "LOG":
                        if (parts.Length > 1) Log(parts[1], "extracting");
                        break;
                    case "ARCHIVE_START":
                        if (parts.Length >= 6)
                        {
                            currentIndex = int.Parse(parts[1]);
                            archiveCount = int.Parse(parts[2]);
                            currentArchive = parts[3];
                            progress?.Report(new ExtractProgress
                            {
                                Stage = "extracting",
                                Archive = currentArchive,
                                ArchiveIndex = currentIndex,
                                ArchiveCount = archiveCount,
                                Done = completedFiles,
                                Total = totalArchiveFiles,
                                Message = $"开始解包 {currentArchive}（{parts[4]}/ 共 {parts[5]} 个音频条目）",
                                IsLog = true,
                            });
                        }
                        break;
                    case "PROGRESS":
                        if (parts.Length >= 6)
                        {
                            var idx = int.Parse(parts[1]);
                            var name = parts[2];
                            var doneInArchive = long.Parse(parts[3]);
                            var totalInArchive = long.Parse(parts[4]);
                            var file = parts[5];
                            totalArchiveFiles = Math.Max(totalArchiveFiles, totalInArchive);
                            progress?.Report(new ExtractProgress
                            {
                                Stage = "extracting",
                                Archive = name,
                                ArchiveIndex = idx,
                                ArchiveCount = archiveCount,
                                Done = doneInArchive,
                                Total = Math.Max(totalInArchive, 1),
                                ArchiveDone = doneInArchive,
                                ArchiveTotal = totalInArchive,
                                CurrentFile = file,
                                Percent = Math.Clamp((double)doneInArchive / Math.Max(totalInArchive, 1), 0, 1),
                                Message = $"正在解包 {name}",
                            });
                        }
                        break;
                    case "ARCHIVE_END":
                        if (parts.Length >= 6)
                        {
                            var ar = new ExtractArchiveResult
                            {
                                Archive = currentArchive,
                                SubDirectory = archivePaths.FirstOrDefault(a => Path.GetFileName(a.Path) == currentArchive).SubDir ?? "",
                                AudioEntries = int.Parse(parts[2]),
                                FilesWritten = int.Parse(parts[3]),
                                BytesWritten = long.Parse(parts[4]),
                                Errors = int.Parse(parts[5]),
                            };
                            archiveResults.Add(ar);
                            completedFiles += ar.FilesWritten;
                            totalFiles += ar.FilesWritten;
                            totalBytes += ar.BytesWritten;
                            totalErrors += ar.Errors;
                            progress?.Report(new ExtractProgress
                            {
                                Stage = "extracting",
                                Archive = ar.Archive,
                                ArchiveIndex = currentIndex,
                                ArchiveCount = archiveCount,
                                Done = completedFiles,
                                Total = Math.Max(totalArchiveFiles, completedFiles),
                                CurrentFile = "",
                                Message = $"完成 {ar.Archive}：写入 {ar.FilesWritten} 个文件" + (ar.Errors > 0 ? $"（{ar.Errors} 个错误）" : ""),
                                IsLog = true,
                            });
                        }
                        break;
                    case "ERROR":
                        if (parts.Length > 1)
                        {
                            helperErrors.Add(parts[1]);
                            Log("错误：" + parts[1], "extracting");
                        }
                        break;
                    case "DONE":
                        if (parts.Length >= 4)
                        {
                            done = true;
                            totalFiles = int.Parse(parts[1]);
                            totalBytes = long.Parse(parts[2]);
                            totalErrors = int.Parse(parts[3]);
                        }
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            KillHelperTree();
            try { proc.WaitForExit(5000); } catch { }
            Log("已取消解包。", "cancelled");
            progress?.Report(new ExtractProgress { Stage = "cancelled", Message = "已取消解包" });
            return new ExtractResult
            {
                Success = false, Cancelled = true, Archives = archiveResults,
                TotalFiles = totalFiles, TotalBytes = totalBytes, TotalErrors = totalErrors,
                Duration = sw.Elapsed,
            };
        }

        if (ct.IsCancellationRequested || System.Threading.Interlocked.CompareExchange(ref cancelledLocal, 0, 0) != 0)
        {
            KillHelperTree();
            try { proc.WaitForExit(5000); } catch { }
            Log("已取消解包。", "cancelled");
            progress?.Report(new ExtractProgress { Stage = "cancelled", Message = "已取消解包" });
            return new ExtractResult
            {
                Success = false, Cancelled = true, Archives = archiveResults,
                TotalFiles = totalFiles, TotalBytes = totalBytes, TotalErrors = totalErrors,
                Duration = sw.Elapsed,
            };
        }

        if (!proc.WaitForExit(5000))
        {
            KillHelperTree();
        }

        var ok = done && totalErrors == 0 && totalFiles > 0 && proc.ExitCode == 0;
        string? error = null;
        if (!ok)
        {
            if (totalFiles == 0)
                error = "没有提取到任何音频文件。" + (helperErrors.Count > 0 ? " " + string.Join("；", helperErrors.Take(3)) : " 请确认选择的目录确实是《千恋＊万花》游戏根目录，且档案未损坏。");
            else if (proc.ExitCode != 0)
                error = $"解包助手退出码 {proc.ExitCode}" + (helperErrors.Count > 0 ? "：" + string.Join("；", helperErrors.Take(3)) : "");
            else if (totalErrors > 0)
                error = $"解包完成但有 {totalErrors} 个文件出错。";
        }

        if (ok)
        {
            Log($"解包完成：共 {totalFiles} 个文件，{totalBytes / 1048576.0:F1} MB，用时 {sw.Elapsed.TotalSeconds:F1}s");
            progress?.Report(new ExtractProgress
            {
                Stage = "completed",
                Message = $"解包完成：共 {totalFiles} 个文件",
                Done = totalFiles, Total = Math.Max(totalFiles, 1), Percent = 1,
            });
        }
        else
        {
            Log("解包失败：" + (error ?? "未知错误"), "failed");
            progress?.Report(new ExtractProgress { Stage = "failed", Message = error ?? "解包失败" });
        }

        return new ExtractResult
        {
            Success = ok,
            Error = error,
            Archives = archiveResults,
            TotalFiles = totalFiles,
            TotalBytes = totalBytes,
            TotalErrors = totalErrors,
            Duration = sw.Elapsed,
        };
    }

    /// <summary>找解包助手可执行文件：优先输出目录的 extractor/，其次构建输出里的 net48 助手，再退回仓库 tools/ 下的旧 exe。</summary>
    private string? ResolveHelper(out string error)
    {
        error = "";
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "extractor", "YuzuArchiveExtractor.exe"),
            Path.Combine(baseDir, "YuzuArchiveExtractor.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Debug", "YuzuArchiveExtractor.exe"),
            Path.Combine(baseDir, "..", "..", "..", "..", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Release", "YuzuArchiveExtractor.exe"),
            Path.Combine(baseDir, "..", "..", "..", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Debug", "YuzuArchiveExtractor.exe"),
            Path.Combine(baseDir, "..", "..", "..", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Release", "YuzuArchiveExtractor.exe"),
            Path.Combine(_paths.WorkspaceRoot, "src", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Debug", "YuzuArchiveExtractor.exe"),
            Path.Combine(_paths.WorkspaceRoot, "src", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Release", "YuzuArchiveExtractor.exe"),
        };
        foreach (var c in candidates)
        {
            try
            {
                var full = Path.GetFullPath(c);
                if (File.Exists(full))
                    return full;
            }
            catch
            {
                // ignore
            }
        }

        if (File.Exists(_paths.LegacyExtractorExe))
        {
            error = "";
            return _paths.LegacyExtractorExe;
        }
        error = "找不到解包助手 YuzuArchiveExtractor.exe（也不存在旧的 tools/GARbro/AudioExtractor.exe）。请先构建 ExtractHelper 项目或确认 tools/GARbro 完整。";
        return null;
    }
}
