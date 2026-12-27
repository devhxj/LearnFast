using System.Collections.Concurrent;
using System.Globalization;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Watercolor;
using LearnFast.Core.Validation;
using StreamMark.Mermaid;

namespace LearnFast.App.State;

/// <summary>学习页三种走法。</summary>
public enum StudyWalkMode
{
    Guided,
    Free,
    Reading
}

/// <summary>
/// 内置水彩矢量对象库与函数图像 SVG 渲染辅助（走封闭原语与数学引擎采样，随暖纸/松墨自动换色）。
/// </summary>
public static class BuiltinWatercolorObjects
{
    private const int MaxCachedPlots = 64;
    private static readonly ConcurrentDictionary<string, string> UnitCircleCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> FunctionPlotCache = new(StringComparer.Ordinal);

    /// <summary>清空可重建的水彩 SVG 缓存（供低内存回调调用）。</summary>
    public static void ClearCaches()
    {
        UnitCircleCache.Clear();
        FunctionPlotCache.Clear();
    }

    public static WatercolorPalette ToCorePalette(string themeMode) =>
        string.Equals(themeMode, "pine_ink", StringComparison.OrdinalIgnoreCase)
            ? WatercolorPalette.PineInk
            : WatercolorPalette.WarmPaper;

    public static string RenderUnitCircleSvg(string themeMode)
    {
        var key = string.Equals(themeMode, "pine_ink", StringComparison.OrdinalIgnoreCase) ? "pine_ink" : "warm_paper";
        return UnitCircleCache.GetOrAdd(key, static mode =>
        {
            var spec = new DiagramSpec("单位圆与参考角",
            [
                new AxisPrimitive(ShowGrid: true, Step: 25) { PartId = "axes", Label = "坐标轴", StrokeToken = "muted_ink", StrokeWidth = 0.8 },
                new CirclePrimitive(0, 0, 30) { PartId = "unit_circle", Label = "单位圆", StrokeToken = "indigo", FillToken = "card", StrokeWidth = 1.6, Opacity = 0.9 },
                new ArrowPrimitive(0, 0, -26, -15) { PartId = "ray", Label = "终边", StrokeToken = "cinnabar", StrokeWidth = 1.8 },
                new LinePrimitive(-26, -15, -26, 0) { PartId = "sin_proj", Label = "正弦投影", StrokeToken = "moss", StrokeWidth = 1.4 }
            ]);
            return DiagramSerializer.RenderToSvg(spec, ToCorePalette(mode));
        });
    }

    public static string RenderFunctionPlotSvg(string expr, double xMin, double xMax, string themeMode)
    {
        var mode = string.Equals(themeMode, "pine_ink", StringComparison.OrdinalIgnoreCase) ? "pine_ink" : "warm_paper";
        var cacheKey = $"{mode}|{expr}|{xMin.ToString("G12", CultureInfo.InvariantCulture)}|{xMax.ToString("G12", CultureInfo.InvariantCulture)}";
        if (FunctionPlotCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var pts = MathExpressionEngine.SampleCurve(expr, "x", xMin, xMax, sampleCount: 41);
        var mapped = new List<(double X, double Y)>();
        var yMax = pts.Count > 0 ? Math.Max(1.0, pts.Max(p => Math.Abs(p.Y))) : 1.0;

        foreach (var (x, y) in pts)
        {
            var nx = Math.Clamp(-45.0 + (x - xMin) / Math.Max(1e-6, xMax - xMin) * 90.0, -48.0, 48.0);
            var ny = Math.Clamp(-y / yMax * 35.0, -48.0, 48.0);
            mapped.Add((nx, ny));
        }

        var prims = new List<DiagramPrimitive>
        {
            new AxisPrimitive(ShowGrid: true, Step: 25) { PartId = "plot_axes", Label = "函数坐标轴", StrokeToken = "muted_ink", StrokeWidth = 0.7 }
        };
        if (mapped.Count >= 2)
        {
            prims.Add(new PolylinePrimitive(mapped) { PartId = "plot_curve", Label = expr, StrokeToken = "indigo", StrokeWidth = 1.6 });
        }

        var svg = DiagramSerializer.RenderToSvg(new DiagramSpec($"函数图 {expr}", prims), ToCorePalette(mode));
        if (FunctionPlotCache.Count >= MaxCachedPlots)
        {
            FunctionPlotCache.Clear();
        }

        FunctionPlotCache[cacheKey] = svg;
        return svg;
    }

    public static (bool Ok, string Content) TryRenderMermaidOrFallback(string mermaidSource)
    {
        try
        {
            var svg = MermaidRenderer.RenderSvg(mermaidSource);
            return !string.IsNullOrWhiteSpace(svg) && svg.Contains("<svg", StringComparison.OrdinalIgnoreCase)
                ? (true, svg)
                : (false, mermaidSource);
        }
        catch
        {
            return (false, mermaidSource);
        }
    }
}

/// <summary>模型仅在用户选择单评或复评时收到作答。</summary>
public enum RubricMethod { Self, Single, Multiple }

/// <summary>单题五态答题卡状态机（FormatError 不扣尝试次数）。</summary>
public sealed class ExerciseCardState
{
    private readonly IGradingEngine _grading;

