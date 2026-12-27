using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Watercolor;

namespace LearnFast.Core.Validation;

/// <summary>单主题校验规模配额。</summary>
public sealed record CourseScaleLimits(int MinExercises = 1, int MaxExercises = 40, int MinCards = 1, int MaxCards = 40, int MaxBlockChars = 8_000)
{
    public static CourseScaleLimits Default { get; } = new();
}

/// <summary>
/// 宿主课程包校验器（不变量 2、3、4 的核心执行点）：在任何 <c>submit_*</c> 落盘前执行。
/// </summary>
public sealed class CourseValidator : ICourseValidator
{
    private readonly IGradingEngine _grading;
    private readonly CourseScaleLimits _limits;

    private readonly Func<string, bool>? _formulaCheck;

    public CourseValidator(IGradingEngine grading, CourseScaleLimits? limits = null, Func<string, bool>? formulaCheck = null)
    {
        ArgumentNullException.ThrowIfNull(grading);
        _grading = grading;
        _formulaCheck = formulaCheck;
        _limits = limits ?? CourseScaleLimits.Default;
    }

    /// <summary>同一课程逐主题验收时使用。只有通过整体验收的主题才占用课次、题目和闪卡编号。</summary>
    /// <remarks>在串行装配阶段使用，不能在并行草稿或不同课程之间复用。</remarks>
    public sealed class CourseIds
    {
        internal HashSet<string> Lessons { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Exercises { get; } = new(StringComparer.Ordinal);
        internal HashSet<string> Cards { get; } = new(StringComparer.Ordinal);
    }

    public CourseValidationResult ValidateTopic(
        CourseManifestPayload manifest,
        TopicFilePayload topic,
        IReadOnlySet<string> allowedEvidenceCitationIds,
        IReadOnlySet<string>? existingExerciseFingerprints = null) =>
        ValidateNextTopic(manifest, topic, allowedEvidenceCitationIds, null, existingExerciseFingerprints);

    /// <summary>附带已验收主题的编号集合，防止跨主题复习记录或答题记录串用。</summary>
    public CourseValidationResult ValidateNextTopic(
        CourseManifestPayload manifest, TopicFilePayload topic, IReadOnlySet<string> allowedEvidenceCitationIds,
        CourseIds? accepted, IReadOnlySet<string>? existingExerciseFingerprints = null, bool preserveUnknownBlocks = false)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(topic);
        ArgumentNullException.ThrowIfNull(allowedEvidenceCitationIds);

        var issues = new List<CourseValidationIssue>();

        if (string.IsNullOrWhiteSpace(topic.TopicId))
        {
            issues.Add(new CourseValidationIssue("$.topic_id", "missing_topic_id", "主题编号不能为空。"));
        }

        if (topic.Exercises.Count < _limits.MinExercises || topic.Exercises.Count > _limits.MaxExercises)
        {
            issues.Add(new CourseValidationIssue("$.exercises", "exercise_count_out_of_range",
                $"主题题量 {topic.Exercises.Count} 超出范围 [{_limits.MinExercises}, {_limits.MaxExercises}]。"));
        }

        if (topic.Cards.Count < _limits.MinCards || topic.Cards.Count > _limits.MaxCards)
        {
            issues.Add(new CourseValidationIssue("$.cards", "card_count_out_of_range",
                $"主题卡量 {topic.Cards.Count} 超出范围 [{_limits.MinCards}, {_limits.MaxCards}]。"));
        }

