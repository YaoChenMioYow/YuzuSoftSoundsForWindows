using Xunit;
using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Tests;

public class SchemeAndRegistryTests
{
    [Fact]
    public void TemplateRendersFixedAndRandomModes()
    {
        using var ws = new TestWorkspace();
        var schemes = new SoundSchemeService(ws.Paths);

        var tpl = schemes.LoadTemplate();
        Assert.Equal(72, tpl.Events.Count);

        var fixedSch = schemes.Render("fixed", "murasame", 30, pool: null, custom: Array.Empty<CustomTrigger>());
        Assert.Equal("fixed", fixedSch.Mode);
        Assert.Equal("murasame", fixedSch.Character);
        Assert.Contains("丛雨", fixedSch.SchemeName);

        // 随机池为空 = 全部角色；指定池只从池里抽
        var poolSch = schemes.Render("random", null, 45, seed: 42, pool: new[] { "roka", "lena" });
        Assert.Equal("random", poolSch.Mode);
        Assert.Equal(45, poolSch.RandomRotateInterval);
        foreach (var e in poolSch.Events.Where(e => e.CharVariant == true))
        {
            Assert.Contains(e.Character, new[] { "roka", "lena" });
            Assert.Contains($"voice__{e.Character}__{e.Tag}.wav", e.WavName);
        }
        Assert.Equal(2, schemes.NormalizePool(new[] { "roka", "lena", "lena", "bogus" }).Count);
        Assert.Equal("全部 10 名角色（池为空）", schemes.PoolLabel(Array.Empty<string>()));
    }

    [Fact]
    public void EnabledTagsAndCustomTriggerNormalization()
    {
        using var ws = new TestWorkspace();
        var schemes = new SoundSchemeService(ws.Paths);
        var tags = schemes.EnabledTags();
        Assert.Contains("system", tags);
        Assert.Contains("text", tags);
        Assert.Contains("senren", tags);

        var items = new List<CustomTrigger>
        {
            new() { Exe = "Code", Tag = "text", Note = "VS Code" },
            new() { Exe = "Code.exe", Tag = "yuzu" },               // 重复 exe 只保留第一条
            new() { Exe = "bad.exe", Tag = "not-a-tag" },           // 未启用的标签被过滤
            new() { Exe = @"D:\Tools\foo", File = "my voice.mp3", Note = "自定义文件" },
        };
        var norm = schemes.NormalizeCustomTriggers(items);
        Assert.Equal(2, norm.Count);
        Assert.Equal("code.exe", norm[0].Exe);
        Assert.Equal("text", norm[0].Tag);
        Assert.Equal("foo.exe", norm[1].Exe);
        Assert.Equal("my voice.mp3", norm[1].File);

        // 渲染后生成 custom=true 的触发器项，且可通过 SchemeCustomTriggers 还原对比
        var sch = schemes.Render("fixed", "roka", custom: norm);
        Assert.Equal(2, sch.Triggers.Count(t => t.Custom == true));
        var roundtrip = schemes.SchemeCustomTriggers(sch);
        Assert.Equal(norm.Count, roundtrip.Count);
        Assert.Equal("my voice.mp3", roundtrip.First(c => c.File != null).File);
    }

