using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core;

/// <summary>音频路径命名与方案辅助（对应原 Python win_sound_changer.py 的纯函数部分）。</summary>
public static class AudioPaths
{
    public const string RegAppsRoot = @"AppEvents\Schemes\Apps";
    public const string RegSchemesKey = @"AppEvents\Schemes";
    public const string RegNamesKey = @"AppEvents\Schemes\Names";

    public static readonly string[] AudioExtensions = { ".ogg", ".opus", ".wav", ".mp3", ".flac", ".m4a", ".aac", ".mp4", ".mov", ".mkv", ".wma", ".aiff", ".aif", ".ape" };
    public static readonly HashSet<string> AudioExtensionSet = new(AudioExtensions, StringComparer.OrdinalIgnoreCase);

    public static readonly string[] ArchiveAudioExtensions = { ".ogg", ".opus", ".wav", ".mp3", ".flac", ".m4a" };

    /// <summary>事件 WAV 文件名：'.Default/Open' -> 'event__Default__Open.wav'。</summary>
    public static string EventWavName(string key, EventItem? item = null)
    {
        if (!string.IsNullOrEmpty(item?.WavName)) return item!.WavName!;
        var safe = key.Replace("/", "__").Replace("\\", "__");
        while (safe.StartsWith('.')) safe = safe[1..];
        return $"event__{safe}.wav";
    }

    public static string TriggerWavName(string id, TriggerItem? item = null)
    {
        if (!string.IsNullOrEmpty(item?.WavName)) return item!.WavName!;
        return $"trigger__{id}.wav";
    }

    public static string VoiceVariantWavName(string character, string tag) => $"voice__{character}__{tag}.wav";

    /// <summary>自定义语音文件对应的 WAV 名：custom__&lt;safe&gt;_&lt;md5前6位&gt;.wav。</summary>
    public static string CustomFileWavName(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var safe = new string(stem.Select(c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_').ToArray()).Trim('_');
        if (safe.Length > 40) safe = safe[..40];
        if (safe.Length == 0) safe = "custom";
        var md5 = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(fileName))).ToLowerInvariant()[..6];
        return $"custom__{safe}_{md5}.wav";
    }

    /// <summary>"'.Default/Open' -> 'AppEvents\Schemes\Apps\.Default\Open\.Current'"。</summary>
    public static string KeyToRegSubkey(string key)
    {
        var idx = key.IndexOf('/');
        if (idx < 0) return $@"{RegAppsRoot}\{key}\.Current";
        var app = key[..idx];
        var ev = key[(idx + 1)..];
        return $@"{RegAppsRoot}\{app}\{ev}\.Current";
    }

    public static string NormPath(string? path) =>
        (path ?? "").Replace('/', '\\').TrimEnd('\\').ToLowerInvariant();

    public static string PathBaseName(string? path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var p = path.Replace('/', '\\');
        var idx = p.LastIndexOf('\\');
        return idx >= 0 ? p[(idx + 1)..] : p;
    }

    public static string ResolveSource(string audioRoot, string rel)
    {
        if (string.IsNullOrEmpty(rel)) return audioRoot;
        if (Path.IsPathRooted(rel)) return rel;
        return Path.Combine(audioRoot, rel.Replace('/', Path.DirectorySeparatorChar));
    }

    /// <summary>用户输入 -> 进程名：去路径、小写、缺 .exe 则补上。</summary>
    public static string NormalizeExe(string? exe)
    {
        var s = (exe ?? "").Trim().Replace('/', '\\');
        var idx = s.LastIndexOf('\\');
        if (idx >= 0) s = s[(idx + 1)..];
        s = s.Trim().Trim('"').ToLowerInvariant();
        if (s.Length > 0 && !s.Contains('.')) s += ".exe";
        return s;
    }
}

/// <summary>启动 ffmpeg/ffprobe 与 WAV 读取工具。</summary>
public static class AudioTools
{
    public static string? FindFfmpeg()
    {
        var env = Environment.GetEnvironmentVariable("FFMPEG");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var found = FindOnPath("ffmpeg.exe");
        if (found != null) return found;
        var baseDir = AppContext.BaseDirectory;
        var candidates = new[]
        {
            Path.Combine(baseDir, "ffmpeg.exe"),
            Path.Combine(baseDir, "tools", "ffmpeg.exe"),
            @"D:\Application\ffmpeg-8.1-essentials_build\bin\ffmpeg.exe",
            @"C:\ffmpeg\bin\ffmpeg.exe",
            @"C:\Program Files\ffmpeg\bin\ffmpeg.exe",
        };
        return candidates.FirstOrDefault(File.Exists);
    }