        // 1. 课与内容块校验
        var seenLessonIds = new HashSet<string>(StringComparer.Ordinal);
        for (var l = 0; l < topic.Lessons.Count; l++)
        {
            var lesson = topic.Lessons[l];
            var lPath = $"$.lessons[{l}]";
            if (string.IsNullOrWhiteSpace(lesson.Id) || string.IsNullOrWhiteSpace(lesson.Title))
            {
                issues.Add(new CourseValidationIssue(lPath, "missing_lesson_meta", "课编号与标题不能为空。"));
            }
            else if (!seenLessonIds.Add(lesson.Id) || accepted?.Lessons.Contains(lesson.Id) == true)
            {
                issues.Add(new CourseValidationIssue(lPath, "duplicate_lesson_id", $"课编号重复：{lesson.Id}。"));
            }

            if (ContainsEmoji(lesson.Title))
            {
                issues.Add(new CourseValidationIssue($"{lPath}.title", "forbidden_emoji", "课标题不允许包含表情符号。"));
            }

            for (var s = 0; s < lesson.Steps.Count; s++)
            {
                var step = lesson.Steps[s];
                for (var b = 0; b < step.Count; b++)
                {
                    if (preserveUnknownBlocks && !LearnFastDomainConstants.BlockTypes.IsKnown(step[b].Type)) continue;
                    ValidateBlock(manifest, step[b], $"{lPath}.steps[{s}][{b}]", allowedEvidenceCitationIds, _limits.MaxBlockChars, issues);
                }
            }
        }

        // 2. 练习校验（结构、ID 唯一、引用、去重、防泄答案、容差、答案自检）
        var seenExerciseIds = new HashSet<string>(StringComparer.Ordinal);
        var seenFingerprints = existingExerciseFingerprints is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(existingExerciseFingerprints, StringComparer.Ordinal);
        for (var i = 0; i < topic.Exercises.Count; i++)
        {
            var ex = topic.Exercises[i];
            var ePath = $"$.exercises[{i}]";

            if (string.IsNullOrWhiteSpace(ex.Id) || string.IsNullOrWhiteSpace(ex.Prompt))
            {
                issues.Add(new CourseValidationIssue(ePath, "missing_exercise_field", "题目编号与题干不能为空。"));
                continue;
            }

            if (!seenExerciseIds.Add(ex.Id) || accepted?.Exercises.Contains(ex.Id) == true)
            {
                issues.Add(new CourseValidationIssue(ePath, "duplicate_exercise_id", $"练习编号重复：{ex.Id}。"));
            }

            if (ContainsEmoji(ex.Prompt) || ContainsEmoji(ex.Solution)
                || (ex.Options is not null && ex.Options.Any(ContainsEmoji))
                || ex.Hints.Any(ContainsEmoji))
            {
                issues.Add(new CourseValidationIssue(ePath, "forbidden_emoji", "题干、选项、提示与解析不允许包含表情符号。"));
            }

            ValidateRefs(manifest, ex.Refs, $"{ePath}.refs", allowedEvidenceCitationIds, issues);

            var fp = ComputeExerciseFingerprint(ex);
            if (!seenFingerprints.Add(fp))
            {
                issues.Add(new CourseValidationIssue(ePath, "duplicate_exercise", $"检测到重复题目（指纹 {fp[..16]}…）。"));
            }

            if (ex.Type == LearnFastDomainConstants.ExerciseTypes.Numeric
                && ex.IsApproximateData
                && (!ex.Tolerance.HasValue || ex.Tolerance.Value <= 0))
            {
                issues.Add(new CourseValidationIssue($"{ePath}.tolerance", "missing_tolerance", "近似数值题必须指定大于 0 的容差。"));
            }

            if (ex.Type == LearnFastDomainConstants.ExerciseTypes.ShortAnswer)
            {
                var answers = CollectShortAnswers(ex);
                for (var h = 0; h < ex.Hints.Count; h++)
                {
                    var hint = ex.Hints[h];
                    if (answers.Any(a => a.Length >= 2 && hint.Contains(a, StringComparison.OrdinalIgnoreCase)))
                    {
                        issues.Add(new CourseValidationIssue($"{ePath}.hints[{h}]", "hint_leaks_answer", "提示内容不得直接泄露填空或短答标准答案。"));
                    }
                }
            }

            // 调用本地判分引擎对标准答案自检（核心约束：答案键自身必须判为 Correct）。
            var selfCheck = _grading.SelfCheckAnswerKey(ex);
            if (selfCheck.Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
            {
                issues.Add(new CourseValidationIssue($"{ePath}.answer", "answer_self_check_failed",
                    $"标准答案自检未通过（{selfCheck.Outcome}: {selfCheck.Feedback}）。"));
            }
        }

        // 3. 闪卡校验
        var seenCardIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < topic.Cards.Count; i++)
        {
            var card = topic.Cards[i];
            var cPath = $"$.cards[{i}]";
            if (string.IsNullOrWhiteSpace(card.Id) || string.IsNullOrWhiteSpace(card.Front) || string.IsNullOrWhiteSpace(card.Back))
            {
                issues.Add(new CourseValidationIssue(cPath, "missing_card_field", "闪卡编号、正面与背面均不能为空。"));
            }
            else if (!seenCardIds.Add(card.Id) || accepted?.Cards.Contains(card.Id) == true)
            {
                issues.Add(new CourseValidationIssue(cPath, "duplicate_card_id", $"闪卡编号重复：{card.Id}。"));
            }

            if (ContainsEmoji(card.Front) || ContainsEmoji(card.Back))
            {
                issues.Add(new CourseValidationIssue(cPath, "forbidden_emoji", "闪卡内容不允许包含表情符号。"));
            }

            ValidateRefs(manifest, card.Refs, $"{cPath}.refs", allowedEvidenceCitationIds, issues);
        }

