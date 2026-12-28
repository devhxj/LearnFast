using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;
using LearnFast.Core.Watercolor;

namespace LearnFast.Core.Validation;

/// <summary>单主题校验规模配额。</summary>
public sealed record CourseScaleLimits(int MinExercises = 1, int MaxExercises = 40, int MinCards = 1, int MaxCards = 40, int MaxBlockChars = 8_000)
{
    public static CourseScaleLimits Default { get; } = new();
    /// <summary>现有课程允许只有题、只有卡或仅有讲义。导入和增量编辑仍执行上限及其余校验。</summary>
    public static CourseScaleLimits Existing { get; } = Default with { MinExercises = 0, MinCards = 0 };
}

/// <summary>
/// 宿主课程包校验器（不变量 2、3、4 的核心执行点）：在任何 <c>submit_*</c> 落盘前执行。
/// </summary>
public sealed partial class CourseValidator : ICourseValidator
{
    private readonly IGradingEngine _grading;
    private readonly CourseScaleLimits _limits;

    private readonly Func<string, bool>? _formulaCheck;

    private readonly Func<string, bool>? _mermaidCheck;

    public CourseValidator(IGradingEngine grading, CourseScaleLimits? limits = null, Func<string, bool>? formulaCheck = null,
        Func<string, bool>? mermaidCheck = null)
    {
        ArgumentNullException.ThrowIfNull(grading);
        _grading = grading;
        _formulaCheck = formulaCheck;
        _mermaidCheck = mermaidCheck;
        _limits = limits ?? CourseScaleLimits.Default;
    }

    /// <summary>已有课程可以缺少题目或卡片，但导入、改课和新课使用同一套平台渲染能力与答案自检。</summary>
    public CourseValidator ForExistingCourses() => _limits == CourseScaleLimits.Existing ? this
        : new(_grading, CourseScaleLimits.Existing, _formulaCheck, _mermaidCheck);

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

    /// <inheritdoc />
    public CourseValidationResult ValidateDraft(CourseManifestPayload manifest, TopicFilePayload draft,
        IReadOnlySet<string> allowedEvidenceCitationIds, DraftPart part, CourseScaleProfile? scale) =>
        ValidateContent(manifest, draft, allowedEvidenceCitationIds, null, null, false, scale, part);

    /// <summary>附带已验收主题的编号集合，防止跨主题复习记录或答题记录串用。</summary>
    public CourseValidationResult ValidateNextTopic(
        CourseManifestPayload manifest, TopicFilePayload topic, IReadOnlySet<string> allowedEvidenceCitationIds,
        CourseIds? accepted, IReadOnlySet<string>? existingExerciseFingerprints = null, bool preserveUnknownBlocks = false,
        CourseScaleProfile? scale = null) =>
        ValidateContent(manifest, topic, allowedEvidenceCitationIds, accepted, existingExerciseFingerprints, preserveUnknownBlocks, scale, null);

    private CourseValidationResult ValidateContent(
        CourseManifestPayload manifest, TopicFilePayload topic, IReadOnlySet<string> allowedEvidenceCitationIds,
        CourseIds? accepted, IReadOnlySet<string>? existingExerciseFingerprints, bool preserveUnknownBlocks,
        CourseScaleProfile? scale, DraftPart? part)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(topic);
        ArgumentNullException.ThrowIfNull(allowedEvidenceCitationIds);

        var issues = new List<CourseValidationIssue>();

        if (string.IsNullOrWhiteSpace(topic.TopicId))
        {
            issues.Add(new CourseValidationIssue("$.topic_id", "missing_topic_id", "主题编号不能为空。"));
        }

        if (!IsReadableTopic(topic) || manifest.Citations is null)
            return new(false, [new("$", "invalid_topic_structure", "课、题、卡及其子项必须是有效的数组和对象。")]);

