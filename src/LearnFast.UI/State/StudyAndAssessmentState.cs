using System.Collections.Concurrent;
using System.Globalization;
using LearnFast.App.UI.Localization;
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

    public static DiagramSpec UnitCircle => LessonContent.UnitCircle;

    public static string RenderUnitCircleSvg(string themeMode)
    {
        var key = string.Equals(themeMode, "pine_ink", StringComparison.OrdinalIgnoreCase) ? "pine_ink" : "warm_paper";
        return UnitCircleCache.GetOrAdd(key, static mode => DiagramSerializer.RenderToSvg(UnitCircle, ToCorePalette(mode)));
    }

    public static string RenderFunctionPlotSvg(string expr, double xMin, double xMax, string themeMode)
    {
        var mode = string.Equals(themeMode, "pine_ink", StringComparison.OrdinalIgnoreCase) ? "pine_ink" : "warm_paper";
        var cacheKey = $"{mode}|{expr}|{xMin.ToString("G12", CultureInfo.InvariantCulture)}|{xMax.ToString("G12", CultureInfo.InvariantCulture)}";
        if (FunctionPlotCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        var spec = FunctionPlot.Create(new() { Type = LearnFastDomainConstants.BlockTypes.FunctionPlot,
            Expression = expr, XMin = xMin, XMax = xMax })?.Draw();
        if (spec is null) return string.Empty;
        var svg = DiagramSerializer.RenderToSvg(spec, ToCorePalette(mode));
        if (FunctionPlotCache.Count >= MaxCachedPlots)
        {
            FunctionPlotCache.Clear();
        }

        FunctionPlotCache[cacheKey] = svg;
        return svg;
    }

    public static (bool Ok, string Content) TryRenderMermaidOrFallback(string mermaidSource, bool dark = false)
    {
        try
        {
            if (!LessonContent.ValidMermaid(mermaidSource) || MermaidRenderer.DetectDiagramType(mermaidSource) == MermaidDiagramType.Unknown)
                return (false, mermaidSource);
            var svg = MermaidRenderer.RenderSvg(mermaidSource, new MermaidRenderOptions { IsDark = dark });
            return SvgProfileValidator.ValidateRenderedChart(svg).IsValid && AwAUI.Svg.SvgDocument.TryParse(svg, out _, out _)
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
    public long EditorRevision { get; private set; }
    public string InputText
    {
        get;
        set
        {
            if (value == field) return;
            field = value;
            EditorRevision++;
            // 改写答案使上一条反馈失效，但不会抹除已用次数或已查看的提示。
            LastResult = null;
            Assessment = null;
            RubricInputs.Clear();
        }
    } = string.Empty;
    public Dictionary<string, string> RubricInputs { get; } = new(StringComparer.Ordinal);
    public bool AwaitingGrade { get; set; }
    public RubricMethod GradingMethod { get; set; }

    public void UpdateRubricInput(string criterionId, string value)
    {
        if (RubricInputs.GetValueOrDefault(criterionId) == value) return;
        if (Exercise.RubricCriteria?.Any(c => c.Id == criterionId) != true) return;
        if (string.IsNullOrEmpty(value)) RubricInputs.Remove(criterionId);
        else RubricInputs[criterionId] = value;
        EditorRevision++;
        Assessment = null;
        LastResult = null;
    }

    /// <summary>要求逐项给分，空白或超出量程的分值不能按零分提交。</summary>
    public Dictionary<string, double>? ReadSelfAssessment()
    {
        if (!RubricScoring.HasValidCriteria(Exercise)) return null;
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

    public OpenEndedGradePayload? Assessment { get; private set; }

    public GradingResult ApplyRubric(OpenEndedGradePayload grade)
    {
        if (!RubricScoring.IsValid(grade, Exercise)) throw new InvalidDataException("invalid_rubric_score");
        LastResult = GradingEngine.FromRubric(grade);
        Assessment = grade;
        AttemptsUsed++;
        return LastResult;
    }

    public int AttemptsUsed { get; private set; }
    public int RevealedHintCount { get; private set; }
    public bool HasTutorHint { get; private set; }
    public bool Assisted => RevealedHintCount > 0 || ShowSolution || HasTutorHint;
    public void UseTutorHint() => HasTutorHint = true;
    private bool _firstAttemptConsumed;
    // 揭示提示会提前消耗概念检查。只有当时那一张题卡仍可记录一次带提示的提交，重开课次不会恢复此资格。
    internal bool AssistedCheckStarted { get; set; }

    /// <summary>只允许消费本题首次有效的即时反馈，防止重复的按钮事件或迟到回调重复计分。</summary>
    internal bool TakeFirstAttempt(GradingResult result)
    {
        if (_firstAttemptConsumed || AttemptsUsed != 1 || !ReferenceEquals(result, LastResult)
            || result.Outcome == LearnFastDomainConstants.GradingOutcomes.FormatError) return false;
        return _firstAttemptConsumed = true;
    }
    public bool ShowSolution { get; private set; }
    public GradingResult? LastResult { get; private set; }

    public string GetLiveParsePreview() => DescribeInput(Exercise, InputText);

    /// <summary>课内题、练习与模考共用同一份本地解析预览，既不判分，也不读取答案键。</summary>
    internal static string DescribeInput(ExercisePayload exercise, string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        if (exercise.Type == LearnFastDomainConstants.ExerciseTypes.Numeric)
        {
            return GradingEngine.TryParseNumericWithUnit(text, out var val, out var unit)
                ? AppStrings.Format("exercise.parsed_number", val, unit ?? string.Empty).TrimEnd()
                : DiagnosticLocalizer.Format("invalid_number");
        }

        if (exercise.Type == LearnFastDomainConstants.ExerciseTypes.Expression)
        {
            return MathExpressionEngine.TryParse(text, out var expression, out _) && expression is not null
                ? $"{AppStrings.Get("exercise.valid_expression")} {MathExpressionEngine.Describe(expression)}"
                : DiagnosticLocalizer.Format("invalid_expression");
        }

        return string.Empty;
    }

    public GradingResult Submit(string response)
    {
        InputText = response;
        var res = _grading.Grade(Exercise, response, usedHint: Assisted);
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

    public CourseManifestPayload Manifest { get; private set; }
    public TopicFilePayload Topic { get; private set; }
    public LessonPayload Lesson { get; private set; }

    /// <summary>同一课次刷新时，仅保留位置、内容均没变化的课堂问答，避免旧答案解锁改过的新题。</summary>
    internal void RefreshLesson(CourseManifestPayload manifest, TopicFilePayload topic, LessonPayload lesson)
    {
        if (ReferenceEquals(Lesson, lesson) && manifest.Language == Manifest.Language)
        {
            Manifest = manifest;
            Topic = topic;
            if (ActiveCitation is null) ActiveCitationId = null;
            return;
        }
        _films.Clear();
        var oldSteps = Lesson.Steps;
        var answers = _answers;
        var previewed = _previewed;
        _answers = new(ReferenceEqualityComparer.Instance);
        _previewed = new(ReferenceEqualityComparer.Instance);
        for (var s = 0; s < Math.Min(oldSteps.Count, lesson.Steps.Count) && (answers.Count != 0 || previewed.Count != 0); ++s)
        {
            for (var b = 0; b < Math.Min(oldSteps[s].Count, lesson.Steps[s].Count); ++b)
            {
                var original = oldSteps[s][b];
                var updated = lesson.Steps[s][b];
                var answer = answers.GetValueOrDefault(original);
                var seen = previewed.Contains(original);
                if ((answer is null && !seen) || !CourseWorkspace.SameContent(original, updated,
                    Contracts.Serialization.ContractsJsonContext.Default.ContentBlockPayload)) continue;
                if (answer is not null) _answers[updated] = answer;
                if (seen) _previewed.Add(updated);
            }
        }
        Manifest = manifest;
        Topic = topic;
        Lesson = lesson;
        CurrentStepIndex = Math.Min(CurrentStepIndex, Math.Max(0, lesson.Steps.Count - 1));
        if (ActiveCitation is null) ActiveCitationId = null;
    }
    public StudyWalkMode Mode
    {
        get;
        set
        {
            if (field == value) return;
            // 自由浏览中已经看到的反馈不能解锁分步问答，也不能当作独立首答。
            if (value == StudyWalkMode.Guided) _answers.Clear();
            field = value;
            ModeRevision++;
        }
    } = StudyWalkMode.Guided;
    public int ModeRevision { get; private set; }
    public int CurrentStepIndex { get; private set; }
    private Dictionary<ContentBlockPayload, ExerciseCardState> _answers = new(ReferenceEqualityComparer.Instance);
    private HashSet<ContentBlockPayload> _previewed = new(ReferenceEqualityComparer.Instance);
    /// <summary>只列出本次课内最后一次判分正确的问题。浏览答案和本次未作答的历史记录均不计入。</summary>
    internal IEnumerable<ExercisePayload> CorrectQuestions(IEnumerable<ExerciseCardState> practice) =>
        _answers.Values.Concat(practice)
            .Where(card => card.LastResult?.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct)
            .Select(card => card.Exercise);

    public bool AskAnsweredInCurrentStep => CurrentBlocks.All(b => !IsBlocking(b));

    // 浏览、输入、切换选项、格式错误都不算有效提交。通过后修订答案也不能再次收起已经展开的课文。
    private bool IsBlocking(ContentBlockPayload block) =>
        _answers.TryGetValue(block, out var card) ? card.AttemptsUsed == 0 : LessonContent.TryCreateQuestion(block, out _);
    public string? ActiveCitationId { get; set; }
    private readonly Dictionary<ContentBlockPayload, FilmPlayback> _films = new(ReferenceEqualityComparer.Instance);
    private FilmPlayback? CurrentFilm => VisibleBlocks.FirstOrDefault(b => b.Type == LearnFastDomainConstants.BlockTypes.Film)
        is { } block ? Playback(block) : null;
    public int FilmGlobalFrame
    {
        get => CurrentFilm?.Frame ?? 0;
        set => CurrentFilm?.Seek(value);
    }
    public ConceptStatePayload ConceptState { get; private set; } = new();

    public IReadOnlyList<ContentBlockPayload> CurrentBlocks =>
        Lesson.Steps.Count > 0 ? Lesson.Steps[Math.Clamp(CurrentStepIndex, 0, Lesson.Steps.Count - 1)] : [];

    /// <summary>渲染、朗读和动画使用同一可见范围。遇到本步第一道未回答的问题便停止，不提前展示后文。</summary>
    public IReadOnlyList<ContentBlockPayload> VisibleBlocks
    {
        get
        {
            var blocks = CurrentBlocks;
            if (Mode != StudyWalkMode.Guided) return blocks;
            for (var i = 0; i < blocks.Count; ++i)
                if (IsBlocking(blocks[i]))
                    return blocks.Take(i + 1).ToArray();
            return blocks;
        }
    }

    public bool CurrentStepHasBlockingAsk =>
        Mode == StudyWalkMode.Guided
        && !AskAnsweredInCurrentStep
        && CurrentBlocks.Any(b => b.Type == LearnFastDomainConstants.BlockTypes.Ask);

    public CitationPayload? ActiveCitation =>
        ActiveCitationId is not null && Manifest.Citations.TryGetValue(ActiveCitationId, out var c) ? c : null;

    public GradingResult? AnswerFor(ContentBlockPayload block) => _answers.GetValueOrDefault(block)?.LastResult;

    /// <summary>课内题与练习共用本地答题状态，但不加入正式题池。未答草稿以内容块实例为边界。</summary>
    internal ExerciseCardState? AskCard(ContentBlockPayload block)
    {
        if (_answers.TryGetValue(block, out var card)) return card;
        if (!LessonContent.TryCreateQuestion(block, out var question)) return null;
        return _answers[block] = new ExerciseCardState(question, new GradingEngine());
    }

    /// <summary>非引导模式可以直接查看选项答案，查看记录不会解锁切回引导模式后的检查。</summary>
    public void PreviewAnswer(ContentBlockPayload block)
    {
        if (Mode == StudyWalkMode.Guided || !LessonContent.TryCreateQuestion(block, out _)) return;
        _previewed.Add(block);
    }

    public string? PreviewedAnswer(ContentBlockPayload block) =>
        Mode != StudyWalkMode.Guided && _previewed.Contains(block) && AskCard(block) is { } card
            ? ExerciseAnswerText.Format(card.Exercise) : null;

    /// <summary>自由浏览只在页面显示反馈。分步模式只把第一次有效提交交给工作区记录掌握度与错题。</summary>
    public (ExercisePayload Question, GradingResult Result)? AnswerAsk(ContentBlockPayload block, int index) =>
        AnswerAsk(block, index.ToString(CultureInfo.InvariantCulture));

    /// <summary>数值和多选在显式提交时才判分。题号使用原课次和块位置，重做与错题快照沿用同一个编号。</summary>
    public (ExercisePayload Question, GradingResult Result)? AnswerAsk(ContentBlockPayload block, string response)
    {
        if (Mode == StudyWalkMode.Reading || !VisibleBlocks.Any(b => ReferenceEquals(b, block))
            || AskCard(block) is not { } card) return null;
        var result = card.Submit(response);
        if (result.Outcome == LearnFastDomainConstants.GradingOutcomes.FormatError) return null;
        if (Mode == StudyWalkMode.Free) _previewed.Add(block);
        if (Mode != StudyWalkMode.Guided || _previewed.Contains(block)) return null;
        var position = 0;
        while (!ReferenceEquals(CurrentBlocks[position], block)) position++;
        var id = FormattableString.Invariant($"{Lesson.Id}:ask:{CurrentStepIndex}:{position}");
        if (ConceptState.UsedExerciseIds.Contains(id)) return null;
        RecordConceptCheck(id, result.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct);
        return (card.Exercise with { TopicId = Topic.TopicId, Id = id }, result);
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
        _films.Clear();
        return true;
    }

    /// <summary>从库内检索打开课内片段只进入自由浏览，不可借跳转记为分步学习或掌握。</summary>
    public void BrowseStep(int index)
    {
        if (index < 0 || index >= Lesson.Steps.Count) return;
        Mode = StudyWalkMode.Free;
        CurrentStepIndex = index;
        ActiveCitationId = null;
        _films.Clear();
    }

    public bool TryPrevStep()
    {
        if (CurrentStepIndex <= 0)
        {
            return false;
        }

        CurrentStepIndex--;
        _films.Clear();
        return true;
    }

    public bool RecordConceptCheck(string exerciseId, bool firstTryIndependentCorrect)
    {
        if (Mode != StudyWalkMode.Guided) return false;
        var before = ConceptState;
        ConceptState = ConceptMasteryTracker.RecordCheck(before, exerciseId, firstTryIndependentCorrect);
        return !ReferenceEquals(ConceptState, before);
    }

    public void SkipCheck()
    {
        if (Mode == StudyWalkMode.Guided) ConceptState = ConceptMasteryTracker.Skip(ConceptState);
    }

    public FilmPlayback Playback(ContentBlockPayload block)
    {
        if (!_films.TryGetValue(block, out var playback)) _films[block] = playback = new(block, Manifest.Language);
        return playback;
    }

    /// <summary>仅推进可见的动画块。不同动画的暂停、逐幕和进度互相独立。</summary>
    public void AdvanceFilms(int frames)
    {
        if (Mode == StudyWalkMode.Reading) return;
        foreach (var block in VisibleBlocks)
            if (block.Type == LearnFastDomainConstants.BlockTypes.Film) Playback(block).Advance(frames);
    }

    public int FilmLength(ContentBlockPayload block) => Playback(block).TotalFrames;
    public FilmFrameState EvaluateFilmFrame(ContentBlockPayload filmBlock, bool reducedMotion = false) =>
        Playback(filmBlock).Evaluate(reducedMotion);
}
