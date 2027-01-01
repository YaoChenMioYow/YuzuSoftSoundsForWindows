namespace YuzuSoftSoundsForWindows.Core;

/// <summary>
/// 运行时目录约定。默认复用仓库里的 windows_sound_changer/ 作为数据目录（与旧 Python 版共享
/// scheme_map.json / wav_cache / backup / reports / custom_sounds），
/// 解包音频放在仓库根的 extracted_audio/，解包工具在 tools/GARbro/。
/// 环境变量 YUZU_WORKSPACE / YUZU_DATA_DIR / YUZU_AUDIO_ROOT 可覆盖。
/// </summary>
public sealed class WorkspacePaths
{
    public string WorkspaceRoot { get; }
    public string DataDir { get; }
    public string AudioRoot { get; }

    public string TemplatePath => Path.Combine(DataDir, "scheme_template.json");
    public string SchemePath => Path.Combine(DataDir, "scheme_map.json");
    public string StatePath => Path.Combine(DataDir, "manager_state.json");
    public string WavDir => Path.Combine(DataDir, "wav_cache");
    public string BackupDir => Path.Combine(DataDir, "backup");
    public string BaselineBackup => Path.Combine(BackupDir, "baseline_backup.json");
    public string ReportDir => Path.Combine(DataDir, "reports");
    public string CustomSoundsDir => Path.Combine(DataDir, "custom_sounds");
    public string DaemonLog => Path.Combine(DataDir, "daemon.log");
    public string DaemonPid => Path.Combine(DataDir, "daemon.pid");
    public string LogonMarker => Path.Combine(DataDir, "daemon.logon_marker");
    public string TaskXmlPath => Path.Combine(DataDir, "daemon_task.xml");
    public string GarbroDir => Path.Combine(WorkspaceRoot, "tools", "GARbro");
    public string LegacyExtractorExe => Path.Combine(GarbroDir, "AudioExtractor.exe");

    public WorkspacePaths(string workspaceRoot, string dataDir, string audioRoot)
    {
        WorkspaceRoot = Path.GetFullPath(workspaceRoot);
        DataDir = Path.GetFullPath(dataDir);
        AudioRoot = Path.GetFullPath(audioRoot);
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(WorkspaceRoot);
        Directory.CreateDirectory(DataDir);
        Directory.CreateDirectory(AudioRoot);
        Directory.CreateDirectory(WavDir);
        Directory.CreateDirectory(BackupDir);
        Directory.CreateDirectory(ReportDir);
        Directory.CreateDirectory(CustomSoundsDir);
        EnsureTemplate();
    }

    /// <summary>数据目录没有模板时从应用输出目录的 templates/ 或仓库里补一份。</summary>
    public void EnsureTemplate()
    {
        if (File.Exists(TemplatePath)) return;
        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "templates", "scheme_template.json"),
            Path.Combine(WorkspaceRoot, "windows_sound_changer", "scheme_template.json"),
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c))
            {
                Directory.CreateDirectory(DataDir);
                File.Copy(c, TemplatePath, overwrite: true);
                return;
            }
        }
    }

    public static WorkspacePaths Detect()
    {
        var root = Environment.GetEnvironmentVariable("YUZU_WORKSPACE");
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
            root = FindRepoRoot(AppContext.BaseDirectory)
                   ?? FindRepoRoot(Directory.GetCurrentDirectory())
                   ?? FindRepoRoot(Path.GetDirectoryName(Environment.ProcessPath ?? "") ?? "");

        var dataEnv = Environment.GetEnvironmentVariable("YUZU_DATA_DIR");
        var audioEnv = Environment.GetEnvironmentVariable("YUZU_AUDIO_ROOT");

        if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
        {
            var dataDir = string.IsNullOrWhiteSpace(dataEnv) ? Path.Combine(root!, "windows_sound_changer") : dataEnv!;
            var audioRoot = string.IsNullOrWhiteSpace(audioEnv) ? Path.Combine(root!, "extracted_audio") : audioEnv!;
            var paths = new WorkspacePaths(root!, dataDir, audioRoot);
            paths.EnsureDirectories();
            return paths;
        }

        // 发布后的独立运行布局：所有数据放在程序目录旁
        var baseDir = AppContext.BaseDirectory;
        var fallbackData = string.IsNullOrWhiteSpace(dataEnv) ? Path.Combine(baseDir, "data") : dataEnv!;
        var fallbackAudio = string.IsNullOrWhiteSpace(audioEnv) ? Path.Combine(baseDir, "extracted_audio") : audioEnv!;
        var fallback = new WorkspacePaths(baseDir, fallbackData, fallbackAudio);
        fallback.EnsureDirectories();
        return fallback;
    }

    private static string? FindRepoRoot(string? startDir)
    {
        if (string.IsNullOrWhiteSpace(startDir)) return null;
        try
        {
            var dir = new DirectoryInfo(Path.GetFullPath(startDir));
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir.FullName, "windows_sound_changer", "scheme_template.json"))
                    || (Directory.Exists(Path.Combine(dir.FullName, "tools", "GARbro"))
                        && Directory.Exists(Path.Combine(dir.FullName, ".git"))))
                {
                    return dir.FullName;
                }
                dir = dir.Parent;
            }
        }
        catch
        {
            // ignore
        }
        return null;
    }
}
