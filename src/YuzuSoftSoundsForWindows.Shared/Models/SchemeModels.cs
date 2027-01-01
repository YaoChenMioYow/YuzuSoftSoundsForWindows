using System.Text.Json.Serialization;

namespace YuzuSoftSoundsForWindows.Shared;

/// <summary>音频转码参数（对应原 Python 的 convert 段）。</summary>
public sealed class ConvertOptions
{
    [JsonPropertyName("sample_rate")] public int SampleRate { get; set; } = 48000;
    [JsonPropertyName("channels")] public int Channels { get; set; } = 2;
    [JsonPropertyName("gain_db")] public double GainDb { get; set; } = -6.0;
    [JsonPropertyName("codec")] public string Codec { get; set; } = "pcm_s16le";
}

/// <summary>一个 Windows 系统事件到游戏音频的替换项。</summary>
public sealed class EventItem
{
    [JsonPropertyName("key")] public string Key { get; set; } = "";
    [JsonPropertyName("title_zh")] public string TitleZh { get; set; } = "";
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("why")] public string Why { get; set; } = "";
    [JsonPropertyName("silent")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Silent { get; set; }
    [JsonPropertyName("tag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tag { get; set; }
    [JsonPropertyName("char_variant")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CharVariant { get; set; }
    [JsonPropertyName("character")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Character { get; set; }
    [JsonPropertyName("wav_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WavName { get; set; }
}

/// <summary>内置 / 自定义触发器（前台窗口、开始菜单、登录、关机、窗口状态、程序退出）。</summary>
public sealed class TriggerItem
{
    [JsonPropertyName("id")] public string Id { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "process";
    [JsonPropertyName("match")] public string Match { get; set; } = "";
    [JsonPropertyName("special")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Special { get; set; }
    [JsonPropertyName("title_zh")] public string TitleZh { get; set; } = "";
    [JsonPropertyName("source")] public string Source { get; set; } = "";
    [JsonPropertyName("why")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Why { get; set; }
    [JsonPropertyName("tag")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tag { get; set; }
    [JsonPropertyName("char_variant")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? CharVariant { get; set; }
    [JsonPropertyName("merge_window")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MergeWindow { get; set; }
    [JsonPropertyName("global_window")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? GlobalWindow { get; set; }
    [JsonPropertyName("same_window")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? SameWindow { get; set; }
    [JsonPropertyName("require_gui")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? RequireGui { get; set; }
    [JsonPropertyName("ignore")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Ignore { get; set; }
    [JsonPropertyName("ignore_processes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? IgnoreProcesses { get; set; }
    [JsonPropertyName("enabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Enabled { get; set; }
    [JsonPropertyName("custom")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Custom { get; set; }
    [JsonPropertyName("note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Note { get; set; }
    [JsonPropertyName("file")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? File { get; set; }
    [JsonPropertyName("wav_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? WavName { get; set; }
    [JsonPropertyName("character")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Character { get; set; }
}

/// <summary>
/// scheme_template.json 与渲染后的 scheme_map.json 共用模型：
/// 模板只有 scheme_name_template / description / registry_root / audio_root_note / convert / events / triggers；
/// 渲染结果额外带 scheme_name / mode / character / characters / random_rotate_interval / random_pool。
/// </summary>
public sealed class SchemeDocument
{
    [JsonPropertyName("scheme_name_template")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SchemeNameTemplate { get; set; }
    [JsonPropertyName("description")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; set; }
    [JsonPropertyName("registry_root")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RegistryRoot { get; set; }
    [JsonPropertyName("audio_root_note")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AudioRootNote { get; set; }
    [JsonPropertyName("convert")] public ConvertOptions Convert { get; set; } = new();
    [JsonPropertyName("events")] public List<EventItem> Events { get; set; } = new();
    [JsonPropertyName("triggers")] public List<TriggerItem> Triggers { get; set; } = new();

    [JsonPropertyName("scheme_name")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SchemeName { get; set; }
    [JsonPropertyName("mode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; set; }
    [JsonPropertyName("character")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Character { get; set; }
    [JsonPropertyName("characters")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Characters { get; set; }
    [JsonPropertyName("random_rotate_interval")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? RandomRotateInterval { get; set; }
    [JsonPropertyName("random_pool")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? RandomPool { get; set; }

    [JsonIgnore] public string ModeOrDefault => string.IsNullOrEmpty(Mode) ? "fixed" : Mode!;
}

public sealed class CharacterInfo
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public CharacterInfo(string id, string name) { Id = id; Name = name; }
}

public static class CharacterCatalog
{
    /// <summary>与原 Python 管理器一致的角色顺序与中文名。</summary>
    public static readonly IReadOnlyList<CharacterInfo> All = new List<CharacterInfo>
    {
        new("roka", "芦花"),
        new("yoshino", "芳乃"),
        new("mako", "茉子"),
        new("murasame", "丛雨"),
        new("lena", "蕾娜"),
        new("koharu", "小春"),
        new("mizuha", "三叶"),
        new("rentarou", "廉太郎"),
        new("genjurou", "玄十郎"),
        new("yasuharu", "安晴"),
    };

    public static IReadOnlyList<string> Ids { get; } = All.Select(c => c.Id).ToList();
    public static string NameOf(string? id) => All.FirstOrDefault(c => c.Id == id)?.Name ?? (id ?? "");

    /// <summary>语音标签的中文说明（来自游戏 sysse.ini 的 sysvo.format.* 定义）。</summary>
    public static readonly IReadOnlyDictionary<string, string> TagDescriptions = new Dictionary<string, string>
    {
        ["system"] = "系统设置页",
        ["text"] = "文本设置页",
        ["senren"] = "标题画面",
        ["yuzu"] = "品牌开场",
        ["load"] = "读取存档",
        ["save"] = "保存存档",
        ["goodbye"] = "游戏结束时",
        ["end"] = "退出确认",
        ["dialog"] = "确认对话框",
        ["backlog"] = "回顾日志",
        ["jump"] = "跳转确认",
        ["reset"] = "初始化确认",
        ["extra"] = "额外模式",
        ["after"] = "后日谈",
        ["window"] = "窗口设置",
        ["game"] = "游戏设置",
        ["sound"] = "声音设置",
        ["mouse"] = "鼠标手势",
        ["shortcut"] = "快捷键",
        ["voice"] = "收藏语音",
        ["tittle"] = "标题",
    };

    public static string TagDescription(string tag) => TagDescriptions.TryGetValue(tag, out var d) ? d : "";
    public static string TagOption(string tag) => string.IsNullOrEmpty(TagDescription(tag)) ? tag : $"{tag} — {TagDescription(tag)}";
}
