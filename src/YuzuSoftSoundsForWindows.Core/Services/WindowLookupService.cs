using System.Diagnostics;
using YuzuSoftSoundsForWindows.Core.Interop;

namespace YuzuSoftSoundsForWindows.Core.Services;

/// <summary>前台窗口 / 有窗口进程查询（对应原 Python program_name_of / list_windowed_processes）。</summary>
public sealed class WindowLookupService : IWindowLookupService
{
    private static readonly HashSet<string> UwpSystemProcs = new(StringComparer.OrdinalIgnoreCase)
    {
        "applicationframehost.exe", "textinputhost.exe", "runtimebroker.exe",
        "shellexperiencehost.exe", "startmenuexperiencehost.exe", "searchhost.exe",
        "sihost.exe", "dwm.exe",
    };

    public string GetForegroundProcessName() => ProgramNameOf(NativeMethods.GetForegroundWindow());

    public string ProgramNameOf(IntPtr hwnd)
    {
        var name = (NativeMethods.ProcessNameFromHwnd(hwnd) ?? "").ToLowerInvariant();
        if (name == "applicationframehost.exe")
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            NativeMethods.EnumChildWindows(hwnd, (child, _) =>
            {
                var p = (NativeMethods.ProcessNameFromHwnd(child) ?? "").ToLowerInvariant();
                if (!string.IsNullOrEmpty(p) && !UwpSystemProcs.Contains(p))
                    counts[p] = counts.TryGetValue(p, out var c) ? c + 1 : 1;
                return true;
            }, IntPtr.Zero);
            if (counts.Count > 0) return counts.OrderByDescending(kv => kv.Value).First().Key;
        }
        return name;
    }

    public IReadOnlyList<string> ListWindowedProcesses()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            NativeMethods.EnumWindows((h, _) =>
            {
                try
                {
                    if (!NativeMethods.IsWindowVisible(h)) return true;
                    if (NativeMethods.GetWindowTextLengthW(h) <= 0) return true;
                    var n = ProgramNameOf(h);
                    if (!string.IsNullOrEmpty(n)) names.Add(n);
                }
                catch
                {
                    // ignore
                }
                return true;
            }, IntPtr.Zero);
        }
        catch
        {
            // ignore
        }
        return names.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