    public ExerciseCardState(ExercisePayload exercise, IGradingEngine grading)
    {
        Exercise = exercise;
        _grading = grading;
    }

    public ExercisePayload Exercise { get; }
    public string InputText { get; set; } = string.Empty;
    public Dictionary<string, string> RubricInputs { get; } = new(StringComparer.Ordinal);
    public bool AwaitingGrade { get; set; }
    public RubricMethod GradingMethod { get; set; }

    /// <summary>要求逐项给分，空白或超出量程的分值不能按零分提交。</summary>
    public Dictionary<string, double>? ReadSelfAssessment()
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var item in Exercise.RubricCriteria ?? [])
        {
            var raw = RubricInputs.GetValueOrDefault(item.Id);
            if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.CurrentCulture, out var points)
                || !double.IsFinite(points) || points < 0 || points > item.MaxPoints) return null;
            scores.Add(item.Id, points);
        }
        return scores.Count > 0 ? scores : null;
    }

    public GradingResult ApplyRubric(OpenEndedGradePayload grade)
    {
        LastResult = GradingEngine.FromRubric(grade);
        AttemptsUsed++;
        return LastResult;
    }

    public int AttemptsUsed { get; private set; }
    public int RevealedHintCount { get; private set; }
    public bool ShowSolution { get; private set; }
    public GradingResult? LastResult { get; private set; }

    public string GetLiveParsePreview()
    {
        if (string.IsNullOrWhiteSpace(InputText))
        {
            return string.Empty;
        }

        if (Exercise.Type == LearnFastDomainConstants.ExerciseTypes.Numeric)
        {
            return GradingEngine.TryParseNumericWithUnit(InputText, out var val, out var unit)
                ? $"已识别数值：{val:G6}{(unit is null ? "" : " " + unit)}"
                : "暂未识别为有效数值（支持小数、分数、百分数与科学计数）。";
        }

        if (Exercise.Type == LearnFastDomainConstants.ExerciseTypes.Expression)
        {
            return MathExpressionEngine.TryParse(InputText, out _, out var err)
                ? "表达式语法有效。"
                : $"语法提示：{err}";
        }

        return string.Empty;
    }

    public GradingResult Submit(string response)
    {
        InputText = response;
        var res = _grading.Grade(Exercise, response, usedHint: RevealedHintCount > 0);
        LastResult = res;
        // FormatError 属于格式未识别，绝不扣尝试次数。
        if (res.Outcome != LearnFastDomainConstants.GradingOutcomes.FormatError)
        {
            AttemptsUsed++;
        }

        return res;
    }

    public string? RevealNextHint()
    {
        if (RevealedHintCount >= Exercise.Hints.Count)
        {
            return null;
        }

        return Exercise.Hints[RevealedHintCount++];
    }

    public void RevealSolution() => ShowSolution = true;
}

