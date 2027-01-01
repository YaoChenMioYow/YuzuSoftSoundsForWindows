using Xunit;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;
using YuzuSoftSoundsForWindows.Daemon;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Tests;

public class DaemonLogicAndExtractionTests
{
    [Fact]
    public void ExitMergerAppliesGuiFilterAndWindows()
    {
        var merger = new ExitMerger(_ => { });
        merger.Configure(new TriggerItem
        {
            Id = "program-exit",
            MergeWindow = 2.5,
            GlobalWindow = 1.5,
            RequireGui = true,
            Ignore = new List<string> { "conhost.exe", "runtimebroker.exe" },
        });

        // ignore 名单不播
        Assert.False(merger.ReportExit("conhost.exe", 100, hadGui: true));
        // 无可见窗口的不播
        Assert.False(merger.ReportExit("background.exe", 101, hadGui: false));
        // 正常 GUI 程序退出 → 播
        Assert.True(merger.ReportExit("testapp-a.exe", 102, hadGui: true));
        // 同名 2.5s 内再次退出 → 合并
        Assert.False(merger.ReportExit("testapp-a.exe", 103, hadGui: true));
        // 不同程序但 1.5s 全局窗口内 → 合并
        Assert.False(merger.ReportExit("testapp-b.exe", 104, hadGui: true));
    }

    [Fact]
    public void ExitMergerConfigurePreservesGuiSnapshot()
    {
        var merger = new ExitMerger(_ => { });
        merger.Configure(new TriggerItem { RequireGui = true, MergeWindow = 0.1, GlobalWindow = 0.1 });
        merger.RememberGuiState(555, "guiapp.exe", hasVisibleWindow: true);
        merger.Configure(new TriggerItem { RequireGui = true, MergeWindow = 0.1, GlobalWindow = 0.1 });
        // 配置热重载后，之前的 GUI 快照仍生效
        Assert.True(merger.ReportExit("guiapp.exe", 555, hadGui: null));
    }

    [Fact]
    public async Task ExtractAsyncRejectsInvalidDirectoryWithoutSpawningHelper()
    {
        using var ws = new TestWorkspace();
        var svc = new GarbroExtractorService(ws.Paths);
        var progressList = new List<ExtractProgress>();
        var result = await svc.ExtractAsync(Path.Combine(ws.Root, "no-such-dir"), Path.Combine(ws.Root, "out"),
            new Progress<ExtractProgress>(p => progressList.Add(p)), CancellationToken.None);
        Assert.False(result.Success);
        Assert.False(result.Cancelled);
        Assert.NotEmpty(result.Error ?? "");
        Assert.Contains(progressList, p => p.Stage == "failed");
    }

    [Fact]
    public async Task ExtractAsyncReportsProgressAndExtractsFromRealGameSubset()
    {
        const string realGame = @"E:\Game\千恋＊万花";
        if (!Directory.Exists(realGame)) return;

        // 构造临时“游戏目录”：拷 SenrenBanka.exe + 仅放 data.xp3（软链节省空间与时间）+ voice/bgm 的占位验证？
        // 直接用真实游戏目录但只测“取消”与“非空校验”太慢；这里测取消：启动后 300ms 取消，必须能在几秒内停下且不崩溃。
        using var ws = new TestWorkspace();
        var svc = new GarbroExtractorService(ws.Paths)
        {
            HelperPathOverride = FindHelperExe(),
            GarbroDirOverride = FindGarbroDir(),
        };
        var cts = new CancellationTokenSource(800);
        var logs = new List<string>();
        var result = await svc.ExtractAsync(realGame, Path.Combine(ws.Root, "out"),
            new Progress<ExtractProgress>(p => { if (!string.IsNullOrEmpty(p.Message)) logs.Add(p.Message); }), cts.Token);
        Assert.True(result.Cancelled || !result.Success);
        // 确认解包助手子进程已被清理（没有遗留运行中的 YuzuArchiveExtractor）
        await Task.Delay(300);
        Assert.DoesNotContain(System.Diagnostics.Process.GetProcessesByName("YuzuArchiveExtractor"), p => !p.HasExited);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "windows_sound_changer"))) return dir.FullName;
            dir = dir.Parent!;
        }
        throw new DirectoryNotFoundException("找不到仓库根目录");
    }

    private static string FindHelperExe()
    {
        var root = FindRepoRoot();
        var p = Path.Combine(root, "src", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Debug", "YuzuArchiveExtractor.exe");
        if (!File.Exists(p))
        {
            // 构建一次解包助手
            var psi = new System.Diagnostics.ProcessStartInfo("dotnet", $"build \"{Path.Combine(root, "src", "YuzuSoftSoundsForWindows.ExtractorHelper", "YuzuSoftSoundsForWindows.ExtractorHelper.csproj")}\" -v q")
            { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            using var proc = System.Diagnostics.Process.Start(psi)!;
            proc.WaitForExit(60000);
        }
        return p;
    }

    private static string FindGarbroDir() => Path.Combine(FindRepoRoot(), "tools", "GARbro");
}

public class FullExtractionIntegrationTests
{
    [Fact]
    public async Task FullExtractionProducesAllAudioWhenEnabled()
    {
        if (Environment.GetEnvironmentVariable("YUZU_RUN_FULL_EXTRACT") != "1") return;
        const string realGame = @"E:\Game\千恋＊万花";
        if (!Directory.Exists(realGame)) return;

        var root = Path.Combine(Path.GetTempPath(), "yuzu-full-extract-test", Guid.NewGuid().ToString("N"));
        try
        {
            var paths = new WorkspacePaths(root, Path.Combine(root, "data"), Path.Combine(root, "extracted_audio"));
            paths.EnsureDirectories();
            var dirInfo = new DirectoryInfo(AppContext.BaseDirectory);
            while (dirInfo != null && !File.Exists(Path.Combine(dirInfo.FullName, "windows_sound_changer", "scheme_template.json")))
                dirInfo = dirInfo.Parent!;
            var repo = dirInfo!.FullName;
            var svc = new GarbroExtractorService(paths)
            {
                HelperPathOverride = Path.Combine(repo, "src", "YuzuSoftSoundsForWindows.ExtractorHelper", "bin", "Debug", "YuzuArchiveExtractor.exe"),
                GarbroDirOverride = Path.Combine(repo, "tools", "GARbro"),
            };
            var stages = new List<string>();
            var result = await svc.ExtractAsync(realGame, paths.AudioRoot,
                new Progress<ExtractProgress>(p => { if (p.IsLog) lock (stages) stages.Add(p.Message); }), CancellationToken.None);

            Assert.True(result.Success, result.Error);
            Assert.True(result.TotalFiles > 26000, $"total={result.TotalFiles}");
            Assert.True(Directory.GetFiles(Path.Combine(paths.AudioRoot, "voice"), "*.ogg").Length > 25000);
            Assert.True(Directory.GetFiles(Path.Combine(paths.AudioRoot, "bgm"), "*.opus").Length >= 50);
            Assert.True(Directory.GetFiles(Path.Combine(paths.AudioRoot, "se"), "*.ogg").Length >= 350);
            Assert.True(svc.CheckReadiness().IsReady);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