        if (issues.Count == 0 && accepted is not null)
        {
            accepted.Lessons.UnionWith(seenLessonIds);
            accepted.Exercises.UnionWith(seenExerciseIds);
            accepted.Cards.UnionWith(seenCardIds);
        }
        return new CourseValidationResult(issues.Count == 0, issues);
    }

    public static string ComputeExerciseFingerprint(ExercisePayload exercise)
    {
        var raw = $"{exercise.Type}|{exercise.Prompt.Trim().ToLowerInvariant()}|{exercise.Answer?.GetRawText() ?? ""}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
        return $"sha256:{Convert.ToHexStringLower(bytes)}";
    }

    private void ValidateBlock(
        CourseManifestPayload manifest,
        ContentBlockPayload block,
        string path,
        IReadOnlySet<string> allowedEvidenceCitationIds,
        int maxBlockChars,
        List<CourseValidationIssue> issues)
    {
        var textLength = (block.Markdown?.Length ?? 0) + (block.Text?.Length ?? 0) + (block.Prompt?.Length ?? 0);
        if (textLength > maxBlockChars)
        {
            issues.Add(new CourseValidationIssue(path, "block_too_long", $"内容块文本长度 {textLength} 超过预算 {maxBlockChars}。"));
        }

        if (ContainsEmoji(block.Text) || ContainsEmoji(block.Markdown) || ContainsEmoji(block.Title)
            || ContainsEmoji(block.Prompt)
            || (block.Options is not null && block.Options.Any(ContainsEmoji))
            || (block.Scenes is not null && block.Scenes.Any(s => ContainsEmoji(s.Title) || ContainsEmoji(s.Caption))))
        {
            issues.Add(new CourseValidationIssue(path, "forbidden_emoji", "课程内容块不允许包含表情符号。"));
        }

        // 标题块可不强制引用，其余教学块均必须带可验证引用。
        if (block.Type != LearnFastDomainConstants.BlockTypes.Heading)
        {
            ValidateRefs(manifest, block.Refs, $"{path}.refs", allowedEvidenceCitationIds, issues);
        }

        if (block.Type == LearnFastDomainConstants.BlockTypes.Formula && string.IsNullOrWhiteSpace(block.Latex))
        {
            issues.Add(new CourseValidationIssue($"{path}.latex", "missing_formula", "公式块缺少 LaTeX 内容。"));
        }
        else if (block.Type == LearnFastDomainConstants.BlockTypes.Formula && block.Latex is { } latex
            && (latex.Length > maxBlockChars || _formulaCheck?.Invoke(latex) == false))
        {
            issues.Add(new CourseValidationIssue(path, "invalid_formula", "公式超出预算或无法排版。"));
        }

        if (block.Type == LearnFastDomainConstants.BlockTypes.Ask && !LessonContent.TryCreateQuestion(block, out _))
            issues.Add(new CourseValidationIssue(path, "invalid_ask", "先猜一猜需要单选题、至少两个选项和有效的零基答案。"));
        if (block.Type == LearnFastDomainConstants.BlockTypes.FunctionPlot && !LessonContent.ValidPlot(block))
            issues.Add(new CourseValidationIssue(path, "invalid_plot", "函数图需要可采样表达式与递增的有限区间。"));
        if (block.Type == LearnFastDomainConstants.BlockTypes.Diagram && block.Kind == LearnFastDomainConstants.AssetSourceKinds.Primitives
            && LessonContent.ResolveDiagram(block) is null)
            issues.Add(new CourseValidationIssue(path, "invalid_primitives", "绘图原语的类型、坐标或预算无效。"));

        if (block.Type == LearnFastDomainConstants.BlockTypes.Film)
        {
            var scenes = (block.Scenes ?? []).Select(s => new FilmSceneSpec(s.Title, s.Focus, s.Caption, s.Action ?? LearnFastDomainConstants.FilmActions.Still)).ToList();
            if (block.Primitives is not null && (LessonContent.ResolveDiagram(block) is not { } parts ||
                scenes.Any(scene => !parts.Primitives.Any(part => part.PartId == scene.FocusAssetId))))
                issues.Add(new CourseValidationIssue(path, "invalid_film_focus", "每幕焦点必须引用本块的图形部件。"));
            if (!WatercolorFilmClock.HasUniqueSceneTitles(scenes))
            {
                issues.Add(new CourseValidationIssue($"{path}.scenes", "invalid_film_scenes", "水彩动画须包含 2–6 幕且各幕标题互不相同。"));
            }
        }

        if (block.Type == LearnFastDomainConstants.BlockTypes.Diagram
            && string.Equals(block.Kind, LearnFastDomainConstants.AssetSourceKinds.Svg, StringComparison.OrdinalIgnoreCase))
        {
            string? svgText = null;
            if (block.ExtraFields is not null && block.ExtraFields.TryGetValue("svg", out var svgEl) && svgEl.ValueKind == JsonValueKind.String)
            {
                svgText = svgEl.GetString();
            }

            var svgResult = SvgProfileValidator.Validate(svgText);
            if (!svgResult.IsValid)
            {
                foreach (var svgIssue in svgResult.Issues)
                {
                    issues.Add(new CourseValidationIssue($"{path}.svg{svgIssue.Path}", $"svg_{svgIssue.Code}", svgIssue.Message));
                }
            }
        }
    }

