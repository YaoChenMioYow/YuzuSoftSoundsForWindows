using System.IO;
using Microsoft.Win32;
using System.Diagnostics;
using YuzuSoftSoundsForWindows.Core.Services;

namespace YuzuSoftSoundsForWindows;

/// <summary>WPF 平台文件夹 / 文件选择（OpenFolderDialog 是 .NET 8+ WPF 原生对话框）。</summary>
public sealed class WpfFolderPickerService : IFolderPickerService
{
    public Task<string?> PickFolderAsync(string title, string? initialDirectory = null)
    {
        var tcs = new TaskCompletionSource<string?>();
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) { tcs.SetResult(null); return tcs.Task; }
        dispatcher.Invoke(() =>
        {
            try
            {
                var dlg = new OpenFolderDialog
                {
                    Title = title,
                    Multiselect = false,
                };
                if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
                    dlg.InitialDirectory = initialDirectory;
                var ok = dlg.ShowDialog();
                tcs.SetResult(ok == true ? dlg.FolderName : null);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task<string?> PickFileAsync(string title, string filter, string? initialDirectory = null)
    {
        var tcs = new TaskCompletionSource<string?>();
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher == null) { tcs.SetResult(null); return tcs.Task; }
        dispatcher.Invoke(() =>
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = title,
                    Filter = filter,
                    Multiselect = false,
                };
                if (!string.IsNullOrWhiteSpace(initialDirectory) && Directory.Exists(initialDirectory))
                    dlg.InitialDirectory = initialDirectory;
                var ok = dlg.ShowDialog();
                tcs.SetResult(ok == true ? dlg.FileName : null);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
        });
        return tcs.Task;
    }

    public Task OpenFileAsync(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        return Task.CompletedTask;
    }

    public Task OpenFolderAsync(string path)
    {
        if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        return Task.CompletedTask;
    }
}
