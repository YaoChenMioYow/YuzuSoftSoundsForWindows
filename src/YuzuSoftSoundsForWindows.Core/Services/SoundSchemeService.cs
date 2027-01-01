using YuzuSoftSoundsForWindows.Shared;

namespace YuzuSoftSoundsForWindows.Core.Services;

public interface ISoundSchemeService
{
    string TemplatePath { get; }
    string DataDir { get; }

    SchemeDocument LoadTemplate();
    SchemeDocument? CurrentScheme();
    ManagerState LoadState();
    void SaveState(ManagerState state);
    ManagerState NormalizeState(ManagerState state);

    /// <summary>渲染模板为具体方案（角色语音用具体角色填充）。</summary>
    SchemeDocument Render(string mode, string? character, int rotateInterval = 30,
        Dictionary<string, string>? assignments = null, int? seed = null,
        IReadOnlyList<string>? pool = null, IReadOnlyList<CustomTrigger>? custom = null);

    IReadOnlyList<string> EnabledTags();
    IReadOnlyList<string> NormalizePool(IEnumerable<string>? pool);
    IReadOnlyList<string> PoolChoices(IReadOnlyList<string> pool);
    string PoolLabel(IReadOnlyList<string> pool);
    List<CustomTrigger> NormalizeCustomTriggers(IEnumerable<CustomTrigger>? items);
    List<CustomTrigger> SchemeCustomTriggers(SchemeDocument scheme);
    string NormalizeExe(string? exe);
    string TagOption(string tag);
    string TagFromOption(string option);
    string DefaultCharacter { get; }
}

public sealed class SoundSchemeService : ISoundSchemeService
{
    private readonly WorkspacePaths _paths;

    public SoundSchemeService(WorkspacePaths paths) => _paths = paths;

    public string TemplatePath => _paths.TemplatePath;
    public string DataDir => _paths.DataDir;
    public string DefaultCharacter => CharacterCatalog.Ids[0];

    public SchemeDocument LoadTemplate()
    {
        _paths.EnsureTemplate();
        var json = File.ReadAllText(_paths.TemplatePath);
        var doc = JsonDefaults.Deserialize<SchemeDocument>(json)
                  ?? throw new InvalidOperationException("方案模板解析失败: " + _paths.TemplatePath);
        doc.Events ??= new();
        doc.Triggers ??= new();
        doc.Convert ??= new ConvertOptions();
        return doc;
    }

    public SchemeDocument? CurrentScheme()
    {
        try
        {
            if (!File.Exists(_paths.SchemePath)) return null;
            return JsonDefaults.Deserialize<SchemeDocument>(File.ReadAllText(_paths.SchemePath));
        }
        catch
        {
            return null;
        }
    }

    public ManagerState LoadState()
    {
        ManagerState? st = null;
        try
        {
            if (File.Exists(_paths.StatePath))
                st = JsonDefaults.Deserialize<ManagerState>(File.ReadAllText(_paths.StatePath));
        }
        catch
        {
            st = null;
        }

        if (st == null)
        {
            var sch = CurrentScheme();
            st = new ManagerState
            {
                Mode = sch?.ModeOrDefault ?? "fixed",
                Character = sch?.Character ?? DefaultCharacter,
                RotateInterval = sch?.RandomRotateInterval ?? 30,
                RandomPool = NormalizePool(sch?.RandomPool).ToList(),
            };
        }
        return NormalizeState(st);
    }

    public ManagerState NormalizeState(ManagerState state)
    {
        state ??= new ManagerState();
        var mode = string.Equals(state.Mode, "random", StringComparison.OrdinalIgnoreCase) ? "random" : "fixed";
        var character = CharacterCatalog.Ids.Contains(state.Character ?? "") ? state.Character : DefaultCharacter;
        return new ManagerState
        {
            Mode = mode,
            Character = character,
            RotateInterval = Math.Clamp(state.RotateInterval, 0, 3600),
            RandomPool = NormalizePool(state.RandomPool).ToList(),
            CustomTriggers = NormalizeCustomTriggers(state.CustomTriggers),
            UpdatedAt = state.UpdatedAt,
        };
    }

    public void SaveState(ManagerState state)
    {
        var normalized = NormalizeState(state);
        normalized.UpdatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        Directory.CreateDirectory(_paths.DataDir);
        WriteAtomic(_paths.StatePath, JsonDefaults.Serialize(normalized));
    }

