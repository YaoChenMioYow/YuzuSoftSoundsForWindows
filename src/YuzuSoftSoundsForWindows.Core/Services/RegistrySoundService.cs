using System.Text.Json.Serialization;
using Microsoft.Win32;
using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

public sealed class RegistryValueSnapshot
{
    [JsonPropertyName("existed")] public bool Existed { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
    [JsonPropertyName("type")] public int? Type { get; set; }
}

public sealed class BackupEventEntry
{
    [JsonPropertyName("reg_subkey")] public string RegSubkey { get; set; } = "";
    [JsonPropertyName("existed")] public bool Existed { get; set; }
    [JsonPropertyName("value")] public string? Value { get; set; }
    [JsonPropertyName("type")] public int? Type { get; set; }
}

public sealed class BackupDocument
{
    [JsonPropertyName("created_at")] public string CreatedAt { get; set; } = "";
    [JsonPropertyName("scheme_name")] public string SchemeName { get; set; } = "";
    [JsonPropertyName("scheme_file")] public string? SchemeFile { get; set; }
    [JsonPropertyName("windows")] public string Windows { get; set; } = "HKCU AppEvents\\Schemes\\Apps";
    [JsonPropertyName("events")] public Dictionary<string, BackupEventEntry> Events { get; set; } = new();
    [JsonPropertyName("schemes_default")] public BackupEventEntry? SchemesDefault { get; set; }
    [JsonPropertyName("names_subkey")] public string NamesSubkey { get; set; } = "";
    [JsonPropertyName("names_key_existed")] public bool NamesKeyExisted { get; set; }
}

/// <summary>注册表读写抽象（便于测试与模拟）。仅操作 HKCU，不需要管理员。</summary>
public interface IRegistrySoundService
{
    RegistryValueSnapshot ReadValue(string subkey);
    void WriteValue(string subkey, string value);
    void DeleteValue(string subkey);
    bool KeyExists(string subkey);
    void DeleteKey(string subkey);
    BackupDocument CreateBackup(SchemeDocument scheme, string schemeFilePath);
    void RestoreBackup(BackupDocument backup);
    bool ApplyEventValue(string key, string wavPath);
}

public sealed class RegistrySoundService : IRegistrySoundService
{
    public RegistryValueSnapshot ReadValue(string subkey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subkey, writable: false);
            if (key == null) return new RegistryValueSnapshot { Existed = false };
            var kind = key.GetValueKind(DefaultValueName);
            var value = key.GetValue(DefaultValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
            return new RegistryValueSnapshot
            {
                Existed = true,
                Value = value?.ToString() ?? "",
                Type = (int)kind,
            };
        }
        catch (Exception)
        {
            return new RegistryValueSnapshot { Existed = false };
        }
    }

    private const string DefaultValueName = "";

    public void WriteValue(string subkey, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subkey, writable: true);
        key.SetValue(DefaultValueName, value, RegistryValueKind.String);
    }

    public void DeleteValue(string subkey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subkey, writable: true);
            key?.DeleteValue(DefaultValueName, throwOnMissingValue: false);
        }
        catch (Exception)
        {
            // 忽略：与 Python 版 delete_reg_value 一致
        }
    }

    public bool KeyExists(string subkey)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(subkey, writable: false);
            return key != null;
        }
        catch
        {
            return false;
        }
    }

    public void DeleteKey(string subkey)
    {
        try
        {
            if (!string.IsNullOrEmpty(subkey)) Registry.CurrentUser.DeleteSubKey(subkey, throwOnMissingSubKey: false);
        }
        catch
        {
            // ignore
        }
    }

    public bool ApplyEventValue(string key, string wavPath)
    {
        try
        {
            WriteValue(AudioPaths.KeyToRegSubkey(key), wavPath);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public BackupDocument CreateBackup(SchemeDocument scheme, string schemeFilePath)
    {
        var doc = new BackupDocument
        {
            CreatedAt = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss"),
            SchemeName = scheme.SchemeName ?? "Custom",
            SchemeFile = schemeFilePath,
            Windows = "HKCU " + AudioPaths.RegAppsRoot,
            SchemesDefault = SnapshotWithSubkey(AudioPaths.RegSchemesKey),
            NamesSubkey = $@"{AudioPaths.RegNamesKey}\{scheme.SchemeName ?? "Custom"}",
            NamesKeyExisted = KeyExists($@"{AudioPaths.RegNamesKey}\{scheme.SchemeName ?? "Custom"}"),
        };
        foreach (var ev in scheme.Events)
        {
            var subkey = AudioPaths.KeyToRegSubkey(ev.Key);
            var snap = ReadValue(subkey);
            doc.Events[ev.Key] = new BackupEventEntry
            {
                RegSubkey = subkey,
                Existed = snap.Existed,
                Value = snap.Value,
                Type = snap.Type,
            };
        }
        return doc;
    }

    private BackupEventEntry SnapshotWithSubkey(string subkey)
    {
        var snap = ReadValue(subkey);
        return new BackupEventEntry { RegSubkey = subkey, Existed = snap.Existed, Value = snap.Value, Type = snap.Type };
    }

    public void RestoreBackup(BackupDocument backup)
    {
        foreach (var (key, info) in backup.Events)
        {
            var subkey = string.IsNullOrEmpty(info.RegSubkey) ? AudioPaths.KeyToRegSubkey(key) : info.RegSubkey;
            if (info.Existed && info.Value != null) WriteRaw(subkey, info.Value, info.Type);
            else DeleteValue(subkey);
        }
        if (backup.SchemesDefault != null)
        {
            if (backup.SchemesDefault.Existed && backup.SchemesDefault.Value != null)
                WriteRaw(AudioPaths.RegSchemesKey, backup.SchemesDefault.Value, backup.SchemesDefault.Type);
        }
        if (!backup.NamesKeyExisted && !string.IsNullOrEmpty(backup.NamesSubkey))
            DeleteKey(backup.NamesSubkey);
    }

    private void WriteRaw(string subkey, string value, int? type)
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(subkey, writable: true);
            var kind = type.HasValue && Enum.IsDefined(typeof(RegistryValueKind), type.Value)
                ? (RegistryValueKind)type.Value
                : RegistryValueKind.String;
            // 兼容 Python 版备份里 type=1 (REG_SZ) 等数值
            if (kind == RegistryValueKind.Unknown) kind = RegistryValueKind.String;
            key.SetValue(DefaultValueName, value, kind);
        }
        catch
        {
            // 单个值失败不中断恢复，与 Python 版一致
        }
    }
}
