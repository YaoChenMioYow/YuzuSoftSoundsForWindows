using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;
using Xunit;

namespace YuzuSoftSoundsForWindows.Tests;

public class AppSettingsTests
{
    [Fact]
    public void ThemeAndAccent_PersistAcrossInstances_AndResetRestoresDefaults()
    {
        using var ws = new TestWorkspace();
        var svc = new AppSettingsService(ws.Paths);
        Assert.Equal("System", svc.Current.ThemeMode);
        Assert.Equal(AppSettingsService.DefaultAccent, svc.Current.AccentColor);

        svc.SetThemeMode("Light");
        svc.SetAccentColor("#0067B8");

        var reloaded = new AppSettingsService(ws.Paths);
        Assert.Equal("Light", reloaded.Current.ThemeMode);
        Assert.Equal("#0067B8", reloaded.Current.AccentColor);

        var fired = false;
        reloaded.Changed += () => fired = true;
        reloaded.ResetToDefaults();
        Assert.True(fired);
        Assert.Equal("System", reloaded.Current.ThemeMode);
        Assert.Equal(AppSettingsService.DefaultAccent, reloaded.Current.AccentColor);
    }

    [Fact]
    public void InvalidAccentOrCorruptedFile_FallsBackToDefaults()
    {
        using var ws = new TestWorkspace();
        var svc = new AppSettingsService(ws.Paths);
        svc.SetAccentColor("not-a-color");
        Assert.Equal(AppSettingsService.DefaultAccent, svc.Current.AccentColor);

        File.WriteAllText(Path.Combine(ws.Paths.DataDir, "ui_settings.json"), "{ broken json");
        var fallback = new AppSettingsService(ws.Paths);
        Assert.Equal("System", fallback.Current.ThemeMode);
        Assert.Equal(AppSettingsService.DefaultAccent, fallback.Current.AccentColor);
    }

    [Fact]
    public void SkipIntro_PersistsAndResetsIndependently()
    {
        using var ws = new TestWorkspace();
        var svc = new AppSettingsService(ws.Paths);
        Assert.False(svc.Current.SkipIntro);

        svc.SetSkipIntro(true);
        Assert.True(new AppSettingsService(ws.Paths).Current.SkipIntro);

        svc.ResetToDefaults();
        Assert.False(svc.Current.SkipIntro);
        Assert.False(new AppSettingsService(ws.Paths).Current.SkipIntro);
    }

    [Fact]
    public void OpenExternalLink_RejectsNonHttpSchemes()
    {
        using var ws = new TestWorkspace();
        var svc = new AppSettingsService(ws.Paths);
        Assert.Throws<ArgumentException>(() => svc.OpenExternalLink("file:///C:/Windows/notepad.exe"));
        Assert.Throws<ArgumentException>(() => svc.OpenExternalLink("javascript:alert(1)"));
        Assert.Throws<ArgumentException>(() => svc.OpenExternalLink("not-a-url"));
    }
}