    private static void ValidateRefs(
        CourseManifestPayload manifest,
        IReadOnlyList<string> refs,
        string path,
        IReadOnlySet<string> allowedEvidenceCitationIds,
        List<CourseValidationIssue> issues)
    {
        if (refs.Count == 0)
        {
            issues.Add(new CourseValidationIssue(path, "missing_citation", "内容必须至少包含一条可溯源引用。"));
            return;
        }

        foreach (var id in refs)
        {
            if (!allowedEvidenceCitationIds.Contains(id))
            {
                issues.Add(new CourseValidationIssue(path, "unauthorized_citation", $"引用 {id} 不在本次运行已检索确认的证据集合内。"));
                continue;
            }

            if (!manifest.Citations.TryGetValue(id, out var citation))
            {
                issues.Add(new CourseValidationIssue(path, "unknown_citation", $"课程清单 citations 中缺少引用 {id}。"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(citation.Quote))
            {
                issues.Add(new CourseValidationIssue(path, "missing_citation_quote", $"引用 {id} 缺少简短原文摘录 (quote)。"));
            }
        }
    }

    private static List<string> CollectShortAnswers(ExercisePayload ex)
    {
        var list = new List<string>();
        if (ex.AcceptedAnswers is not null)
        {
            list.AddRange(ex.AcceptedAnswers.Where(a => !string.IsNullOrWhiteSpace(a)));
        }

        if (ex.Answer is { ValueKind: JsonValueKind.String } str && !string.IsNullOrWhiteSpace(str.GetString()))
        {
            list.Add(str.GetString()!);
        }

        return list;
    }

    private static bool ContainsEmoji(string? text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var rune in text.EnumerateRunes())
        {
            var cp = rune.Value;
            if (cp is >= 0x1F300 and <= 0x1FAFF
                or >= 0x2600 and <= 0x27BF
                or >= 0xFE00 and <= 0xFE0F)
            {
                return true;
            }
        }

        return false;
    }
}