    [Fact]
    public void RegistryBackupRestoreRoundTripPreservesOriginalValues()
    {
        using var ws = new TestWorkspace();
        var schemes = new SoundSchemeService(ws.Paths);
        var reg = new InMemoryRegistryService();
        var sch = schemes.Render("fixed", "roka", custom: Array.Empty<CustomTrigger>());

        // 模拟原始注册表：.Default\SystemExit 原本指向 C:\Windows\media\Windows Exit Windows.wav；.Default\.Default 原本不存在
        reg.WriteValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit"), @"C:\Windows\media\Windows Exit Windows.wav");
        reg.WriteValue(AudioPaths.RegSchemesKey, "Windows 默认");

        var baseline = reg.CreateBackup(sch, ws.Paths.SchemePath);
        Assert.True(baseline.Events[".Default/SystemExit"].Existed);
        Assert.False(baseline.Events[".Default/.Default"].Existed);
        Assert.Equal("Windows 默认", baseline.SchemesDefault?.Value);

        // 写入替换值（覆盖 + 原本不存在的键）
        reg.WriteValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit"), @"E:\wav\voice__roka__end.wav");
        reg.WriteValue(AudioPaths.KeyToRegSubkey(".Default/.Default"), @"E:\wav\event__Default__Default.wav");
        reg.WriteValue(AudioPaths.RegSchemesKey, sch.SchemeName!);
        Assert.NotEqual(baseline.Events[".Default/SystemExit"].Value, reg.ReadValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit")).Value);

        // 恢复备份
        reg.RestoreBackup(baseline);
        Assert.Equal(@"C:\Windows\media\Windows Exit Windows.wav", reg.ReadValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit")).Value);
        Assert.False(reg.ReadValue(AudioPaths.KeyToRegSubkey(".Default/.Default")).Existed);
        Assert.Equal("Windows 默认", reg.ReadValue(AudioPaths.RegSchemesKey).Value);
    }

    [Fact]
    public void SoundManagerApplyCreatesBaselineOnceAndRestoreUsesIt()
    {
        using var ws = new TestWorkspace();
        // 造齐 10 角色 × 8 标签的假源文件（空文件仅用于验证路径检查阶段会列出 missing，不触发 ffmpeg）
        foreach (var ch in CharacterCatalog.Ids)
            foreach (var tag in GarbroExtractorService.RequiredVariantTags)
            {
                var p = Path.Combine(ws.Paths.AudioRoot, "voice", $"{ch}_{tag}.ogg");
                Directory.CreateDirectory(Path.GetDirectoryName(p)!);
                File.WriteAllBytes(p, new byte[] { 1, 2, 3 });
            }

        var reg = new InMemoryRegistryService();
        reg.WriteValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit"), @"C:\orig\exit.wav");
        var schemes = new SoundSchemeService(ws.Paths);
        var audio = new AudioPrepService(ws.Paths);
        var mgr = new SoundManagerService(ws.Paths, schemes, audio, reg);

        var sch = schemes.Render("fixed", "murasame", custom: Array.Empty<CustomTrigger>());
        ManagerApplyMinimalWavs(ws, sch, reg, mgr);

        Assert.True(File.Exists(ws.Paths.BaselineBackup));
        Assert.NotEqual(@"C:\orig\exit.wav", reg.ReadValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit")).Value);

        // 确认基线备份不被二次 apply 覆盖：把注册表改掉再 apply，仍保留最初 orig
        reg.WriteValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit"), @"C:\changed\other.wav");
        var sch2 = schemes.Render("fixed", "roka", custom: Array.Empty<CustomTrigger>());
        ManagerApplyMinimalWavs(ws, sch2, reg, mgr);
        var res = mgr.RestoreBaseline();
        Assert.Equal(sch.Events.Count, res.Restored);
        Assert.Equal(@"C:\orig\exit.wav", reg.ReadValue(AudioPaths.KeyToRegSubkey(".Default/SystemExit")).Value);
    }

    private static void ManagerApplyMinimalWavs(TestWorkspace ws, SchemeDocument sch,
        InMemoryRegistryService reg, SoundManagerService mgr)
    {
        // 直接写入假 WAV 文件模拟 prepare 输出（避免依赖 ffmpeg 转码假 ogg），再执行注册表应用
        foreach (var ev in sch.Events)
        {
            var wav = Path.Combine(ws.Paths.WavDir, AudioPaths.EventWavName(ev.Key, ev));
            if (!File.Exists(wav)) AudioTools.WriteSilentWav(wav, sch.Convert);
        }
        Directory.CreateDirectory(ws.Paths.WavDir);
        mgr.ApplySchemeToRegistry(sch, createBaseline: true);
    }
}
