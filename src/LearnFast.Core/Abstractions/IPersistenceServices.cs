using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Core.Validation;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;

namespace LearnFast.Core.Abstractions;

/// <summary>判分器产生的系统消息和格式参数。仅用于当前会话，参数按数值、单位或原文传递，不拼接界面文案。</summary>
public sealed record GradingMessage(string Code, params object[] Arguments);

/// <summary>单题五态判分结果（纯逻辑，永不抛异常）。</summary>
/// <remarks>DiagnosticCode 用于诊断归类。Message 指示界面如何本地化，留空表示 Feedback 是课程原文，不能翻译或当成格式串。</remarks>
public sealed record GradingResult(
    string Outcome,
    double Score,
    string? DiagnosticCode = null,
    string? Feedback = null)
{
    public GradingMessage? Message { get; init; } = new(DiagnosticCode ?? Outcome);
}

/// <summary>主题掌握度汇总与 80% 可信区间。</summary>
public sealed record MasterySummary(
    double Mean,
    double Lower80,
    double Upper80,
    string Level);

/// <summary>预期考试总分及 80% 可信区间。</summary>
public sealed record PredictedScoreSummary(
    double ExpectedRatio,
    double Lower80Ratio,
    double Upper80Ratio,
    double AttemptedWeightRatio,
    IReadOnlyList<string> WeakestTopicIds);

/// <summary>单次课程校验问题，包含字段路径与原因码。</summary>
public sealed record CourseValidationIssue(string Path, string Code, string Message)
{
    /// <summary>能够单独重交的草稿。装配时按此归属失效，不能从本地化文案或 JSON 路径推测。</summary>
    public DraftPart? Part { get; init; }
}

/// <summary>课程校验结果。</summary>
public sealed record CourseValidationResult(bool IsValid, IReadOnlyList<CourseValidationIssue> Issues);

/// <summary>本地判分引擎契约（Core 纯逻辑）。</summary>
public interface IGradingEngine
{
    GradingResult Grade(ExercisePayload exercise, string? studentResponse, bool usedHint = false);
    GradingResult SelfCheckAnswerKey(ExercisePayload exercise);
}

/// <summary>FSRS-6 调度器契约（显式传入时钟以保证确定性与可测性）。</summary>
public interface IFsrsScheduler
{
    double Retrievability(FsrsCardStatePayload card, DateTimeOffset utcNow);
    (FsrsCardStatePayload Next, ReviewLogEntryPayload Log) Review(
        FsrsCardStatePayload card,
        int rating,
        DateTimeOffset utcNow,
        string entryId);
    IReadOnlyList<FsrsCardStatePayload> BuildDailyQueue(
        ReviewsSnapshotPayload snapshot,
        DateTimeOffset utcNow,
        string localDate,
        int? dailyNewLimit = null);
}

/// <summary>带遗忘 Beta 掌握度计算器契约。</summary>
public interface IMasteryCalculator
{
    TopicMasteryPayload RecordAttempt(
        TopicMasteryPayload current,
        double score,
        int difficulty,
        bool usedHint,
        string contextKind,
        DateTimeOffset utcNow);

    MasterySummary Summarize(TopicMasteryPayload state, DateTimeOffset utcNow);

    PredictedScoreSummary PredictCourseScore(
        IReadOnlyList<TopicSummaryPayload> topics,
        IReadOnlyDictionary<string, TopicMasteryPayload> masteryByTopic,
        DateTimeOffset utcNow);
}

/// <summary>今日学习计划输入课程快照。</summary>
public sealed record CoursePlanInput(
    CourseManifestPayload Manifest,
    ProgressPayload Progress,
    ReviewsSnapshotPayload Reviews);

/// <summary>跨课程今日学习计划调度契约。</summary>
public interface IDailyPlanService
{
    DailyPlanPayload BuildPlan(
        IReadOnlyList<CoursePlanInput> courses,
        DateTimeOffset utcNow,
        string localDate,
        int budgetMinutes = 45);
}

