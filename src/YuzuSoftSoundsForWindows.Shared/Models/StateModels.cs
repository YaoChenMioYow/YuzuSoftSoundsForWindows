using System.Text.Json.Serialization;

namespace YuzuSoftSoundsForWindows.Shared;

/// <summary>用户自定义触发器：打开某个程序时播放角色语音标签或自定义语音文件。</summary>
public sealed class CustomTrigger
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("exe")] public string Exe { get; set; } = "";

    [JsonPropertyName("tag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tag { get; set; }

    [JsonPropertyName("file")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? File { get; set; }

    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;

    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }

    [JsonIgnore] public bool IsFile => !string.IsNullOrEmpty(File);
}

/// <summary>manager_state.json：界面选择的持久化状态。</summary>
public sealed class ManagerState
{
    [JsonPropertyName("mode")] public string Mode { get; set; } = "fixed";
    [JsonPropertyName("character")] public string? Character { get; set; } = "roka";
    [JsonPropertyName("rotate_interval")] public int RotateInterval { get; set; } = 30;
    [JsonPropertyName("random_pool")] public List<string> RandomPool { get; set; } = new();
    [JsonPropertyName("custom_triggers")] public List<CustomTrigger> CustomTriggers { get; set; } = new();
    [JsonPropertyName("updated_at")] public string? UpdatedAt { get; set; }

    public ManagerState Clone() => new()
    {
        Mode = Mode,
        Character = Character,
        RotateInterval = RotateInterval,
        RandomPool = new List<string>(RandomPool ?? new()),
        CustomTriggers = (CustomTriggers ?? new()).Select(c => new CustomTrigger
        {
            Id = c.Id, Exe = c.Exe, Tag = c.Tag, File = c.File, Enabled = c.Enabled, Note = c.Note,
        }).ToList(),
        UpdatedAt = UpdatedAt,
    };
}
