using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

public interface IAudioPrepService
{
    string WavDir { get; }
    string? FindFfmpeg();
    /// <summary>转码所有事件 / 触发器 / 角色语音变体到 wav_cache，并生成零帧静音 WAV。</summary>
    Task<PrepareResult> PrepareAsync(SchemeDocument scheme, bool force = false,
        IProgress<PrepareProgress>? progress = null, CancellationToken ct = default);
    /// <summary>把自定义语音文件转成 WAV（已存在且较新则跳过）。</summary>
    void EnsureCustomWav(string fileName, string customDir);
    /// <summary>把用户选择的语音文件复制进 custom_sounds 并立刻转码验证。</summary>
    (string FileName, bool WasCopied) ImportCustomFile(string sourcePath, string customDir);
    void CleanupCustomWav(string fileName);
    string CustomFileWavName(string fileName);
}

public sealed class AudioPrepService : IAudioPrepService
{
    private readonly WorkspacePaths _paths;

    public AudioPrepService(WorkspacePaths paths) => _paths = paths;

    public string WavDir => _paths.WavDir;

    public string? FindFfmpeg() => AudioTools.FindFfmpeg();

    public string CustomFileWavName(string fileName) => AudioPaths.CustomFileWavName(fileName);

    public Task<PrepareResult> PrepareAsync(SchemeDocument scheme, bool force = false,
        IProgress<PrepareProgress>? progress = null, CancellationToken ct = default)
    {
        return Task.Run(() => PrepareCore(scheme, force, progress, ct), ct);
    }

    private PrepareResult PrepareCore(SchemeDocument scheme, bool force, IProgress<PrepareProgress>? progress, CancellationToken ct)
    {
        var ffmpeg = AudioTools.FindFfmpeg();
        if (ffmpeg == null)
            throw new InvalidOperationException("找不到 ffmpeg，请安装 ffmpeg 并加入 PATH，或在环境变量 FFMPEG 中指定路径");

        var convert = scheme.Convert ?? new ConvertOptions();
        var wavDir = _paths.WavDir;
        Directory.CreateDirectory(wavDir);
        var audioRoot = _paths.AudioRoot;

        var result = new PrepareResult();
        var jobs = new List<(string Key, string Src, string Dst)>();

        foreach (var ev in scheme.Events.Where(e => e.Silent != true))
        {
            var src = AudioPaths.ResolveSource(audioRoot, ev.Source);
            if (!File.Exists(src)) { result.Missing.Add(new MissingSource(ev.Key, src)); continue; }
            jobs.Add((ev.Key, src, Path.Combine(wavDir, AudioPaths.EventWavName(ev.Key, ev))));
        }

        foreach (var tr in scheme.Triggers.Where(t => t.Enabled != false))
        {
            var src = AudioPaths.ResolveSource(audioRoot, tr.Source);
            if (!File.Exists(src)) { result.Missing.Add(new MissingSource(tr.Id, src)); continue; }
            jobs.Add(("trigger:" + tr.Id, src, Path.Combine(wavDir, AudioPaths.TriggerWavName(tr.Id, tr))));
        }
        // 停用的触发器也生成 WAV 便于试听；缺文件不报错
        foreach (var tr in scheme.Triggers.Where(t => t.Enabled == false))
        {
            var src = AudioPaths.ResolveSource(audioRoot, tr.Source);
            if (File.Exists(src)) jobs.Add(("trigger:" + tr.Id, src, Path.Combine(wavDir, AudioPaths.TriggerWavName(tr.Id, tr))));
        }

        // 角色语音变体：一次预转所有角色 × 所有标签，切换角色时只需改注册表指向
        var variantTags = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var ev in scheme.Events.Where(e => e.CharVariant == true && !string.IsNullOrEmpty(e.Tag)))
            variantTags.Add(ev.Tag!);
        foreach (var tr in scheme.Triggers.Where(t => t.CharVariant == true && !string.IsNullOrEmpty(t.Tag)))
            variantTags.Add(tr.Tag!);
        var characters = scheme.Characters ?? CharacterCatalog.Ids.ToList();
        foreach (var ch in characters)
        {
            foreach (var tag in variantTags)
            {
                var rel = $"voice/{ch}_{tag}.ogg";
                var src = AudioPaths.ResolveSource(audioRoot, rel);
                if (!File.Exists(src)) { result.Missing.Add(new MissingSource($"variant:{ch}:{tag}", src)); continue; }
                jobs.Add(($"variant:{ch}:{tag}", src, Path.Combine(wavDir, AudioPaths.VoiceVariantWavName(ch, tag))));
            }
        }

