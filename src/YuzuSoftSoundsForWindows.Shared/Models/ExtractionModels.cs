namespace YuzuSoftSoundsForWindows.Shared;

/// <summary>解包进度（由 IArchiveExtractorService 报告）。</summary>
public sealed class ExtractProgress
{
    /// <summary>当前阶段：validating / planning / extracting / completed / failed / cancelled。</summary>
    public string Stage { get; init; } = "";
    public string? Archive { get; init; }
    public int ArchiveIndex { get; init; }
    public int ArchiveCount { get; init; }
    public long Done { get; init; }
    public long Total { get; init; }
    public long ArchiveDone { get; init; }
    public long ArchiveTotal { get; init; }
    public string? CurrentFile { get; init; }
    /// <summary>整体进度 0..1；无法估算时为 null。</summary>
    public double? Percent { get; init; }
    public string Message { get; init; } = "";
    public bool IsLog { get; init; }
}

public sealed class ExtractArchiveResult
{
    public string Archive { get; init; } = "";
    public string SubDirectory { get; init; } = "";
    public int AudioEntries { get; init; }
    public int FilesWritten { get; init; }
    public long BytesWritten { get; init; }
    public int Errors { get; init; }
}

public sealed class ExtractResult
{
    public bool Success { get; init; }
    public bool Cancelled { get; init; }
    public string? Error { get; init; }
    public List<ExtractArchiveResult> Archives { get; init; } = new();
    public int TotalFiles { get; init; }
    public long TotalBytes { get; init; }
    public int TotalErrors { get; init; }
    public TimeSpan Duration { get; init; }
}

public sealed class ExtractValidationResult
{
    public bool IsValid { get; init; }
    public string GameDirectory { get; init; } = "";
    public List<string> Errors { get; init; } = new();
    public List<string> Warnings { get; init; } = new();
    public List<string> Archives { get; init; } = new();
}

/// <summary>错误提示的严重程度（界面用）。</summary>
public enum NoticeLevel
{
    Info,
    Success,
    Warning,
    Error,
}
