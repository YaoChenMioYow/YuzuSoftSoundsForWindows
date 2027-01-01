using System.Text;

namespace YuzuSoftSoundsForWindows.Core.Logging;

/// <summary>可读运行日志：追加写文本文件，失败静默（不能因为日志影响主功能）。</summary>
public sealed class FileLog
{
    private readonly string _path;
    private readonly object _gate = new();

    public FileLog(string path) => _path = path;
    public string Path => _path;

    public void Write(string message)
    {
        var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}";
        lock (_gate)
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                File.AppendAllText(_path, line + "\n", new UTF8Encoding(false));
            }
            catch
            {
                // 日志失败不应影响功能
            }
        }
    }

    public string[] Tail(int maxLines = 200)
    {
        try
        {
            if (!File.Exists(_path)) return Array.Empty<string>();
            using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            var all = new List<string>();
            string? line;
            while ((line = reader.ReadLine()) != null) all.Add(line);
            return all.Count <= maxLines ? all.ToArray() : all.Skip(all.Count - maxLines).ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }
}