/// <summary>学习页状态机：三种走法、「先猜一猜」阻塞、8 FPS 动画双模式与引用摘录侧栏。</summary>
public sealed class StudyPageState
{
    public StudyPageState(CourseManifestPayload manifest, TopicFilePayload topic, LessonPayload lesson, ProgressPayload? progress = null)
    {
        Manifest = manifest;
        Topic = topic;
        Lesson = lesson;
        if (progress is not null)
        {
            if (progress.LastTopicId == topic.TopicId && progress.LastLessonId == lesson.Id)
                CurrentStepIndex = Math.Clamp(progress.LastStepIndex, 0, Math.Max(0, lesson.Steps.Count - 1));
            ConceptState = progress.ConceptStates.GetValueOrDefault(lesson.Id) ?? new();
        }
    }

    public CourseManifestPayload Manifest { get; }
    public TopicFilePayload Topic { get; }
    public LessonPayload Lesson { get; }
    public StudyWalkMode Mode { get; set; } = StudyWalkMode.Guided;
    public int CurrentStepIndex { get; private set; }
    private readonly Dictionary<ContentBlockPayload, GradingResult> _answers = new(ReferenceEqualityComparer.Instance);
    public bool AskAnsweredInCurrentStep => CurrentBlocks.Where(b => LessonContent.TryCreateQuestion(b, out _)).All(_answers.ContainsKey);
    public string? ActiveCitationId { get; set; }
    public bool FilmStepPageMode { get; set; }
    public int FilmGlobalFrame { get; set; }
    public ConceptStatePayload ConceptState { get; private set; } = new();

    public IReadOnlyList<ContentBlockPayload> CurrentBlocks =>
        Lesson.Steps.Count > 0 ? Lesson.Steps[Math.Clamp(CurrentStepIndex, 0, Lesson.Steps.Count - 1)] : [];

    public bool CurrentStepHasBlockingAsk =>
        Mode == StudyWalkMode.Guided
        && !AskAnsweredInCurrentStep
        && CurrentBlocks.Any(b => b.Type == LearnFastDomainConstants.BlockTypes.Ask);

    public CitationPayload? ActiveCitation =>
        ActiveCitationId is not null && Manifest.Citations.TryGetValue(ActiveCitationId, out var c) ? c : null;

    public GradingResult? AnswerFor(ContentBlockPayload block) => _answers.GetValueOrDefault(block);

    public void AnswerAsk(ContentBlockPayload block, int index)
    {
        if (!CurrentBlocks.Any(b => ReferenceEquals(b, block)) || !LessonContent.TryCreateQuestion(block, out var question)) return;
        var result = new GradingEngine().Grade(question, index.ToString(CultureInfo.InvariantCulture));
        if (result.Outcome == LearnFastDomainConstants.GradingOutcomes.FormatError) return;
        var id = $"{Lesson.Id}:ask:{CurrentStepIndex}:{Array.FindIndex(CurrentBlocks.ToArray(), b => ReferenceEquals(b, block))}";
        if (!_answers.ContainsKey(block)) RecordConceptCheck(id, result.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct);
        _answers[block] = result;
    }

    public bool TryNextStep()
    {
        if (CurrentStepHasBlockingAsk)
        {
            return false;
        }

        if (CurrentStepIndex + 1 >= Lesson.Steps.Count)
        {
            return false;
        }

        CurrentStepIndex++;
        FilmGlobalFrame = 0;
        return true;
    }

    public bool TryPrevStep()
    {
        if (CurrentStepIndex <= 0)
        {
            return false;
        }

        CurrentStepIndex--;
        FilmGlobalFrame = 0;
        return true;
    }