        var exercises = scale?.Exercises ?? new CountRange(_limits.MinExercises, _limits.MaxExercises);
        var cards = scale?.Cards ?? new CountRange(_limits.MinCards, _limits.MaxCards);
        // 按校验阶段给错误附上可重交的草稿归属，包含引用、媒体和判分等深层校验返回的错误。
        var firstUnassigned = issues.Count;
        void AssignPart(DraftPart owner)
        {
            for (; firstUnassigned < issues.Count; firstUnassigned++)
                issues[firstUnassigned] = issues[firstUnassigned] with { Part = owner };
        }
        if (part is null or DraftPart.Lesson && scale is not null)
        {
            if (!scale.Lessons.Contains(topic.Lessons.Count))
                issues.Add(new("$.lessons", "lesson_count_out_of_range", $"每主题须提交 {scale.Lessons} 课。"));
            var blocks = topic.Lessons.SelectMany(l => l.Steps).SelectMany(step => step).ToList();
            if (!scale.Blocks.Contains(blocks.Count))
                issues.Add(new("$.lessons", "block_count_out_of_range", $"每主题合计须提交 {scale.Blocks} 个内容块。"));
            if (blocks.Count(LessonContent.IsVisual) < scale.MinVisuals)
                issues.Add(new("$.lessons", "too_few_visuals", $"每主题至少需要 {scale.MinVisuals} 个可视化块。"));
        }

