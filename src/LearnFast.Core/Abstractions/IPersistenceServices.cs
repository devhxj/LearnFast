using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;

namespace LearnFast.Core.Abstractions;

/// <summary>单题五态判分结果（纯逻辑，永不抛异常）。</summary>
public sealed record GradingResult(
    string Outcome,
    double Score,
    string? DiagnosticCode = null,
    string? Feedback = null);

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
public sealed record CourseValidationIssue(string Path, string Code, string Message);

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
        int dailyNewLimit = 20);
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
    CourseValidationResult ValidateTopic(
        CourseManifestPayload manifest,
        TopicFilePayload topic,
        IReadOnlySet<string> allowedEvidenceCitationIds,
        IReadOnlySet<string>? existingExerciseFingerprints = null);
}

/// <summary>课程包持久化仓储契约（原子写、防高版本覆盖、保留未知键）。</summary>
public interface ICourseRepository
{
    Task<CourseManifestPayload?> LoadManifestAsync(string courseId, CancellationToken cancellationToken = default);
    Task SaveManifestAsync(CourseManifestPayload manifest, string? expectedBaselineHash = null, CancellationToken cancellationToken = default);
    Task<TopicFilePayload?> LoadTopicAsync(string courseId, string topicId, CancellationToken cancellationToken = default);
    Task SaveTopicAsync(string courseId, TopicFilePayload topic, string? expectedBaselineHash = null, CancellationToken cancellationToken = default);
    Task<SourceManifestPayload?> LoadSourceAsync(string courseId, string sourceId, CancellationToken cancellationToken = default);
    Task SaveSourceAsync(string courseId, SourceManifestPayload source, CancellationToken cancellationToken = default);
    Task<ProgressPayload> LoadProgressAsync(string courseId, CancellationToken cancellationToken = default);
    Task SaveProgressAsync(string courseId, ProgressPayload progress, CancellationToken cancellationToken = default);
    Task<ReviewsSnapshotPayload> LoadReviewsAsync(string courseId, CancellationToken cancellationToken = default);
    Task SaveReviewsAsync(string courseId, ReviewsSnapshotPayload reviews, ReviewLogEntryPayload? appendLog = null, CancellationToken cancellationToken = default);
    Task<ExamInstancePayload?> LoadExamAsync(string courseId, string examId, CancellationToken cancellationToken = default);
    Task SaveExamAsync(string courseId, ExamInstancePayload exam, CancellationToken cancellationToken = default);
    string GetCourseDirectory(string courseId);
}
