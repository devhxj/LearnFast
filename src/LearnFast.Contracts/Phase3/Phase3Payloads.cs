namespace LearnFast.Contracts.Phase3;

/// <summary>三期 M3.1 Moodle/Canvas 只读动作分类结果。</summary>
public sealed record LmsActionClassificationPayload(
    string Verdict,
    string Method,
    string Url,
    string ReasonCode,
    string Message);

/// <summary>三期 M3.1 同步得到的单个课件文件元数据。</summary>
public sealed record LmsCourseFileItemPayload(
    string FileId,
    string Title,
    string DownloadUrl,
    string MimeType,
    string ContentText);

/// <summary>三期 M3.1 学习平台只读同步结果（来源标记为 <c>external_untrusted</c>）。</summary>
public sealed record LmsSyncResultPayload(
    bool Succeeded,
    string Platform,
    string StatusCode,
    int SyncedSourceCount,
    int BlockedActionCount,
    IReadOnlyList<string> SyncedSourceIds,
    string Message);

/// <summary>三期 M3.1 日历事件。</summary>
public sealed record CalendarEventPayload(
    string Id,
    string CourseId,
    string Kind,
    string LocalDate,
    string Title,
    int Count = 1);

/// <summary>三期 M3.2 个人 FSRS-6 参数拟合报告。</summary>
public sealed record FsrsFitResultPayload(
    bool Succeeded,
    int SampleCount,
    int MinRequiredSamples,
    double LossBefore,
    double LossAfter,
    bool UsedDefaultWeights,
    IReadOnlyList<double> FittedWeights,
    string Message);

/// <summary>三期 M3.2 导出结果摘要。</summary>
public sealed record ExportResultPayload(
    string OutputPath,
    string Format,
    long ByteCount,
    int EntryCount);
