using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.FluentUI.AspNetCore.Components;
using Microsoft.Win32;

namespace YuzuSoftSoundsForWindows;

public partial class MainWindow : Window
{
    private readonly AppState _state;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_TEXT_COLOR = 36;
    private const uint SWP_NOMOVE = 0x0002, SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_FRAMECHANGED = 0x0020;
    [DllImport("user32.dll")]
    private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);
    private const uint RDW_INVALIDATE = 0x0001, RDW_FRAME = 0x0400, RDW_UPDATENOW = 0x0100;

    public MainWindow(IServiceProvider services, AppState state)
    {
        InitializeComponent();
        _state = state;
        Blazor.Services = services;
        ApplyWindowIcon();

        Title = WindowTitle(_state.PageTitle);
        _state.TitleChanged += OnTitleChanged;
        _state.Changed += OnStateChangedForTheme;
        Closed += (_, _) =>
        {
            _state.TitleChanged -= OnTitleChanged;
            _state.Changed -= OnStateChangedForTheme;
        };

        Loaded += (_, _) => SyncTitleBarTheme();
        SystemEvents.UserPreferenceChanged += (_, _) => Dispatcher.Invoke(SyncTitleBarTheme);
    }

    private void ApplyWindowIcon()
    {
        foreach (var uri in new[]
        {
            new Uri("pack://application:,,,/Assets/manager_roka.ico"),
            new Uri("pack://application:,,,/Assets/manager.ico"),
        })
        {
            try
            {
                SetCurrentValue(IconProperty, new System.Windows.Media.Imaging.BitmapImage(uri));
                return;
            }
            catch
            {
                // 尝试下一个候选图标
            }
        }
    }

    private string WindowTitle(string pageTitle) => $"千恋＊万花 · Windows 系统音效 — {pageTitle}";

    private void OnTitleChanged(string pageTitle)
    {
        Dispatcher.Invoke(() => Title = WindowTitle(pageTitle));
    }

    private void OnStateChangedForTheme() => Dispatcher.Invoke(SyncTitleBarTheme);

    private void SyncTitleBarTheme()
    {
        var dark = _state.ThemeMode switch
        {
            DesignThemeModes.Dark => true,
            DesignThemeModes.Light => false,
            _ => IsSystemDark(),
        };
        ApplyTitleBarTheme(dark);
        Background = new System.Windows.Media.SolidColorBrush(
            dark ? System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20) : System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3));
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return (key?.GetValue("AppsUseLightTheme") as int?) != 1;
        }
        catch
        {
            return false;
        }
    }

    private void ApplyTitleBarTheme(bool dark)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle != IntPtr.Zero)
            {
                int useDark = dark ? 1 : 0;
                DwmSetWindowAttribute(handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, sizeof(int));
                int bg = dark ? 0x001F1F1F : 0x00F3F3F3;
                int fg = dark ? 0x00FFFFFF : 0x001F1F1F;
                DwmSetWindowAttribute(handle, DWMWA_CAPTION_COLOR, ref bg, sizeof(int));
                DwmSetWindowAttribute(handle, DWMWA_TEXT_COLOR, ref fg, sizeof(int));
                SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
                RedrawWindow(handle, IntPtr.Zero, IntPtr.Zero, RDW_INVALIDATE | RDW_FRAME | RDW_UPDATENOW);
            }
        }
        catch
        {
            // 旧系统忽略
        }
    }
}