    public void RecordConceptCheck(string exerciseId, bool firstTryIndependentCorrect) =>
        ConceptState = ConceptMasteryTracker.RecordCheck(ConceptState, exerciseId, firstTryIndependentCorrect);

    public int FilmLength(ContentBlockPayload block) =>
        WatercolorFilmClock.GetTotalFrames(Scenes(block), Manifest.Language);

    private static FilmSceneSpec[] Scenes(ContentBlockPayload block) => (block.Scenes ?? [])
        .Select(s => new FilmSceneSpec(s.Title, s.Focus, s.Caption, s.Action ?? LearnFastDomainConstants.FilmActions.Still, RotationDegrees: s.RotationDegrees))
        .ToArray();

    public FilmFrameState EvaluateFilmFrame(ContentBlockPayload filmBlock, bool reducedMotion = false)
    {
        var specs = Scenes(filmBlock);
        return specs.Length == 0
            ? new FilmFrameState(0, 0, 0, 1, 1, 1, 0, 1, 0, 0, 0)
            : WatercolorFilmClock.Evaluate(specs, FilmGlobalFrame, Manifest.Language, reducedMotion);
    }
}

/// <summary>FSRS-6 复习会话状态机（支持翻转、1–4 评分、Z 撤销与自由复习）。</summary>
public sealed class ReviewSessionState
{
    private readonly IFsrsScheduler _scheduler;
    private readonly List<FsrsCardStatePayload> _queue = [];
    private readonly Stack<ReviewLogEntryPayload> _undoStack = new();

    public ReviewSessionState(
        IReadOnlyDictionary<string, CardPayload> cardCatalog,
        ReviewsSnapshotPayload snapshot,
        IFsrsScheduler scheduler)
    {
        CardCatalog = cardCatalog;
        Snapshot = snapshot;
        _scheduler = scheduler;
    }

    public IReadOnlyDictionary<string, CardPayload> CardCatalog { get; }
    public ReviewsSnapshotPayload Snapshot { get; private set; }
    public bool ShowingBack { get; private set; }
    public int RemainingCount => _queue.Count;
    public FsrsCardStatePayload? CurrentState => _queue.Count > 0 ? _queue[0] : null;
    public CardPayload? CurrentCard => CurrentState is { } s && CardCatalog.TryGetValue(s.CardId, out var c) ? c : null;
    public bool CanUndo => _undoStack.Count > 0;

    public void LoadDailyQueue(DateTimeOffset utcNow, string localDate, int dailyNewLimit = 20)
    {
        _queue.Clear();
        _queue.AddRange(_scheduler.BuildDailyQueue(Snapshot, utcNow, localDate, dailyNewLimit));
        ShowingBack = false;
    }

    public void StartFreeReview(int maxCount)
    {
        _queue.Clear();
        _queue.AddRange(Snapshot.Cards.Values.OrderBy(c => c.CardId, StringComparer.Ordinal).Take(Math.Max(1, maxCount)));
        ShowingBack = false;
    }

    public void Flip() => ShowingBack = !ShowingBack;

    public ReviewLogEntryPayload? RateCurrent(int rating, DateTimeOffset utcNow)
    {
        if (_queue.Count == 0)
        {
            return null;
        }

        var current = _queue[0];
        var (next, log) = _scheduler.Review(current, rating, utcNow, $"rev-{Guid.NewGuid():N}");
        _undoStack.Push(log);

        var updatedCards = new Dictionary<string, FsrsCardStatePayload>(Snapshot.Cards, StringComparer.Ordinal)
        {
            [current.CardId] = next
        };
        Snapshot = Snapshot with { Cards = updatedCards };
        _queue.RemoveAt(0);
        ShowingBack = false;
        return log;
    }

