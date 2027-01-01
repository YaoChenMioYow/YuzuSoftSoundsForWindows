using Xunit;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Tests;

public class PathAndValidationTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (Directory.Exists(Path.Combine(dir.FullName, "windows_sound_changer"))) return dir.FullName;
            dir = dir.Parent!;
        }
        throw new DirectoryNotFoundException("找不到仓库根目录");
    }

    [Fact]
    public void GameDirectoryRejectsMissingDirectory()
    {
        using var ws = new TestWorkspace();
        var svc = new GarbroExtractorService(ws.Paths);
        var result = svc.ValidateGameDirectory(Path.Combine(ws.Root, "not-exists"));
        Assert.False(result.IsValid);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void GameDirectoryRejectsEmptyAndWrongFolder()
    {
        using var ws = new TestWorkspace();
        var svc = new GarbroExtractorService(ws.Paths);
        Assert.False(svc.ValidateGameDirectory(null).IsValid);
        Assert.False(svc.ValidateGameDirectory("").IsValid);

        // 目录存在但没有任何 xp3
        var dir = Path.Combine(ws.Root, "empty-game");
        Directory.CreateDirectory(dir);
        var r = svc.ValidateGameDirectory(dir);
        Assert.False(r.IsValid);
        Assert.Contains(r.Errors, e => e.Contains("voice.xp3"));

        // 只有 voice.xp3 但没有游戏 exe（GARbro 无法识别加密方案）→ 明确报错
        File.WriteAllBytes(Path.Combine(dir, "voice.xp3"), new byte[64]);
        var r2 = svc.ValidateGameDirectory(dir);
        Assert.False(r2.IsValid);
        Assert.Contains(r2.Errors, e => e.Contains("SenrenBanka.exe"));
    }

    [Fact]
    public void GameDirectoryAcceptsRealSenrenBankaRoot()
    {
        using var ws = new TestWorkspace();
        var svc = new GarbroExtractorService(ws.Paths);
        const string real = @"E:\Game\千恋＊万花";
        if (!Directory.Exists(real)) return; // 非本机环境跳过
        var r = svc.ValidateGameDirectory(real);
        Assert.True(r.IsValid, string.Join(";", r.Errors));
        Assert.Contains("voice.xp3", r.Archives);
        Assert.Contains("bgm.xp3", r.Archives);
        Assert.Contains("data.xp3", r.Archives);
        Assert.Contains("patch.xp3", r.Archives);
    }

    [Fact]
    public void AudioPathNamingMatchesPythonConventions()
    {
        Assert.Equal("event__Default__Open.wav", AudioPaths.EventWavName(".Default/Open"));
        // 与原 Python 一致：while safe.startswith("."): safe = safe[1:]
        Assert.Equal("event__Default__.Default.wav", AudioPaths.EventWavName(".Default/.Default"));
        Assert.Equal(@"AppEvents\Schemes\Apps\.Default\Open\.Current", AudioPaths.KeyToRegSubkey(".Default/Open"));
        Assert.Equal("voice__murasame__system.wav", AudioPaths.VoiceVariantWavName("murasame", "system"));
        Assert.Equal("code.exe", AudioPaths.NormalizeExe("Code"));
        Assert.Equal("systemsettings.exe", AudioPaths.NormalizeExe(@"C:\Windows\ImmersiveControlPanel\SystemSettings.exe"));
        // 自定义文件名确定性：相同输入得到相同 WAV 名
        Assert.Equal(AudioPaths.CustomFileWavName("hello.mp3"), AudioPaths.CustomFileWavName("hello.mp3"));
        Assert.StartsWith("custom__", AudioPaths.CustomFileWavName("hello.mp3"));
    }

    [Fact]
    public void SilentWavIsExactly44BytesAndZeroDuration()
    {
        using var ws = new TestWorkspace();
        var dst = Path.Combine(ws.Root, "silent.wav");
        AudioTools.WriteSilentWav(dst, new ConvertOptions { SampleRate = 48000, Channels = 2 });
        Assert.Equal(44, new FileInfo(dst).Length);
        Assert.Equal(0.0, AudioTools.WavDuration(dst), 6);
        var bytes = File.ReadAllBytes(dst);
        Assert.Equal("RIFFWAVE", System.Text.Encoding.ASCII.GetString(bytes, 0, 4) + System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
    }

    [Fact]
    public void WavDurationParsesFfmpegListChunkLayout()
    {
        using var ws = new TestWorkspace();
        // 手工构造带 LIST 块的 WAV：48000Hz 立体声 16bit，1 秒 = 192000 字节
        var dst = Path.Combine(ws.Root, "list.wav");
        using (var fs = File.Create(dst))
        using (var w = new BinaryWriter(fs))
        {
            // LIST 块长度需为偶数：直接写 24 字节对齐块（"INFOISFT" + 4 字节 size + 10 字节文本 + 2 字节 \0\0）
            var listPayload = new byte[24];
            Buffer.BlockCopy(System.Text.Encoding.ASCII.GetBytes("INFOISFT"), 0, listPayload, 0, 8);
            listPayload[8] = 12; // 子块大小
            Buffer.BlockCopy(System.Text.Encoding.ASCII.GetBytes("Lavf61.0.0"), 0, listPayload, 12, 10);
            var dataSize = 192000;
            var riffSize = 4 + (8 + 16) + (8 + listPayload.Length) + (8 + dataSize);
            w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
            w.Write(riffSize);
            w.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
            w.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
            w.Write(16);
            w.Write((short)1); w.Write((short)2); w.Write(48000); w.Write(192000); w.Write((short)4); w.Write((short)16);
            w.Write(System.Text.Encoding.ASCII.GetBytes("LIST"));
            w.Write(listPayload.Length);
            w.Write(listPayload);
            w.Write(System.Text.Encoding.ASCII.GetBytes("data"));
            w.Write(dataSize);
            w.Write(new byte[dataSize]);
        }
        var d = AudioTools.WavDuration(dst);
        Assert.True(Math.Abs(d - 1.0) < 1e-4, $"d={d} len={new FileInfo(dst).Length} first8={string.Join(",", File.ReadAllBytes(dst).Take(12))} fullLenCheck");
    }
}
