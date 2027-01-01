using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace YuzuSoftSoundsForWindows.Core.Services;

/// <summary>
/// 界面外观设置（主题模式、强调色）与外链打开的持久化服务。
/// 与音效方案状态（ISoundSchemeService / manager_state.json）分离，避免外观偏好干扰音效配置。
/// 位于 Core 层、不依赖 UI 框架；Razor / WPF 层通过本接口读写，不直接操作文件或注册表。
/// </summary>
public interface IAppSettingsService
{
    AppVisualSettings Current { get; }
    event Action? Changed;

    void SetThemeMode(string themeMode);
    void SetAccentColor(string hexColor);
    void SetSkipIntro(bool skipIntro);
    void ResetToDefaults();
    void OpenExternalLink(string url);
}

public sealed class AppVisualSettings
{
    [JsonPropertyName("theme_mode")] public string ThemeMode { get; set; } = "System";
    [JsonPropertyName("accent_color")] public string AccentColor { get; set; } = AppSettingsService.DefaultAccent;
    [JsonPropertyName("skip_intro")] public bool SkipIntro { get; set; }
}

public sealed class AppSettingsService : IAppSettingsService
{
    public const string DefaultAccent = "#0F6CBD";

    public static readonly string[] PresetAccents =
    {
        "#0F6CBD", // Fluent 品牌蓝（默认）
        "#0078D4", // Windows 蓝
        "#0067B8", // 深蓝
        "#498205", // 绿
        "#8764B8", // 柔和紫
        "#CA5010", // 橙
        "#5D5A58", // 石墨灰
    };

    public static readonly string[] ValidThemeModes = { "System", "Light", "Dark" };

    private readonly string _filePath;
    private readonly JsonSerializerOptions _jsonOptions = new() { WriteIndented = true };

    public AppVisualSettings Current { get; private set; } = new();
    public event Action? Changed;

    public AppSettingsService(WorkspacePaths paths)
    {
        _filePath = Path.Combine(paths.DataDir, "ui_settings.json");
        Load();
    }

    private void Load()
    {
        try
        {
            if (File.Exists(_filePath))
            {
                var s = JsonSerializer.Deserialize<AppVisualSettings>(File.ReadAllText(_filePath), _jsonOptions);
                if (s != null)
                {
                    if (!ValidThemeModes.Contains(s.ThemeMode, StringComparer.OrdinalIgnoreCase))
                        s.ThemeMode = "System";
                    if (!IsValidHex(s.AccentColor)) s.AccentColor = DefaultAccent;
                    Current = s;
                }
            }
        }
        catch
        {
            Current = new AppVisualSettings();
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_filePath)!);
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(Current, _jsonOptions));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch
        {
            // 写入失败时保留内存值继续生效，不阻断 UI
        }
        Changed?.Invoke();
    }

    public void SetThemeMode(string themeMode)
    {
        Current.ThemeMode = ValidThemeModes.FirstOrDefault(m => m.Equals(themeMode, StringComparison.OrdinalIgnoreCase)) ?? "System";
        Save();
    }

    public void SetAccentColor(string hexColor)
    {
        Current.AccentColor = IsValidHex(hexColor) ? hexColor : DefaultAccent;
        Save();
    }

    public void SetSkipIntro(bool skipIntro)
    {
        Current.SkipIntro = skipIntro;
        Save();
    }

    public void ResetToDefaults()
    {
        Current = new AppVisualSettings();
        Save();
    }

    public void OpenExternalLink(string url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            throw new ArgumentException("无效的链接地址。");
        if (uri.Scheme != "https" && uri.Scheme != "http")
            throw new ArgumentException("只允许打开 http/https 链接。");
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
    }

    private static bool IsValidHex(string? s) =>
        !string.IsNullOrWhiteSpace(s) && s.Length == 7 && s[0] == '#' &&
        s.Skip(1).All(Uri.IsHexDigit);
}