    public ReviewLogEntryPayload? UndoLast(DateTimeOffset utcNow)
    {
        if (_undoStack.Count == 0)
        {
            return null;
        }

        var last = _undoStack.Pop();
        var (restored, undoLog) = Fsrs6Scheduler.Undo(last, utcNow, $"undo-{Guid.NewGuid():N}");
        var updatedCards = new Dictionary<string, FsrsCardStatePayload>(Snapshot.Cards, StringComparer.Ordinal)
        {
            [restored.CardId] = restored
        };
        Snapshot = Snapshot with { Cards = updatedCards };
        _queue.Insert(0, restored);
        ShowingBack = false;
        return undoLog;
    }
}

/// <summary>模拟考逐题报告项。</summary>
public sealed record ExamQuestionReport(string ExerciseId, string TopicId, string Outcome, double Score, double MaxScore);

/// <summary>模拟考总报告。</summary>
public sealed record ExamReportSummary(
    double TotalScore,
    double MaxScore,
    IReadOnlyDictionary<string, double> TopicScoreRatios,
    IReadOnlyList<ExamQuestionReport> Items);

/// <summary>模拟考会话状态机：组卷排除 disputed、实时草稿与续考、交卷报告与练薄弱点。</summary>
public sealed class ExamSessionState
{
    public ExamInstancePayload Instance { get; private set; }
    public IReadOnlyDictionary<string, ExercisePayload> Exercises { get; }
    public ExamReportSummary? Report { get; private set; }

    public ExamSessionState(ExamInstancePayload instance, IReadOnlyDictionary<string, ExercisePayload> exercises)
    {
        Instance = instance;
        Exercises = exercises;
    }

    public static ExamSessionState CreateFromTemplate(
        string examId,
        string courseId,
        ExamTemplatePayload template,
        IReadOnlyList<ExercisePayload> pool,
        int seed = 42)
    {
        // 严禁把 disputed（有分歧未裁决）题目放入模拟考。
        var eligible = pool.Where(e => e.Review.Status != "disputed").ToList();
        var rng = new Random(seed);
        var chosenIds = new List<string>();
        var points = new Dictionary<string, int>(StringComparer.Ordinal);
        var dict = new Dictionary<string, ExercisePayload>(StringComparer.Ordinal);

        foreach (var section in template.Sections)
        {
            var picked = eligible
                .Where(e => section.TopicIds.Contains(e.TopicId, StringComparer.Ordinal) && !dict.ContainsKey(e.Id))
                .OrderBy(_ => rng.Next())
                .Take(section.QuestionCount)
                .ToList();
            foreach (var ex in picked)
            {
                dict[ex.Id] = ex;
                chosenIds.Add(ex.Id);
                points[ex.Id] = Math.Max(1, section.PointsPerQuestion);
            }
        }

        var instance = new ExamInstancePayload
        {
            ExamId = examId,
            CourseId = courseId,
            Seed = seed,
            Status = "in_progress",
            RemainingSeconds = Math.Max(60, template.DurationMinutes * 60),
            QuestionPoints = points,
            QuestionIds = chosenIds
        };

        return new ExamSessionState(instance, dict);
    }

    public void SetDraftAnswer(string exerciseId, string answer)
    {
        if (Instance.Status != "in_progress") return;
        var drafts = new Dictionary<string, string>(Instance.DraftAnswers, StringComparer.Ordinal)
        {
            [exerciseId] = answer
        };
        Instance = Instance with { DraftAnswers = drafts };
    }

    public void TickSeconds(int elapsedSeconds) =>
        Instance = Instance with { RemainingSeconds = Math.Max(0, Instance.RemainingSeconds - Math.Max(0, elapsedSeconds)) };

    public void ToggleMark(string exerciseId)
    {
        var marked = Instance.FlaggedQuestionIds.ToList();
        if (!marked.Remove(exerciseId))
        {
            marked.Add(exerciseId);
        }

        Instance = Instance with { FlaggedQuestionIds = marked };
    }

