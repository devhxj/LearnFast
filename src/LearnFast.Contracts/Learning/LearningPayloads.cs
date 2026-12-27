using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.Learning;

/// <summary>单门课学习进度与掌握度快照（<c>progress.json</c>）。</summary>
public sealed record ProgressPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public Dictionary<string, ConceptStatePayload> ConceptStates { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, TopicMasteryPayload> TopicMastery { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, MistakeEntryPayload> MistakeBook { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> DailyStudySeconds { get; init; } = new(StringComparer.Ordinal);
    public string? LastTopicId { get; init; }
    public string? LastLessonId { get; init; }
    public int LastStepIndex { get; init; }
    public int TotalAttempts { get; init; }
    public int CorrectAttempts { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>分步引导学习下单个概念的掌握进度。</summary>
public sealed record ConceptStatePayload
{
    public int ConsecutiveFirstTryCorrect { get; init; }
    public bool PassedUnchecked { get; init; }
    public bool NeedsReteach { get; init; }
    public IReadOnlyList<string> UsedExerciseIds { get; init; } = [];
}

/// <summary>带遗忘衰减的 Beta 掌握度参数。</summary>
public sealed record TopicMasteryPayload
{
    public double Alpha { get; init; } = 1.0;
    public double Beta { get; init; } = 1.0;
    public DateTimeOffset? LastDecayUtc { get; init; }
    public int FlashcardEvidenceCount { get; init; }
}

/// <summary>错题重现状态（固定阶段 1、3、7、16、35 天）。</summary>
public sealed record MistakeEntryPayload
{
    public required string ExerciseId { get; init; }
    public required string TopicId { get; init; }
    public int StageIndex { get; init; }
    public int WrongCount { get; init; }
    public DateTimeOffset NextDueUtc { get; init; }
}

/// <summary>单门课 FSRS-6 卡片调度快照（<c>reviews.json</c>）。</summary>
public sealed record ReviewsSnapshotPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public Dictionary<string, FsrsCardStatePayload> Cards { get; init; } = new(StringComparer.Ordinal);
    public int NewCardsStudiedToday { get; init; }
    public string? LastNewCardLocalDate { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>FSRS-6 单张卡片记忆状态。</summary>
public sealed record FsrsCardStatePayload
{
    public required string CardId { get; init; }
    public string State { get; init; } = "new";
    public int Step { get; init; }
    public double Stability { get; init; }
    public double Difficulty { get; init; }
    public DateTimeOffset DueUtc { get; init; }
    public DateTimeOffset? LastReviewUtc { get; init; }
    public int Reps { get; init; }
    public int Lapses { get; init; }
}

/// <summary>只追加的 FSRS 复习日志条目（<c>reviews.jsonl</c>）。</summary>
public sealed record ReviewLogEntryPayload
{
    public required string EntryId { get; init; }
    public required string CardId { get; init; }
    public int Rating { get; init; }
    public DateTimeOffset ReviewedAtUtc { get; init; }
    public required FsrsCardStatePayload Before { get; init; }
    public required FsrsCardStatePayload After { get; init; }
    public bool IsUndo { get; init; }
}

/// <summary>模拟考实例与草稿（<c>exams/&lt;examId&gt;.json</c>）。</summary>
public sealed record ExamInstancePayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string ExamId { get; init; }
    public required string CourseId { get; init; }
    public int Seed { get; init; }
    public string Status { get; init; } = "in_progress";
    public int RemainingSeconds { get; init; }
    public IReadOnlyList<string> QuestionIds { get; init; } = [];
    public Dictionary<string, int> QuestionPoints { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, ExamResultPayload> Results { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> DraftAnswers { get; init; } = new(StringComparer.Ordinal);
    public IReadOnlyList<string> FlaggedQuestionIds { get; init; } = [];
    public double? TotalScore { get; init; }
    public Dictionary<string, double>? TopicScores { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>交卷时冻结每一题的结论与实得分，后续改课不重算历史成绩。</summary>
public sealed record ExamResultPayload(string TopicId, string Outcome, double Earned);

/// <summary>跨课程今日学习清单输出。</summary>
public sealed record DailyPlanPayload(
    string LocalDate,
    int BudgetMinutes,
    int PlannedMinutes,
    IReadOnlyList<DailyPlanItemPayload> Items);

/// <summary>今日清单中的单个行动项。</summary>
public sealed record DailyPlanItemPayload(
    string CourseId,
    string Kind,
    string TargetId,
    string Title,
    int EstimatedMinutes,
    double PriorityScore,
    string Reason);

/// <summary>错题本单条展示项（二期 M2.3，按 1/3/7/16/35 天阶段重现）。</summary>
public sealed record MistakeBookViewItemPayload(
    string ExerciseId,
    string TopicId,
    int StageIndex,
    int IntervalDays,
    int WrongCount,
    DateTimeOffset NextDueUtc,
    bool IsDue,
    string PromptPreview);

/// <summary>单日学习热力图格（二期 M2.3）。</summary>
public sealed record StudyHeatmapDayPayload(string LocalDate, int StudySeconds, int IntensityLevel);

/// <summary>主题掌握度统计行。</summary>
public sealed record TopicMasteryStatPayload(string TopicId, string Title, double MeanMastery, string Level);

/// <summary>课程或全局学习统计快照（二期 M2.3）。</summary>
public sealed record LearningStatsPayload(
    int TotalStudySeconds,
    int CurrentStreakDays,
    double AccuracyRatio,
    int TotalMistakes,
    int DueMistakes,
    IReadOnlyList<TopicMasteryStatPayload> TopicStats,
    IReadOnlyList<StudyHeatmapDayPayload> HeatmapDays);

/// <summary>开放题评分结果（默认单评分者，可选多评分取中位数并交裁判处理分歧，支持用户自评）。</summary>
public sealed record OpenEndedGradePayload(
    double NormalizedScore,
    bool UsedMultiGrader,
    bool UsedJudgeTieBreak,
    bool SelfGraded,
    IReadOnlyList<double> GraderScores,
    string Feedback);
