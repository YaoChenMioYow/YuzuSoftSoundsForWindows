using YuzuSoftSoundsForWindows.Core;
using YuzuSoftSoundsForWindows.Core.Services;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Tests;

internal sealed class TestWorkspace : IDisposable
{
    public string Root { get; }
    public WorkspacePaths Paths { get; }

    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "yuzu-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        var data = Path.Combine(Root, "data");
        var audio = Path.Combine(Root, "extracted_audio");
        Paths = new WorkspacePaths(Root, data, audio);
        Directory.CreateDirectory(data);
        Directory.CreateDirectory(audio);
        var tplSrc = Path.Combine(AppContext.BaseDirectory, "templates", "scheme_template.json");
        if (!File.Exists(tplSrc))
        {
            // fallback: repo path
            tplSrc = FindRepoTemplate();
        }
        File.Copy(tplSrc, Paths.TemplatePath, overwrite: true);
    }

    private static string FindRepoTemplate()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var p = Path.Combine(dir.FullName, "windows_sound_changer", "scheme_template.json");
            if (File.Exists(p)) return p;
            dir = dir.Parent!;
        }
        throw new FileNotFoundException("找不到 scheme_template.json");
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, recursive: true); } catch { }
    }
}

/// <summary>内存版注册表实现：不触碰真实 HKCU，验证备份/恢复与写入行为。</summary>
public sealed class InMemoryRegistryService : IRegistrySoundService
{
    public Dictionary<string, RegistryValueSnapshot> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExtraKeys { get; } = new(StringComparer.OrdinalIgnoreCase);

    public RegistryValueSnapshot ReadValue(string subkey)
    {
        return Values.TryGetValue(subkey, out var v)
            ? new RegistryValueSnapshot { Existed = v.Existed, Value = v.Value, Type = v.Type }
            : new RegistryValueSnapshot { Existed = false };
    }

    public void WriteValue(string subkey, string value)
        => Values[subkey] = new RegistryValueSnapshot { Existed = true, Value = value, Type = 1 };

    public void DeleteValue(string subkey)
        => Values.Remove(subkey);

    public bool KeyExists(string subkey) => Values.ContainsKey(subkey) || ExtraKeys.Contains(subkey);

    public void DeleteKey(string subkey) => ExtraKeys.Remove(subkey);

    public bool ApplyEventValue(string key, string wavPath)
    {
        WriteValue(AudioPaths.KeyToRegSubkey(key), wavPath);
        return true;
    }

    public BackupDocument CreateBackup(SchemeDocument scheme, string schemeFilePath)
    {
        var doc = new BackupDocument
        {
            CreatedAt = DateTime.Now.ToString("O"),
            SchemeName = scheme.SchemeName ?? "Custom",
            SchemeFile = schemeFilePath,
            SchemesDefault = SnapshotEntry(AudioPaths.RegSchemesKey),
            NamesSubkey = $@"{AudioPaths.RegNamesKey}\{scheme.SchemeName}",
            NamesKeyExisted = KeyExists($@"{AudioPaths.RegNamesKey}\{scheme.SchemeName}"),
        };
        foreach (var ev in scheme.Events)
        {
            var sub = AudioPaths.KeyToRegSubkey(ev.Key);
            var s = ReadValue(sub);
            doc.Events[ev.Key] = new BackupEventEntry { RegSubkey = sub, Existed = s.Existed, Value = s.Value, Type = s.Type };
        }
        return doc;
    }

    private BackupEventEntry SnapshotEntry(string sub)
    {
        var s = ReadValue(sub);
        return new BackupEventEntry { RegSubkey = sub, Existed = s.Existed, Value = s.Value, Type = s.Type };
    }

    public void RestoreBackup(BackupDocument backup)
    {
        foreach (var (k, info) in backup.Events)
        {
            var sub = string.IsNullOrEmpty(info.RegSubkey) ? AudioPaths.KeyToRegSubkey(k) : info.RegSubkey;
            if (info.Existed && info.Value != null) WriteValue(sub, info.Value);
            else DeleteValue(sub);
        }
        if (backup.SchemesDefault != null)
        {
            if (backup.SchemesDefault.Existed && backup.SchemesDefault.Value != null)
                WriteValue(AudioPaths.RegSchemesKey, backup.SchemesDefault.Value);
        }
        if (!backup.NamesKeyExisted && !string.IsNullOrEmpty(backup.NamesSubkey))
            DeleteKey(backup.NamesSubkey);
    }
}