    private static void WriteAtomic(string path, string content)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new System.Text.UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    public IReadOnlyList<string> EnabledTags()
    {
        var tpl = LoadTemplate();
        var seen = new List<string>();
        foreach (var item in tpl.Events.Cast<object>().Concat(tpl.Triggers))
        {
            string? tag = item switch
            {
                EventItem e => e.CharVariant == true ? e.Tag : null,
                TriggerItem t => t.CharVariant == true ? t.Tag : null,
                _ => null,
            };
            if (!string.IsNullOrEmpty(tag) && !seen.Contains(tag)) seen.Add(tag);
        }
        seen.Sort(StringComparer.Ordinal);
        return seen;
    }

    public IReadOnlyList<string> NormalizePool(IEnumerable<string>? pool)
    {
        if (pool == null) return Array.Empty<string>();
        var wanted = pool.Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x.Trim().ToLowerInvariant()).ToHashSet();
        return CharacterCatalog.Ids.Where(wanted.Contains).ToList();
    }

    public IReadOnlyList<string> PoolChoices(IReadOnlyList<string> pool) =>
        pool.Count > 0 ? pool : CharacterCatalog.Ids;

    public string PoolLabel(IReadOnlyList<string> pool)
    {
        var p = NormalizePool(pool);
        if (p.Count == 0) return $"全部 {CharacterCatalog.Ids.Count} 名角色（池为空）";
        return string.Join("、", p.Select(CharacterCatalog.NameOf)) + $"（{p.Count} 人）";
    }

    public string NormalizeExe(string? exe) => AudioPaths.NormalizeExe(exe);

    public string TagOption(string tag) => CharacterCatalog.TagOption(tag);

    public string TagFromOption(string option)
    {
        if (string.IsNullOrEmpty(option)) return "";
        var idx = option.IndexOf(" — ", StringComparison.Ordinal);
        return (idx >= 0 ? option[..idx] : option).Trim().ToLowerInvariant();
    }

    public List<CustomTrigger> NormalizeCustomTriggers(IEnumerable<CustomTrigger>? items)
    {
        var tags = EnabledTags().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outList = new List<CustomTrigger>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in items ?? Enumerable.Empty<CustomTrigger>())
        {
            if (it == null) continue;
            var exe = NormalizeExe(it.Exe);
            if (string.IsNullOrEmpty(exe) || !seen.Add(exe)) continue;
            var note = (it.Note ?? "").Trim();
            var enabled = it.Enabled;
            var fname = AudioPaths.PathBaseName(it.File).Trim();
            if (!string.IsNullOrEmpty(fname))
            {
                outList.Add(new CustomTrigger
                {
                    Id = $"custom:{exe}", Exe = exe, File = fname, Enabled = enabled,
                    Note = string.IsNullOrEmpty(note) ? null : note,
                });
                continue;
            }
            var tag = (it.Tag ?? "").Trim().ToLowerInvariant();
            if (!tags.Contains(tag)) continue;
            outList.Add(new CustomTrigger
            {
                Id = $"custom:{exe}", Exe = exe, Tag = tag, Enabled = enabled,
                Note = string.IsNullOrEmpty(note) ? null : note,
            });
        }
        return outList;
    }

    public List<CustomTrigger> SchemeCustomTriggers(SchemeDocument scheme)
    {
        var outList = new List<CustomTrigger>();
        foreach (var t in scheme.Triggers.Where(t => t.Custom == true))
        {
            var d = new CustomTrigger
            {
                Id = t.Id,
                Exe = (t.Match ?? "").ToLowerInvariant(),
                Enabled = t.Enabled ?? true,
                Note = t.Note,
            };
            if (!string.IsNullOrEmpty(t.File)) d.File = t.File;
            else d.Tag = (t.Tag ?? "").ToLowerInvariant();
            outList.Add(d);
        }
        return outList;
    }

    public SchemeDocument Render(string mode, string? character, int rotateInterval = 30,
        Dictionary<string, string>? assignments = null, int? seed = null,
        IReadOnlyList<string>? pool = null, IReadOnlyList<CustomTrigger>? custom = null)
    {
        var tpl = LoadTemplate();
        var rng = seed.HasValue ? new Random(seed.Value) : new Random();
        var normalizedPool = NormalizePool(pool ?? Array.Empty<string>()).ToList();
        var choices = PoolChoices(normalizedPool).ToList();
        var customList = NormalizeCustomTriggers(custom ?? Array.Empty<CustomTrigger>());
        mode = mode == "random" ? "random" : "fixed";
        if (mode == "fixed" && !CharacterCatalog.Ids.Contains(character ?? ""))
            character = DefaultCharacter;

        var customItems = new List<TriggerItem>();
        foreach (var c in customList)
        {
            var name = string.IsNullOrEmpty(c.Note) ? c.Exe : c.Note!;
            if (c.IsFile)
            {
                customItems.Add(new TriggerItem
                {
                    Id = c.Id,
                    Type = "process",
                    Match = c.Exe,
                    Special = null,
                    TitleZh = $"打开 {name}",
                    Source = Path.Combine(_paths.CustomSoundsDir, c.File!),
                    Tag = "",
                    CharVariant = false,
                    Custom = true,
                    Enabled = c.Enabled,
                    Note = c.Note,
                    File = c.File,
                    WavName = AudioPaths.CustomFileWavName(c.File!),
                    Why = $"自定义触发器：前台窗口进入 {c.Exe} 时，播放自定义语音文件 {c.File}（与角色无关）",
                });
                continue;
            }
            customItems.Add(new TriggerItem
            {
                Id = c.Id,
                Type = "process",
                Match = c.Exe,
                Special = null,
                TitleZh = $"打开 {name}",
                Source = $"voice/{{char}}_{c.Tag}.ogg",
                Tag = c.Tag,
                CharVariant = true,
                Custom = true,
                Enabled = c.Enabled,
                Note = c.Note,
                Why = $"自定义触发器：前台窗口进入 {c.Exe} 时，播放当前角色的 {c.Tag} 语音（{CharacterCatalog.TagDescription(c.Tag ?? "")}）",
            });
        }

        var display = mode == "random" ? "随机角色" : CharacterCatalog.NameOf(character);
        var templateName = tpl.SchemeNameTemplate ?? "千恋＊万花 · {char_name} Windows 系统音效方案";
        var outDoc = new SchemeDocument
        {
            Description = tpl.Description,
            RegistryRoot = tpl.RegistryRoot,
            AudioRootNote = tpl.AudioRootNote,
            Convert = tpl.Convert ?? new ConvertOptions(),
            SchemeName = templateName.Replace("{char_name}", display),
            Mode = mode,
            Character = mode == "fixed" ? character : null,
            Characters = CharacterCatalog.Ids.ToList(),
            RandomRotateInterval = mode == "random" ? Math.Max(0, rotateInterval) : 0,
            RandomPool = mode == "random" ? normalizedPool : new List<string>(),
        };

        foreach (var raw in tpl.Events)
        {
            var item = CloneEvent(raw);
            if (item.CharVariant == true)
            {
                var ident = item.Key;
                var c = mode == "fixed"
                    ? character!
                    : (assignments != null && assignments.TryGetValue(ident, out var assigned) && !string.IsNullOrEmpty(assigned)
                        ? assigned
                        : choices[rng.Next(choices.Count)]);
                item.Source = item.Source.Replace("{char}", c);
                item.Character = c;
                item.WavName = AudioPaths.VoiceVariantWavName(c, item.Tag ?? "");
                item.Why = (item.Why ?? "").Replace("{char_name}", CharacterCatalog.NameOf(c));
            }
            outDoc.Events.Add(item);
        }

        var allTriggers = tpl.Triggers.Concat(customItems).ToList();
        foreach (var raw in allTriggers)
        {
            var item = CloneTrigger(raw);
            if (item.CharVariant == true)
            {
                var ident = item.Id;
                var c = mode == "fixed"
                    ? character!
                    : (assignments != null && assignments.TryGetValue(ident, out var assigned) && !string.IsNullOrEmpty(assigned)
                        ? assigned
                        : choices[rng.Next(choices.Count)]);
                item.Source = item.Source.Replace("{char}", c);
                item.Character = c;
                item.WavName = AudioPaths.VoiceVariantWavName(c, item.Tag ?? "");
                item.Why = (item.Why ?? "").Replace("{char_name}", CharacterCatalog.NameOf(c));
            }
            outDoc.Triggers.Add(item);
        }
        return outDoc;
    }

    private static EventItem CloneEvent(EventItem e) => new()
    {
        Key = e.Key, TitleZh = e.TitleZh, Source = e.Source, Why = e.Why, Silent = e.Silent,
        Tag = e.Tag, CharVariant = e.CharVariant, Character = e.Character, WavName = e.WavName,
    };

    private static TriggerItem CloneTrigger(TriggerItem t) => new()
    {
        Id = t.Id, Type = t.Type, Match = t.Match, Special = t.Special, TitleZh = t.TitleZh,
        Source = t.Source, Why = t.Why, Tag = t.Tag, CharVariant = t.CharVariant,
        MergeWindow = t.MergeWindow, GlobalWindow = t.GlobalWindow, SameWindow = t.SameWindow,
        RequireGui = t.RequireGui,
        Ignore = t.Ignore != null ? new List<string>(t.Ignore) : null,
        IgnoreProcesses = t.IgnoreProcesses != null ? new List<string>(t.IgnoreProcesses) : null,
        Enabled = t.Enabled, Custom = t.Custom, Note = t.Note, File = t.File,
        WavName = t.WavName, Character = t.Character,
    };
}