        // 静音事件：强制 0 帧 WAV（旧的非 44 字节静音缓存直接替换）
        foreach (var ev in scheme.Events.Where(e => e.Silent == true))
        {
            var dst = Path.Combine(wavDir, AudioPaths.EventWavName(ev.Key, ev));
            var info = new FileInfo(dst);
            if (info.Exists && info.Length == 44) continue;
            if (info.Exists) { try { info.Delete(); } catch { } }
            AudioTools.WriteSilentWav(dst, convert);
            result.SilentGenerated++;
        }

        result.Total = jobs.Count;
        var current = 0;
        foreach (var (key, src, dst) in jobs)
        {
            ct.ThrowIfCancellationRequested();
            current++;
            var file = Path.GetFileName(src);
            progress?.Report(new PrepareProgress { Current = current - 1, Total = jobs.Count, CurrentFile = file, Message = $"转码 {file}" });
            try
            {
                var did = AudioTools.ConvertOne(ffmpeg, src, dst, convert, force);
                if (did) result.Converted++; else result.Skipped++;
                if (File.Exists(dst)) result.TotalBytes += new FileInfo(dst).Length;
            }
            catch (Exception ex)
            {
                if (!key.StartsWith("trigger:custom:", StringComparison.Ordinal))
                    throw;
                try { if (File.Exists(dst)) File.Delete(dst); } catch { }
                var last = ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? ex.Message;
                if (last.Length > 200) last = last[..200];
                result.Failed.Add(new FailedSource(key, src, last));
            }
        }
        progress?.Report(new PrepareProgress { Current = jobs.Count, Total = jobs.Count, Message = "WAV 准备完成" });
        return result;
    }

    public void EnsureCustomWav(string fileName, string customDir)
    {
        var src = Path.Combine(customDir, Path.GetFileName(fileName));
        if (!File.Exists(src)) throw new FileNotFoundException($"自定义语音文件不存在：{src}", src);
        var ffmpeg = AudioTools.FindFfmpeg() ?? throw new InvalidOperationException("找不到 ffmpeg");
        var dst = Path.Combine(_paths.WavDir, AudioPaths.CustomFileWavName(fileName));
        try
        {
            AudioTools.ConvertOne(ffmpeg, src, dst, new ConvertOptions(), force: false);
        }
        catch
        {
            try { if (File.Exists(dst)) File.Delete(dst); } catch { }
            throw;
        }
    }

    public (string FileName, bool WasCopied) ImportCustomFile(string sourcePath, string customDir)
    {
        if (!File.Exists(sourcePath)) throw new FileNotFoundException($"文件不存在：{sourcePath}", sourcePath);
        var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
        if (!AudioPaths.AudioExtensionSet.Contains(ext))
            throw new InvalidOperationException($"不支持的格式 {ext}，支持：{string.Join(" ", AudioPaths.AudioExtensions.OrderBy(x => x))}");
        Directory.CreateDirectory(customDir);
        var srcInfo = new FileInfo(sourcePath);
        var dst = Path.Combine(customDir, srcInfo.Name);
        var copied = false;
        if (!Path.GetFullPath(dst).Equals(Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase))
        {
            if (File.Exists(dst) && new FileInfo(dst).Length != srcInfo.Length)
            {
                var i = 2;
                var stem = Path.GetFileNameWithoutExtension(srcInfo.Name);
                var extName = Path.GetExtension(srcInfo.Name);
                while (File.Exists(Path.Combine(customDir, $"{stem}-{i}{extName}"))) i++;
                dst = Path.Combine(customDir, $"{stem}-{i}{extName}");
            }
            if (!File.Exists(dst))
            {
                File.Copy(sourcePath, dst);
                copied = true;
            }
        }
        try
        {
            EnsureCustomWav(Path.GetFileName(dst), customDir);
        }
        catch (Exception ex)
        {
            if (copied) { try { File.Delete(dst); } catch { } }
            var last = ex.Message.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? ex.Message;
            throw new InvalidOperationException($"ffmpeg 无法解码 {srcInfo.Name}（{last}）", ex);
        }
        return (Path.GetFileName(dst), copied);
    }

    public void CleanupCustomWav(string fileName)
    {
        try
        {
            var p = Path.Combine(_paths.WavDir, AudioPaths.CustomFileWavName(fileName));
            if (File.Exists(p)) File.Delete(p);
        }
        catch
        {
            // ignore
        }
    }
}
