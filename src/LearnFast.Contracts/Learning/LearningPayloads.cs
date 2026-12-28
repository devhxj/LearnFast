using System.Text.Json;
using System.Text.Json.Serialization;
using LearnFast.Contracts.Course;

namespace LearnFast.Contracts.Learning;

/// <summary>单门课学习进度与掌握度快照（<c>progress.json</c>）。</summary>
public sealed record ProgressPayload
{
    /// <summary>打开进度时的文件摘要。会话按写入完成顺序前移，禁止旧窗口写回更早的进度。</summary>
    [JsonIgnore]
    public string? BaselineHash { get; init; }

    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public Dictionary<string, ConceptStatePayload> ConceptStates { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, TopicMasteryPayload> TopicMastery { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, MistakeEntryPayload> MistakeBook { get; init; } = new(StringComparer.Ordinal);
    /// <summary>按主题保留最近的有效首答，供重启后的自适应选题使用。格式错误和自由浏览不写入。</summary>
    public Dictionary<string, PracticeHistoryPayload> PracticeHistory { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, int> DailyStudySeconds { get; init; } = new(StringComparer.Ordinal);
    public string? LastTopicId { get; init; }
    public string? LastLessonId { get; init; }
    public int LastStepIndex { get; init; }
    /// <summary>已计入学习进度的试卷编号。与掌握度和错题同一次落盘，供中途退出后按场次补记。</summary>
    public IReadOnlyList<string>? RecordedExamIds { get; init; }
    public int TotalAttempts { get; init; }
    public int CorrectAttempts { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>最近题号按最早到最新排列，只保留小窗口，不存用户答案。</summary>
public sealed record PracticeHistoryPayload(IReadOnlyList<string> ExerciseIds, bool LastCorrect, int LastDifficulty);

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
    /// <summary>允许重练课堂问答、模板变体或已移出题库的旧版考题，不依赖显示文字反查题目。</summary>
    public ExercisePayload? Question { get; init; }
}

/// <summary>单门课 FSRS-6 卡片调度快照（<c>reviews.json</c>）。</summary>
public sealed record ReviewsSnapshotPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public Dictionary<string, FsrsCardStatePayload> Cards { get; init; } = new(StringComparer.Ordinal);
    public int NewCardsStudiedToday { get; init; }
    public string? LastNewCardLocalDate { get; init; }
    /// <summary>本课自动队列的每日新卡上限。零表示只复习，缺省沿用调度器默认值。</summary>
    public int? DailyNewCardLimit { get; init; }
    /// <summary>用本课日志拟合的 FSRS-6 w[20]。只随学习记录迁移，恢复默认值时清除。</summary>
    public double? PersonalDecay { get; init; }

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
    /// <summary>打开本卷时的文件摘要。仅用于本次编辑的乐观并发控制，不写入课包，也不接受外部 JSON 提供的值。</summary>
    [JsonIgnore]
    public string? BaselineHash { get; init; }

    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string ExamId { get; init; }
    public required string CourseId { get; init; }
    public int Seed { get; init; }
    public string Status { get; init; } = LearnFastDomainConstants.ExamStatuses.InProgress;
    /// <summary>开考和交卷时间均按绝对时间保存。旧版单卷缺省时保留未知时间，不从文件修改时间推断。</summary>
    public DateTimeOffset? StartedAtUtc { get; init; }
    public DateTimeOffset? SubmittedAtUtc { get; init; }
    /// <summary>仅由本机正式交卷流程设置。旧卷、单独导入的报告及放弃的试卷均不触发学习记录重放。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IncludeInProgress { get; init; }
    public int RemainingSeconds { get; init; }
    public IReadOnlyList<string> QuestionIds { get; init; } = [];
    /// <summary>开考时冻结本卷的题面与评分依据。旧草稿未写入快照，沿用当前题库。</summary>
    public Dictionary<string, ExercisePayload>? QuestionSnapshot { get; init; }
    /// <summary>当前题目的稳定标识。旧草稿没有该字段，恢复到第一题。</summary>
    public string? CurrentQuestionId { get; init; }
    public Dictionary<string, int> QuestionPoints { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, ExamResultPayload> Results { get; init; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> DraftAnswers { get; init; } = new(StringComparer.Ordinal);
    /// <summary>交卷冻结作答后，按题号和细则编号保留尚未确认的自评原文。半个小数也能继续编辑。</summary>
    public Dictionary<string, Dictionary<string, string>>? RubricDrafts { get; init; }
    public IReadOnlyList<string> FlaggedQuestionIds { get; init; } = [];
    public double? TotalScore { get; init; }
    public Dictionary<string, double>? TopicScores { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>交卷时冻结每一题的结论与实得分，后续改课不重算历史成绩。</summary>
public sealed record ExamResultPayload(string TopicId, string Outcome, double Earned)
{
    /// <summary>开放题的评分方式、分项和意见。旧卷只保存最终题分。</summary>
    public OpenEndedGradePayload? Assessment { get; init; }
}

/// <summary>跨课程今日学习清单输出。</summary>
public sealed record DailyPlanPayload(
    string LocalDate,
    int BudgetMinutes,
    int PlannedMinutes,
    IReadOnlyList<DailyPlanItemPayload> Items)
{
    /// <summary>跨课程的实际学习记录。计划时长只表示已安排的任务，不代表完成度。</summary>
    public LibraryStudySummary Study { get; init; } = new(0, 0, null);
    /// <summary>所有仍在倒计时的考试。即使课程没有分到今日预算，也会列在这里。</summary>
    public IReadOnlyList<ExamCountdownPayload> Exams { get; init; } = [];
}

/// <summary>当日课内学习秒数、连续学习天数及累计正确率。尚无正式作答时正确率为空。</summary>
public sealed record LibraryStudySummary(long SecondsToday, int CurrentStreakDays, double? AccuracyRatio);

/// <summary>按本地日历计算考试剩余天数，0 表示今天。</summary>
public sealed record ExamCountdownPayload(string CourseId, string Title, string LocalDate, int DaysLeft);

/// <summary>今日清单中的单个行动项。</summary>
public sealed record DailyPlanItemPayload(
    string CourseId,
    string Kind,
    string TargetId,
    string Title,
    int EstimatedMinutes,
    double PriorityScore,
    string Reason)
{
    /// <summary>复习和重练条数。展示文案由界面依据 Kind 和数据本地化。</summary>
    public int? Count { get; init; }
}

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
    string Feedback)
{
    /// <summary>细则的原始满分，独立于试卷分值。旧记录无此值时只能显示归一化得分。</summary>
    public double? MaxPoints { get; init; }
    /// <summary>按题目细则顺序排列的最终分项。旧评分协议只提供总分，不能反推分项。</summary>
    public IReadOnlyList<CriterionGradePayload>? Criteria { get; init; }
    /// <summary>分歧裁判的原始点评。界面按当前语言添加角色名。</summary>
    public string? JudgeFeedback { get; init; }
}

/// <summary>细则编号关联开考时的题目快照。模型按原始分值给分并说明理由，自评可省略理由。</summary>
public sealed record CriterionGradePayload(string Id, double Points, string? Reason = null);