/// <summary>课程包校验器契约。</summary>
public interface ICourseValidator
{
    /// <summary>规划模型与人工审批共用同一份引用、先修图与规模校验。用户可在批准时精简主题。</summary>
    CourseValidationResult ValidateOutline(CookOutlinePayload outline, IReadOnlySet<string> allowedEvidenceCitationIds,
        CourseScaleProfile? scale = null, bool editedByUser = false, IReadOnlySet<string>? examPaperIds = null);

    /// <summary>只检查当前提交单元的配额和内容，不要求其他并行写作单元已完成。</summary>
    CourseValidationResult ValidateDraft(CourseManifestPayload manifest, TopicFilePayload draft,
        IReadOnlySet<string> allowedEvidenceCitationIds, DraftPart part, CourseScaleProfile? scale);

    CourseValidationResult ValidateTopic(
        CourseManifestPayload manifest,
        TopicFilePayload topic,
        IReadOnlySet<string> allowedEvidenceCitationIds,
        IReadOnlySet<string>? existingExerciseFingerprints = null);
}

/// <summary>课程包持久化仓储契约（原子写、防高版本覆盖、保留未知键）。</summary>
public interface ICourseRepository
{
    /// <summary>本地仍有可续写该课程的运行时，不能覆盖或撤销已生成的主题。</summary>
    Task<bool> HasPendingWritingAsync(string courseId, CancellationToken cancellationToken = default);
    Task<CourseManifestPayload?> LoadManifestAsync(string courseId, CancellationToken cancellationToken = default);
    Task SaveManifestAsync(CourseManifestPayload manifest, string? expectedBaselineHash = null, CancellationToken cancellationToken = default);
    Task<TopicFilePayload?> LoadTopicAsync(string courseId, string topicId, CancellationToken cancellationToken = default);
    Task SaveTopicAsync(string courseId, TopicFilePayload topic, string? expectedBaselineHash = null, CancellationToken cancellationToken = default);
    Task<SourceManifestPayload?> LoadSourceAsync(string courseId, string sourceId, CancellationToken cancellationToken = default);
    /// <summary>枚举课程内实际存在的资料编号，包含未被成课内容引用的已导入资料。</summary>
    IEnumerable<string> ListSourceIds(string courseId);
    Task SaveSourceAsync(string courseId, SourceManifestPayload source, CancellationToken cancellationToken = default);
    /// <summary>检查已确认资料绑定的原件和伴随文件。生成接管前须重新核对，不能沿用浏览时的缓存。</summary>
    Task VerifyOriginalAsync(string courseId, SourceManifestPayload source, CancellationToken cancellationToken);
    Task<ProgressPayload> LoadProgressAsync(string courseId, CancellationToken cancellationToken = default);
    /// <summary>校验打开时的基线后保存，返回新基线。首次写入要求目标尚不存在。</summary>
    Task<string> SaveProgressAsync(string courseId, ProgressPayload progress, CancellationToken cancellationToken = default);
    Task<ReviewsSnapshotPayload> LoadReviewsAsync(string courseId, CancellationToken cancellationToken = default);
    Task SaveReviewsAsync(string courseId, ReviewsSnapshotPayload reviews, ReviewLogEntryPayload? appendLog = null, CancellationToken cancellationToken = default);
    /// <summary>枚举课程内的独立试卷编号。历史单卷 current 与新版使用同一读取协议。</summary>
    IEnumerable<string> ListExamIds(string courseId);
    Task<ExamInstancePayload?> LoadExamAsync(string courseId, string examId, CancellationToken cancellationToken = default);
    /// <summary>按同一会话上一份成功写入的基线保存，返回新基线。新场次必须使用独立编号。</summary>
    Task<string> SaveExamAsync(string courseId, ExamInstancePayload exam, CancellationToken cancellationToken = default);
    /// <summary>课程库根目录。任何用户导出都不能覆盖其内部文件。</summary>
    string CoursesDirectory { get; }
    string GetCourseDirectory(string courseId);
}