        // 1. 课与内容块校验
        var seenLessonIds = new HashSet<string>(StringComparer.Ordinal);
        for (var l = 0; l < topic.Lessons.Count; l++)
        {
            var lesson = topic.Lessons[l];
            var lPath = $"$.lessons[{l}]";
            if ((scale is not null || part is not null) && (lesson.Steps.Count == 0 || lesson.Steps.Any(s => s.Count == 0)))
                issues.Add(new(lPath, "empty_lesson", "课与步骤均须含有内容。"));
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
                    var block = step[b];
                    var path = $"{lPath}.steps[{s}][{b}]";
                    if (!LearnFastDomainConstants.BlockTypes.IsKnown(block.Type))
                    {
                        if (!preserveUnknownBlocks)
                            issues.Add(new(path, "unknown_block_type", "无法生成未支持的内容块。"));
                        continue;
                    }
                    if (part is not null || scale is not null)
                    {
                        if ((block.Type == LearnFastDomainConstants.BlockTypes.Heading && string.IsNullOrWhiteSpace(block.Text))
                            || (block.Type is LearnFastDomainConstants.BlockTypes.Text or LearnFastDomainConstants.BlockTypes.Callout
                                && string.IsNullOrWhiteSpace(block.Markdown)))
                            issues.Add(new(path, "empty_block", "教学内容不能为空。"));
                        if (block.Type == LearnFastDomainConstants.BlockTypes.Film && (!LessonContent.IsVisual(block)
                            || block.Scenes?.Any(scene => string.IsNullOrWhiteSpace(scene.Focus) || string.IsNullOrWhiteSpace(scene.Caption)
                                || (scene.Action is not null && !LearnFastDomainConstants.FilmActions.IsKnown(scene.Action))) == true))
                            issues.Add(new(path, "invalid_film", "动画须提供可绘制的图形、焦点、旁白和受支持的动作。"));
                        if (block.Type == LearnFastDomainConstants.BlockTypes.Diagram && !LessonContent.IsVisual(block))
                            issues.Add(new(path, "unknown_diagram", "图示须选用支持的内置图形、封闭原语或受限 SVG。"));
                    }
                    ValidateBlock(manifest, block, path, allowedEvidenceCitationIds, _limits.MaxBlockChars, issues);
                }
            }
        }

        AssignPart(DraftPart.Lesson);

        // 2. 练习校验（结构、ID 唯一、引用、去重、防泄答案、容差、答案自检）
        if (part is null or DraftPart.Exercises && !exercises.Contains(topic.Exercises.Count))
            issues.Add(new("$.exercises", "exercise_count_out_of_range", $"每主题须提交 {exercises} 道题。"));
        var seenExerciseIds = new HashSet<string>(StringComparer.Ordinal);
        var seenFingerprints = existingExerciseFingerprints is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(existingExerciseFingerprints, StringComparer.Ordinal);
        for (var i = 0; i < topic.Exercises.Count; i++)
        {
            var ex = topic.Exercises[i];
            var ePath = $"$.exercises[{i}]";
            if (ex.TopicId != topic.TopicId)
                issues.Add(new(ePath, "topic_mismatch", "练习的主题编号与当前主题不符。"));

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
                foreach (var h in LeakingHints(ex))
                    issues.Add(new CourseValidationIssue($"{ePath}.hints[{h}]", "hint_leaks_answer", "提示内容不得直接泄露填空或短答标准答案。"));
            }

            // 调用本地判分引擎对标准答案自检（核心约束：答案键自身必须判为 Correct）。
            var selfCheck = _grading.SelfCheckAnswerKey(ex);
            if (selfCheck.Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
            {
                issues.Add(new CourseValidationIssue($"{ePath}.answer", "answer_self_check_failed",
                    $"标准答案自检未通过（{selfCheck.Outcome}: {selfCheck.Feedback}）。"));
            }
        }

        if (topic.Templates.Count > _limits.MaxExercises)
            issues.Add(new("$.templates", "template_count_out_of_range", "参数化模板数量超出单主题练习上限。"));
        else
        {
            var templates = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < topic.Templates.Count; ++i)
            {
                var template = topic.Templates[i];
                // 旧包没有模板出处，新版本也可能声明本机未知的模板类型。导入时可原样保留，练习时仍须重新校验。
                if (preserveUnknownBlocks && !ExerciseTemplateEngine.CanOffer(template)) continue;
                if (template.TopicId != topic.TopicId || !templates.Add(template.Id)
                    || CreateVariant(manifest, template, template.DefaultSeed, allowedEvidenceCitationIds) is null)
                    issues.Add(new($"$.templates[{i}]", "invalid_template", "练习模板须有唯一编号、当前主题证据和可判定的标准答案。"));
            }
        }

        AssignPart(DraftPart.Exercises);

        // 3. 闪卡校验
        if (part is null or DraftPart.Cards && !cards.Contains(topic.Cards.Count))
            issues.Add(new("$.cards", "card_count_out_of_range", $"每主题须提交 {cards} 张卡。"));
        var seenCardIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < topic.Cards.Count; i++)
        {
            var card = topic.Cards[i];
            var cPath = $"$.cards[{i}]";
            if (card.TopicId != topic.TopicId)
                issues.Add(new(cPath, "topic_mismatch", "闪卡的主题编号与当前主题不符。"));
            if (string.IsNullOrWhiteSpace(card.Id) || string.IsNullOrWhiteSpace(card.Front) || string.IsNullOrWhiteSpace(card.Back))
            {
                issues.Add(new CourseValidationIssue(cPath, "missing_card_field", "闪卡编号、正面与背面均不能为空。"));
            }
            else if (!seenCardIds.Add(card.Id) || accepted?.Cards.Contains(card.Id) == true)
            {
                issues.Add(new CourseValidationIssue(cPath, "duplicate_card_id", $"闪卡编号重复：{card.Id}。"));
            }

            if (ContainsEmoji(card.Front) || ContainsEmoji(card.Back) || card.Cloze?.Any(part => ContainsEmoji(part.Text)) == true)
            {
                issues.Add(new CourseValidationIssue(cPath, "forbidden_emoji", "闪卡内容不允许包含表情符号。"));
            }

            ValidateRefs(manifest, card.Refs, $"{cPath}.refs", allowedEvidenceCitationIds, issues);
            if (card.Front.Length + (long)card.Back.Length + (card.Cloze?.Sum(part => (long)part.Text.Length) ?? 0) > _limits.MaxBlockChars)
                issues.Add(new(cPath, "card_too_long", "闪卡文字超出单块预算。"));
            if (card.Cloze is { } cloze && (!cloze.Any(part => part.Hidden) ||
                cloze.Any(part => part.Text.Length == 0 || part.Hidden && string.IsNullOrWhiteSpace(part.Text))))
                issues.Add(new(cPath, "invalid_cloze", "填空句必须包含有效的待揭示片段。"));
            CheckMedia(card.FrontMedia, "front_media");
            CheckMedia(card.BackMedia, "back_media");

            void CheckMedia(CardMediaPayload? media, string side)
            {
                if (media?.Latex is { } latex && !ValidFormula(latex))
                    issues.Add(new($"{cPath}.{side}.latex", "invalid_formula", "闪卡公式超出预算或无法排版。"));
                if (media?.ImageRef is { } image && !card.Refs.Contains(image, StringComparer.Ordinal))
                    issues.Add(new($"{cPath}.{side}.image_ref", "unauthorized_citation", "闪卡图示必须来自本卡的引用。"));
            }
        }

        AssignPart(DraftPart.Cards);

        // 课、题、卡分别提交，只有装配时才拥有完整的跨单元引用集合。
        if (part is null && scale is not null)
        {
            foreach (var lesson in topic.Lessons)
            {
                if (lesson.ExerciseIds.Any(id => !seenExerciseIds.Contains(id)) || lesson.CardIds.Any(id => !seenCardIds.Contains(id)))
                    issues.Add(new("$.lessons", "missing_lesson_item", "课次引用的题目或卡片不在该主题内。"));
            }
        }

        AssignPart(DraftPart.Lesson);
        if (issues.Count == 0 && accepted is not null)
        {
            accepted.Lessons.UnionWith(seenLessonIds);
            accepted.Exercises.UnionWith(seenExerciseIds);
            accepted.Cards.UnionWith(seenCardIds);
        }
        return new CourseValidationResult(issues.Count == 0, issues);
    }

    /// <summary>每个种子均需再次通过练习草稿的证据、内容和答案自检，默认种子成功不能保证其他取值可解。</summary>
    public ExercisePayload? CreateVariant(CourseManifestPayload manifest, ExerciseTemplatePayload template, int seed,
        IReadOnlySet<string> allowedEvidenceCitationIds)
    {
        if (!ExerciseTemplateEngine.TryInstantiate(template, seed, out var question)) return null;
        var draft = new TopicFilePayload { TopicId = template.TopicId, Exercises = [question] };
        return ValidateDraft(manifest, draft, allowedEvidenceCitationIds, DraftPart.Exercises, null).IsValid ? question : null;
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
        var textLength = (long)(block.Markdown?.Length ?? 0) + (block.Text?.Length ?? 0) + (block.Prompt?.Length ?? 0)
            + (block.Caption?.Length ?? 0);
        if (textLength > maxBlockChars)
        {
            issues.Add(new CourseValidationIssue(path, "block_too_long", $"内容块文本长度 {textLength} 超过预算 {maxBlockChars}。"));
        }

        if (ContainsEmoji(block.Text) || ContainsEmoji(block.Markdown) || ContainsEmoji(block.Title)
            || ContainsEmoji(block.Prompt) || ContainsEmoji(block.Caption)
            || (block.Options is not null && block.Options.Any(ContainsEmoji))
            || (block.Scenes is not null && block.Scenes.Any(s => ContainsEmoji(s.Title) || ContainsEmoji(s.Caption))))
        {
            issues.Add(new CourseValidationIssue(path, "forbidden_emoji", "课程内容块不允许包含表情符号。"));
        }

        // 标题块可不强制引用，其余教学块均必须带可验证引用。
        if (block.Type != LearnFastDomainConstants.BlockTypes.Heading || block.Refs is not { Count: 0 })
        {
            ValidateRefs(manifest, block.Refs, $"{path}.refs", allowedEvidenceCitationIds, issues);
        }

        if (block.Type == LearnFastDomainConstants.BlockTypes.Formula && string.IsNullOrWhiteSpace(block.Latex))
        {
            issues.Add(new CourseValidationIssue($"{path}.latex", "missing_formula", "公式块缺少 LaTeX 内容。"));
        }
        else if (block.Type == LearnFastDomainConstants.BlockTypes.Formula && block.Latex is { } latex
            && !ValidFormula(latex))
        {
            issues.Add(new CourseValidationIssue(path, "invalid_formula", "公式超出预算或无法排版。"));
        }

        if (block.Type == LearnFastDomainConstants.BlockTypes.Ask && !LessonContent.TryCreateQuestion(block, out _))
            issues.Add(new CourseValidationIssue(path, "invalid_ask", "先猜一猜需要有效的单选、多选或数值题。选择题按零基序号作答。"));
        if (block.Type == LearnFastDomainConstants.BlockTypes.FunctionPlot && !LessonContent.ValidPlot(block))
            issues.Add(new CourseValidationIssue(path, "invalid_plot", "函数图需要可采样表达式与递增的有限区间。"));
        if (block.Type == LearnFastDomainConstants.BlockTypes.Diagram && block.Kind == LearnFastDomainConstants.AssetSourceKinds.Primitives
            && LessonContent.ResolveDiagram(block) is null)
            issues.Add(new CourseValidationIssue(path, "invalid_primitives", "绘图原语的类型、坐标或预算无效。"));
        if (block.Type == LearnFastDomainConstants.BlockTypes.Diagram && block.Kind == LearnFastDomainConstants.AssetSourceKinds.Image
            && LessonContent.PictureReference(block) is null)
            issues.Add(new(path, "invalid_image_ref", "资料图片必须使用本块的引用编号。"));
        if (block.Type == LearnFastDomainConstants.BlockTypes.Diagram && block.Kind == LearnFastDomainConstants.AssetSourceKinds.Mermaid
            && (!LessonContent.ValidMermaid(block.Mermaid) || _mermaidCheck?.Invoke(block.Mermaid!) == false))
            issues.Add(new(path, "invalid_mermaid", "图表源码不受支持、超出预算或无法在本地渲染。"));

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
        CourseManifestPayload? manifest,
        IReadOnlyList<string>? refs,
        string path,
        IReadOnlySet<string> allowedEvidenceCitationIds,
        List<CourseValidationIssue> issues)
    {
        if (refs is not { Count: > 0 })
        {
            issues.Add(new CourseValidationIssue(path, "missing_citation", "内容必须至少包含一条可溯源引用。"));
            return;
        }

        foreach (var id in refs)
        {
            if (string.IsNullOrWhiteSpace(id) || !allowedEvidenceCitationIds.Contains(id))
            {
                issues.Add(new CourseValidationIssue(path, "unauthorized_citation", $"引用 {id} 不在本次运行已检索确认的证据集合内。"));
                continue;
            }

            // 规划尚未装配清单，只能引用本轮实际读取的编号。引用位置与摘录由宿主在装配时补齐。
            if (manifest is null) continue;
            if (!manifest.Citations.TryGetValue(id, out var citation) || citation is null)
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

    /// <summary>裁判和人工更正仅能改答案及解析。若新答案出现在旧提示中，保留争议，不连带丢弃整组题。</summary>
    internal static bool CanReplaceAnswer(ExercisePayload ex) => !ContainsEmoji(ex.Solution) &&
        (ex.Type != LearnFastDomainConstants.ExerciseTypes.ShortAnswer || !LeakingHints(ex).Any());

    private static IEnumerable<int> LeakingHints(ExercisePayload ex)
    {
        var answers = CollectShortAnswers(ex);
        for (var h = 0; h < ex.Hints.Count; ++h)
            if (answers.Any(a => a.Length >= 2 && ex.Hints[h].Contains(a, StringComparison.OrdinalIgnoreCase))) yield return h;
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
