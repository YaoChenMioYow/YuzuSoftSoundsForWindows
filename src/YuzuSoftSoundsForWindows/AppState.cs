using System.IO;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;
using YuzuSoftSoundsForWindows.Shared;
using Microsoft.FluentUI.AspNetCore.Components;

namespace YuzuSoftSoundsForWindows;

public enum NoticeLevelUI { Info, Success, Warning, Error }

public sealed record UiNotice(NoticeLevelUI Level, string Title, string? Detail = null);

/// <summary>应用级状态：页面 / 标签导航、音频就绪状态、标题栏当前页标题同步。</summary>
public sealed class AppState
{
    private readonly IArchiveExtractorService _extractor;
    private readonly ISoundManagerService _manager;

    public WorkspacePaths Paths { get; }
    public string Page { get; private set; } = "home";
    public string Tab { get; private set; } = "overview";
    public AudioReadiness Readiness { get; private set; }
    public DesignThemeModes ThemeMode { get; set; } = DesignThemeModes.System;
    public string AccentColor { get; set; } = "#0F6CBD";

    public AppStatus? AppStatus { get; private set; }
    public DaemonStatus? DaemonStatus { get; private set; }

    public string PageTitle => Page switch
    {
        "home" => "介绍",
        "setup" => "音频准备",
        "dashboard" => TabTitle(Tab),
        _ => "介绍",
    };

    public static string TabTitle(string tab) => tab switch
    {
        "overview" => "概览",
        "characters" => "角色",
        "random" => "随机池",
        "triggers" => "触发器",
        "daemon" => "守护程序",
        "report" => "替换表单",
        "restore" => "恢复",
        "settings" => "设置",
        _ => "概览",
    };

    public event Action? Changed;
    public event Action<string>? TitleChanged;
    public event Action<UiNotice>? NoticeRequested;

    private readonly IAppSettingsService _appSettings;

    public AppState(WorkspacePaths paths, IArchiveExtractorService extractor, ISoundManagerService manager,
        IAppSettingsService appSettings)
    {
        Paths = paths;
        _extractor = extractor;
        _manager = manager;
        _appSettings = appSettings;
        ThemeMode = ParseMode(_appSettings.Current.ThemeMode);
        AccentColor = _appSettings.Current.AccentColor;
        _appSettings.Changed += () =>
        {
            ThemeMode = ParseMode(_appSettings.Current.ThemeMode);
            AccentColor = _appSettings.Current.AccentColor;
            Changed?.Invoke();
        };
        Readiness = _extractor.CheckReadiness();
    }

    public void RefreshReadiness()
    {
        Readiness = _extractor.CheckReadiness();
        Changed?.Invoke();
        TitleChanged?.Invoke(PageTitle);
    }

    public void RefreshStatus()
    {
        try { AppStatus = _manager.GetStatus(); } catch { AppStatus = null; }
        Changed?.Invoke();
    }

    public void RefreshDaemonStatus()
    {
        try { DaemonStatus = AppStatus == null ? null : null; } catch { }
        Changed?.Invoke();
    }

    public void SetDaemonStatus(DaemonStatus? d)
    {
        DaemonStatus = d;
    }

    public void Go(string page)
    {
        Page = page;
        Changed?.Invoke();
        TitleChanged?.Invoke(PageTitle);
    }

    public void GoTab(string tab)
    {
        Page = "dashboard";
        Tab = tab;
        Changed?.Invoke();
        TitleChanged?.Invoke(PageTitle);
    }

    public IReadOnlyDictionary<string, int> VoiceCounts() => _extractor.VoiceCountByCharacter();

    public void Notify(string title, NoticeLevelUI level = NoticeLevelUI.Info, string? detail = null)
        => NoticeRequested?.Invoke(new UiNotice(level, title, detail));

    private static DesignThemeModes ParseMode(string? s) => s switch
    {
        "Light" => DesignThemeModes.Light,
        "Dark" => DesignThemeModes.Dark,
        _ => DesignThemeModes.System,
    };

    private bool _initialPageApplied;

    /// <summary>启动时首页固定为 Home（介绍页）。可用 YUZU_START_PAGE / YUZU_START_TAB 覆盖（调试 / 自动化测试）。只执行一次。</summary>
    public void ApplyInitialPage()
    {
        if (_initialPageApplied) return;
        _initialPageApplied = true;
        Readiness = _extractor.CheckReadiness();
        var forced = Environment.GetEnvironmentVariable("YUZU_START_PAGE");
        if (forced is "home" or "setup" or "dashboard")
        {
            Page = forced;
        }
        else if (_appSettings.Current.SkipIntro)
        {
            // 用户选择“不再显示引导页”：音频就绪时直达管理页，未就绪时安全回退到音频准备页
            Page = Readiness.IsReady ? "dashboard" : "setup";
        }
        else
        {
            Page = "home";
        }
        var forcedTab = Environment.GetEnvironmentVariable("YUZU_START_TAB");
        if (!string.IsNullOrWhiteSpace(forcedTab)) Tab = forcedTab;
        RefreshStatus();
        TitleChanged?.Invoke(PageTitle);
    }
}