    /// <summary>交卷先冻结作答。未完成评分的开放题在重开后继续自评，不按错题写入进度。</summary>
    public IReadOnlyList<string> PendingRubrics => Instance.QuestionIds.Where(id =>
        !Instance.Results.ContainsKey(id) && Exercises.TryGetValue(id, out var item)
        && item.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded
        && !string.IsNullOrWhiteSpace(Instance.DraftAnswers.GetValueOrDefault(id))).ToList();

    public Dictionary<string, ExerciseCardState> AssessmentCards { get; } = new(StringComparer.Ordinal);

    public bool BeginAssessment()
    {
        if (PendingRubrics.Count == 0) return false;
        Instance = Instance with { Status = "grading" };
        return true;
    }

    public void ScoreRubric(string id, OpenEndedGradePayload assessment)
    {
        if (Instance.Status != "grading" || !PendingRubrics.Contains(id)) throw new InvalidOperationException(id);
        var grade = GradingEngine.FromRubric(assessment);
        var max = Math.Max(1, Instance.QuestionPoints.GetValueOrDefault(id, 1));
        Instance = Instance with { Results = new(Instance.Results, StringComparer.Ordinal)
            { [id] = new(Exercises[id].TopicId, grade.Outcome, grade.Score * max) } };
    }

    public ExamReportSummary Submit(IGradingEngine grading)
    {
        if (PendingRubrics.Count > 0) throw new InvalidOperationException(nameof(PendingRubrics));
        var items = new List<ExamQuestionReport>(Instance.QuestionIds.Count);
        var topicEarned = new Dictionary<string, double>(StringComparer.Ordinal);
        var topicPossible = new Dictionary<string, double>(StringComparer.Ordinal);

        foreach (var id in Instance.QuestionIds)
        {
            var max = Math.Max(1, Instance.QuestionPoints.GetValueOrDefault(id, 1));
            if (!Instance.Results.TryGetValue(id, out var result))
            {
                if (!Exercises.TryGetValue(id, out var ex)) continue;
                var grade = grading.Grade(ex, Instance.DraftAnswers.GetValueOrDefault(id, ""));
                result = new ExamResultPayload(ex.TopicId, grade.Outcome, grade.Score * max);
            }
            var topic = result.TopicId;
            items.Add(new ExamQuestionReport(id, topic, result.Outcome, result.Earned, max));
            topicEarned[topic] = topicEarned.GetValueOrDefault(topic) + result.Earned;
            topicPossible[topic] = topicPossible.GetValueOrDefault(topic) + max;
        }

        var ratios = topicPossible.ToDictionary(
            kv => kv.Key,
            kv => kv.Value > 0 ? topicEarned[kv.Key] / kv.Value : 0.0,
            StringComparer.Ordinal);

        var totalEarned = items.Sum(i => i.Score);
        var totalMax = items.Sum(i => i.MaxScore);
        Instance = Instance with { Status = "submitted", TotalScore = totalEarned, TopicScores = ratios,
            Results = items.ToDictionary(i => i.ExerciseId, i => new ExamResultPayload(i.TopicId, i.Outcome, i.Score)) };
        Report = new ExamReportSummary(totalEarned, totalMax, ratios, items);
        return Report;
    }

    public IReadOnlyList<ExercisePayload> GetWeakestTopicExercises(int maxCount = 5)
    {
        if (Report is null)
        {
            return [];
        }

        var weakTopicIds = Report.TopicScoreRatios
            .OrderBy(kv => kv.Value)
            .Select(kv => kv.Key)
            .Take(2)
            .ToHashSet(StringComparer.Ordinal);

        return Exercises.Values
            .Where(e => weakTopicIds.Contains(e.TopicId))
            .Take(maxCount)
            .ToList();
    }

    public IReadOnlyList<ExercisePayload> GetWrongExercises()
    {
        if (Report is null)
        {
            return [];
        }

        var wrongIds = Report.Items
            .Where(i => i.Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
            .Select(i => i.ExerciseId)
            .ToHashSet(StringComparer.Ordinal);

        return Exercises.Values.Where(e => wrongIds.Contains(e.Id)).ToList();
    }
}
