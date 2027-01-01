using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

/// <summary>文件夹 / 文件选择（WPF 宿主用 OpenFolderDialog 实现；Core 里只定义接口）。</summary>
public interface IFolderPickerService
{
    Task<string?> PickFolderAsync(string title, string? initialDirectory = null);
    Task<string?> PickFileAsync(string title, string filter, string? initialDirectory = null);
    Task OpenFileAsync(string path);
    Task OpenFolderAsync(string path);
}

/// <summary>系统级窗口 / 窗口句柄 / 前台进程查询，供 Dashboard 的“抓取前台程序”使用。</summary>
public interface IWindowLookupService
{
    string GetForegroundProcessName();
    IReadOnlyList<string> ListWindowedProcesses();
}