    public static string? FindFfprobe()
    {
        var env = Environment.GetEnvironmentVariable("FFPROBE");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env)) return env;
        var found = FindOnPath("ffprobe.exe");
        if (found != null) return found;
        var localProbe = Path.Combine(AppContext.BaseDirectory, "ffprobe.exe");
        if (File.Exists(localProbe)) return localProbe;
        var ffmpeg = FindFfmpeg();
        if (ffmpeg != null)
        {
            var sibling = Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe");
            if (File.Exists(sibling)) return sibling;
        }
        const string fallback = @"D:\Application\ffmpeg-8.1-essentials_build\bin\ffprobe.exe";
        return File.Exists(fallback) ? fallback : null;
    }

    private static string? FindOnPath(string exe)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(dir.Trim(), exe);
                if (File.Exists(candidate)) return candidate;
            }
            catch
            {
                // ignore malformed PATH entries
            }
        }
        return null;
    }

    /// <summary>把源音频转成 48kHz 立体声 16-bit PCM WAV（带可选增益）。返回是否真的转换了。</summary>
    public static bool ConvertOne(string ffmpeg, string src, string dst, ConvertOptions convert, bool force)
    {
        var dstInfo = new FileInfo(dst);
        var srcInfo = new FileInfo(src);
        if (dstInfo.Exists && !force && dstInfo.LastWriteTimeUtc >= srcInfo.LastWriteTimeUtc)
            return false;
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var sr = convert.SampleRate;
        var ch = convert.Channels;
        var af = Math.Abs(convert.GainDb) > 0.0001 ? $"volume={convert.GainDb.ToString(CultureInfo.InvariantCulture)}dB" : "anull";
        var psi = new ProcessStartInfo
        {
            FileName = ffmpeg,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-y");
        psi.ArgumentList.Add("-hide_banner");
        psi.ArgumentList.Add("-loglevel");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(src);
        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add(ch.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add(sr.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-af");
        psi.ArgumentList.Add(af);
        psi.ArgumentList.Add("-c:a");
        psi.ArgumentList.Add(convert.Codec);
        psi.ArgumentList.Add(dst);

        using var p = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 ffmpeg");
        var stderr = p.StandardError.ReadToEnd();
        var stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0 || !File.Exists(dst))
        {
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
            var detail = (stderr + "\n" + stdout).Trim();
            throw new InvalidOperationException($"ffmpeg 转换失败: {src} -> {dst}\n{detail}");
        }
        return true;
    }

    /// <summary>写一个 0 帧（44 字节）的合法 WAV：播放时不建立活跃音频会话，可安心用作静音事件。</summary>
    public static void WriteSilentWav(string dst, ConvertOptions convert)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
        var sampleRate = convert.SampleRate > 0 ? convert.SampleRate : 48000;
        var channels = convert.Channels > 0 ? convert.Channels : 2;
        const short bits = 16;
        var blockAlign = (short)(channels * bits / 8);
        var byteRate = sampleRate * blockAlign;
        using var fs = File.Create(dst);
        using var w = new BinaryWriter(fs, Encoding.ASCII, leaveOpen: true);
        w.Write(Encoding.ASCII.GetBytes("RIFF"));
        w.Write(36); // 0 data bytes
        w.Write(Encoding.ASCII.GetBytes("WAVE"));
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write((short)channels);
        w.Write(sampleRate);
        w.Write(byteRate);
        w.Write(blockAlign);
        w.Write(bits);
        w.Write(Encoding.ASCII.GetBytes("data"));
        w.Write(0);
    }

    /// <summary>读取 WAV 时长（秒）。遍历 RIFF chunk，兼容 ffmpeg 写入的 LIST/fact 等中间块。</summary>
    public static double WavDuration(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            using var br = new BinaryReader(fs, Encoding.ASCII, leaveOpen: true);
            if (fs.Length < 44) return 0;
            if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "RIFF") return 0;
            br.ReadInt32();
            if (Encoding.ASCII.GetString(br.ReadBytes(4)) != "WAVE") return 0;

            int rate = 0, blockAlign = 0;
            while (fs.Position + 8 <= fs.Length)
            {
                var id = Encoding.ASCII.GetString(br.ReadBytes(4));
                var size = br.ReadInt32();
                if (size < 0) break;
                if (id == "fmt ")
                {
                    var fmt = br.ReadBytes(Math.Min(size, 64));
                    if (fmt.Length < 16) return 0;
                    short channels = BitConverter.ToInt16(fmt, 2);
                    rate = BitConverter.ToInt32(fmt, 4);
                    blockAlign = BitConverter.ToInt16(fmt, 12);
                    if (channels <= 0 || rate <= 0 || blockAlign <= 0) return 0;
                    var remain = (long)size - fmt.Length + (size & 1);
                    if (remain > 0) fs.Seek(remain, SeekOrigin.Current);
                }
                else if (id == "data")
                {
                    if (blockAlign <= 0 || rate <= 0) return 0;
                    var dataSize = size > 0 && size <= fs.Length - fs.Position ? size : fs.Length - fs.Position;
                    return (double)dataSize / blockAlign / rate;
                }
                else
                {
                    var skip = (long)size + (size & 1);
                    if (fs.Position + skip > fs.Length) break;
                    fs.Seek(skip, SeekOrigin.Current);
                }
            }
        }
        catch
        {
            // ignore
        }
        return 0;
    }

    /// <summary>用 ffprobe 读取源音频时长（秒）。</summary>
    public static double SourceDuration(string path)
    {
        var fp = FindFfprobe();
        if (fp == null || !File.Exists(path)) return 0;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = fp,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-show_entries");
            psi.ArgumentList.Add("format=duration");
            psi.ArgumentList.Add("-of");
            psi.ArgumentList.Add("csv=p=0");
            psi.ArgumentList.Add(path);
            using var p = Process.Start(psi);
            if (p == null) return 0;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(10000);
            return double.TryParse(output.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        }
        catch
        {
            return 0;
        }
    }
}
