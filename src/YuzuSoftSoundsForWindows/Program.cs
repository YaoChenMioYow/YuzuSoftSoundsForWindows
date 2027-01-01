using Microsoft.FluentUI.AspNetCore.Components;
using YuzuSoftSoundsForWindows.Shared;
using System.IO;
using System.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;

namespace YuzuSoftSoundsForWindows;

/// <summary>应用入口：搭 DI 容器、启动 WPF 主窗口（BlazorWebView 宿主）。</summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        try
        {
            var paths = WorkspacePaths.Detect();
            var services = new ServiceCollection();
            services.AddWpfBlazorWebView();
            services.AddFluentUIComponents();
            services.AddLogging(b => { b.SetMinimumLevel(LogLevel.Warning); b.AddProvider(new YuzuSoftSoundsForWindows.Logging.FileErrorLoggerProvider()); });
            services.AddSingleton(paths);
            services.AddSingleton<ISoundSchemeService, SoundSchemeService>();
            services.AddSingleton<IRegistrySoundService, RegistrySoundService>();
            services.AddSingleton<IAudioPrepService, AudioPrepService>();
            services.AddSingleton<ISoundManagerService, SoundManagerService>();
            services.AddSingleton<IArchiveExtractorService, GarbroExtractorService>();
            services.AddSingleton<IDaemonControlService, DaemonControlService>();
            services.AddSingleton<IAudioPlayerService, AudioPlayerService>();
            services.AddSingleton<IWindowLookupService, WindowLookupService>();
            services.AddSingleton<IFolderPickerService, WpfFolderPickerService>();
            services.AddSingleton<IAppSettingsService, AppSettingsService>();
            services.AddSingleton<AppState>();
            services.AddSingleton<MainWindow>();

            var provider = services.BuildServiceProvider();
            if (args.Length > 0 && args[0] == "--cli")
            {
                return RunCliAsync(provider, args.Skip(1).ToArray()).GetAwaiter().GetResult();
            }

            var app = new App();
            app.InitializeComponent();
            var window = provider.GetRequiredService<MainWindow>();
            app.Startup += (_, _) => window.Show();
            app.Run();
            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "app.crash.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\n");
            }
            catch
            {
                // ignore
            }
            Console.Error.WriteLine(ex);
            return 1;
        }
    }

    private static async Task<int> RunCliAsync(IServiceProvider sp, string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length == 0)
        {
            Console.WriteLine("用法: --cli status | apply --char <id>|random [--interval N] [--pool a,b] | restore | extract --game <dir> --out <dir>");
            return 2;
        }
        var mgr = sp.GetRequiredService<ISoundManagerService>();
        var schemes = sp.GetRequiredService<ISoundSchemeService>();
        var daemon = sp.GetRequiredService<IDaemonControlService>();
        var extractor = sp.GetRequiredService<IArchiveExtractorService>();
        string Opt(string name, string def = "")
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : def;
        }

        switch (args[0])
        {
            case "status":
            {
                var st = mgr.GetStatus();
                var ds = daemon.GetStatus();
                var rd = extractor.CheckReadiness();
                Console.WriteLine(st.StatusLine);
                Console.WriteLine($"守护：{(ds.Running ? "运行中" : "未运行")}（自启：{ds.AutostartText}）");
                Console.WriteLine("音频：" + rd.Summary);
                Console.WriteLine("音频就绪：" + rd.IsReady);
                return 0;
            }
            case "apply":
            {
                var ch = Opt("--char", "roka");
                var mode = ch == "random" ? "random" : "fixed";
                var interval = int.TryParse(Opt("--interval", "30"), out var iv) ? iv : 30;
                var poolStr = Opt("--pool", "");
                var pool = string.IsNullOrWhiteSpace(poolStr) ? null : poolStr.Split(',', StringSplitOptions.RemoveEmptyEntries);
                var res = await mgr.ApplyModeAsync(mode, ch, interval, pool, null);
                await daemon.RestartAsync();
                Console.WriteLine($"已应用 {res.Applied}/{res.Total}，备份：{res.BaselineBackup}，警告 {res.Warnings.Count}");
                foreach (var w in res.Warnings.Take(10)) Console.WriteLine("  警告: " + w);
                if (res.Prepare != null)
                    Console.WriteLine($"转码：新转 {res.Prepare.Converted}，跳过 {res.Prepare.Skipped}，静音生成 {res.Prepare.SilentGenerated}，缺失 {res.Prepare.Missing.Count}，失败 {res.Prepare.Failed.Count}");
                return 0;
            }
            case "restore":
            {
                var r = mgr.RestoreBaseline();
                await daemon.StopAsync();
                Console.WriteLine($"已恢复 {r.Restored} 项（备份 {r.Backup}）");
                return 0;
            }
            case "extract":
            {
                var game = Opt("--game", @"E:\Game\千恋＊万花");
                var outDir = Opt("--out", mgr.Paths.AudioRoot);
                var progress = new Progress<ExtractProgress>(p =>
                {
                    if (p.IsLog) Console.WriteLine(p.Message);
                });
                var r = await extractor.ExtractAsync(game, outDir, progress, CancellationToken.None);
                Console.WriteLine($"解包结果：Success={r.Success} TotalFiles={r.TotalFiles} Error={r.Error}");
                return r.Success ? 0 : 1;
            }
            default:
                Console.WriteLine("未知子命令: " + args[0]);
                return 2;
        }
    }
}

