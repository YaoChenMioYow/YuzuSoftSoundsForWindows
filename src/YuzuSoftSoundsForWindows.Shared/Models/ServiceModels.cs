namespace YuzuSoftSoundsForWindows.Shared;

/// <summary>转码准备阶段进度。</summary>
public sealed class PrepareProgress
{
    public int Current { get; init; }
    public int Total { get; init; }
    public string CurrentFile { get; init; } = "";
    public string Message { get; init; } = "";
    public double Percent => Total > 0 ? Math.Clamp((double)Current / Total, 0, 1) : 0;
}

public sealed class PrepareResult
{
    public int Converted { get; set; }
    public int Skipped { get; set; }
    public int SilentGenerated { get; set; }
    public List<MissingSource> Missing { get; set; } = new();
    public List<FailedSource> Failed { get; set; } = new();
    public long TotalBytes { get; set; }
    public int Total { get; set; }
    public bool Cancelled { get; set; }
}

public sealed record MissingSource(string Key, string Path);
public sealed record FailedSource(string Key, string Path, string Error);

/// <summary>替换表单 / 状态表的一行。字段与原 Python collect_status 对齐。</summary>
public sealed class SoundStatusRow
{
    public string Kind { get; set; } = "";               // 系统事件 / 触发器
    public string Key { get; set; } = "";
    public string Display { get; set; } = "";
    public string Title { get; set; } = "";
    public string Source { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public bool CharVariant { get; set; }
    public string Tag { get; set; } = "";
    public string Character { get; set; } = "";
    public bool Silent { get; set; }
    public bool Enabled { get; set; } = true;
    public bool Custom { get; set; }
    public string CurrentChar { get; set; } = "";
    public string WavPath { get; set; } = "";
    public string WavRel { get; set; } = "";
    public double Duration { get; set; }
    public string Why { get; set; } = "";
    public string Original { get; set; } = "";
    public string Current { get; set; } = "";
    public bool? Applied { get; set; }
    public bool WavExists { get; set; }
}

public sealed class ApplyResult
{
    public int Applied { get; set; }
    public int Total { get; set; }
    public string BaselineBackup { get; set; } = "";
    public List<string> Warnings { get; set; } = new();
    public bool Cancelled { get; set; }
    public PrepareResult? Prepare { get; set; }
}

public sealed class RestoreResult
{
    public int Restored { get; set; }
    public string Backup { get; set; } = "";
}

public sealed class ReportResult
{
    public string MarkdownPath { get; set; } = "";
    public string CsvPath { get; set; } = "";
    public string HtmlPath { get; set; } = "";
    public int Rows { get; set; }
}

public sealed class AudioReadiness
{
    public bool IsReady { get; set; }
    public string AudioRoot { get; set; } = "";
    public int VoiceCount { get; set; }
    public int BgmCount { get; set; }
    public int SeCount { get; set; }
    public int PatchCount { get; set; }
    public int RequiredVoiceCount { get; set; }
    public int MissingRequiredCount { get; set; }
    public List<string> MissingRequired { get; set; } = new();
    public string Summary { get; set; } = "";
}

public sealed class DirectoryInspection
{
    public bool Exists { get; set; }
    public string Path { get; set; } = "";
    public int AudioFileCount { get; set; }
    public long TotalBytes { get; set; }
}

public sealed class AppStatus
{
    public string Mode { get; set; } = "fixed";
    public string? Character { get; set; }
    public int AppliedEvents { get; set; }
    public int TotalEvents { get; set; }
    public bool DaemonRunning { get; set; }
    public string AutostartText { get; set; } = "";
    public bool HasBaselineBackup { get; set; }
    public string StatusLine { get; set; } = "";
}

public sealed class DaemonStatus
{
    public bool Running { get; set; }
    public int? Pid { get; set; }
    public string AutostartText { get; set; } = "";
    public bool TaskInstalled { get; set; }
    public bool TaskEnabled { get; set; }
    public string? Mode { get; set; }
    public string? Character { get; set; }
    public string? PipelineMessage { get; set; }
}
