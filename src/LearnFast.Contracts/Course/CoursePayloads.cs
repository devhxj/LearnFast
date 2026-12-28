using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.Course;

/// <summary>
/// 课程包清单（<c>course.json</c>）跨层契约。
/// </summary>
/// <remarks>
/// 通过 <see cref="ExtraFields"/> 保留未来版本的未知键；若 <see cref="SchemaVersion"/> 高于当前支持版本，仓储层拒绝保存。
/// </remarks>
public sealed record CourseManifestPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Language { get; init; } = "zh-Hans";
    public string Origin { get; init; } = LearnFastDomainConstants.CourseOrigins.Local;
    public string? ExamDate { get; init; }
    /// <summary>用户选定的装饰图摘要。与正文证据引用分离，缺省使用内置水彩画。</summary>
    public string? CoverSha256 { get; init; }
    public IReadOnlyList<TopicSummaryPayload> Topics { get; init; } = [];
    public Dictionary<string, CitationPayload> Citations { get; init; } = new(StringComparer.Ordinal);
    public IReadOnlyList<GlossaryEntryPayload> Glossary { get; init; } = [];
    public IReadOnlyList<FormulaSheetEntryPayload> FormulaSheet { get; init; } = [];
    public IReadOnlyList<ExamTemplatePayload> ExamTemplates { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>课程清单中的主题索引摘要。</summary>
public sealed record TopicSummaryPayload
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public int Weight { get; init; } = 1;
    public IReadOnlyList<string> PrereqTopicIds { get; init; } = [];
    public int EstimatedMinutes { get; init; } = 30;
    public string Status { get; init; } = LearnFastDomainConstants.TopicStatuses.Empty;
    public required string File { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>单个主题文件（<c>topics/&lt;topicId&gt;.json</c>）契约。</summary>
public sealed record TopicFilePayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string TopicId { get; init; }
    public IReadOnlyList<LessonPayload> Lessons { get; init; } = [];
    public IReadOnlyList<ExercisePayload> Exercises { get; init; } = [];
    public IReadOnlyList<CardPayload> Cards { get; init; } = [];
    public IReadOnlyList<ExerciseTemplatePayload> Templates { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>一节课的内容块步骤集合。</summary>
public sealed record LessonPayload
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public IReadOnlyList<IReadOnlyList<ContentBlockPayload>> Steps { get; init; } = [];
    public IReadOnlyList<string> ExerciseIds { get; init; } = [];
    public IReadOnlyList<string> CardIds { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>
/// 课程步内内容块契约。未知 <see cref="Type"/> 通过 <see cref="ExtraFields"/> 无损保留并在界面降级占位。
/// </summary>
public sealed record ContentBlockPayload
{
    public required string Type { get; init; }
    public string? Text { get; init; }
    public string? Markdown { get; init; }
    public string? Latex { get; init; }
    public string? SpokenText { get; init; }
    public string? Title { get; init; }
    public string? Kind { get; init; }
    public string? Variant { get; init; }
    public string? Prompt { get; init; }
    public IReadOnlyList<string>? Options { get; init; }
    public JsonElement? Answer { get; init; }
    /// <summary>课内数值问答沿用练习的相对容差与单位换算规则。旧单选块不写入这些字段。</summary>
    public double? Tolerance { get; init; }
    public string? Unit { get; init; }
    public Dictionary<string, double>? UnitTable { get; init; }
    public bool? IsApproximateData { get; init; }
    public Dictionary<string, string>? Diagnosis { get; init; }
    public IReadOnlyList<string> Refs { get; init; } = [];
    public string? Expression { get; init; }
    public double? XMin { get; init; }
    public double? XMax { get; init; }
    /// <summary>多曲线与滑杆载荷。旧课程继续使用 expression、x_min、x_max，读取时统一解析为同一份坐标范围。</summary>
    public IReadOnlyList<string>? Expressions { get; init; }
    public double[]? XRange { get; init; }
    public double[]? YRange { get; init; }
    public IReadOnlyList<PlotParameterPayload>? Parameters { get; init; }
    public string? Mermaid { get; init; }
    /// <summary>指向本块 refs 中已确认的资料页，不接受文件路径或外部 URL。</summary>
    public string? ImageRef { get; init; }
    public string? Caption { get; init; }
    public IReadOnlyList<DiagramPartPayload>? Primitives { get; init; }
    public IReadOnlyList<FilmScenePayload>? Scenes { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>图像滑杆的变量、闭区间、初值和步长。实际选值是浏览状态，不改写课件。</summary>
public sealed record PlotParameterPayload(string Name, double Min, double Max, double Value, double Step);

/// <summary>封闭原语。坐标依次表示端点、包围盒或圆心和半径，多边形使用连续的 x,y 对。</summary>
public sealed record DiagramPartPayload(string Type, IReadOnlyList<double> Coordinates, string? PartId = null,
    string? Label = null, string StrokeToken = "ink", string? FillToken = null);

/// <summary>水彩动画单幕序列化载荷。</summary>
public sealed record FilmScenePayload
{
    public required string Title { get; init; }
    public required string Focus { get; init; }
    public required string Caption { get; init; }
    public string? Action { get; init; }
    /// <summary>旋转动作的终止角，按数学正方向从正 x 轴起算，默认转一整圈。</summary>
    public double? RotationDegrees { get; init; }
}

/// <summary>练习题目契约（覆盖全部 11 种受支持题型与复核状态）。</summary>
public sealed record ExercisePayload
{
    public required string Id { get; init; }
    public required string Type { get; init; }
    public required string TopicId { get; init; }
    public int Difficulty { get; init; } = 3;
    public required string Prompt { get; init; }
    public IReadOnlyList<string>? Options { get; init; }
    public JsonElement? Answer { get; init; }
    public double? Tolerance { get; init; }
    public string? Unit { get; init; }
    public Dictionary<string, double>? UnitTable { get; init; }
    public IReadOnlyList<string>? AcceptedAnswers { get; init; }
    public bool StrictLanguageRules { get; init; }
    public IReadOnlyList<string>? Variables { get; init; }
    public Dictionary<string, VariableDomainPayload>? Domain { get; init; }
    public string? RequiredForm { get; init; }
    public bool IsApproximateData { get; init; }
    public Dictionary<string, string>? Diagnosis { get; init; }
    public IReadOnlyList<string> Hints { get; init; } = [];
    public string Solution { get; init; } = string.Empty;
    public IReadOnlyList<string> Refs { get; init; } = [];
    public ExerciseReviewPayload Review { get; init; } = new();
    /// <summary>由宿主记录模板变式来源，错题快照可直接复现，模板更新后仍保留当时的题面。</summary>
    public TemplateInstancePayload? TemplateInstance { get; init; }
    public IReadOnlyList<RubricCriterionPayload>? RubricCriteria { get; init; }
    public IReadOnlyList<DiagramLabelTargetPayload>? LabelTargets { get; init; }
    /// <summary>图上标注的封闭原语。锚点的原始名称与标签不属于公开题面。</summary>
    public IReadOnlyList<DiagramPartPayload>? Primitives { get; init; }
    /// <summary>预测曲线的公开横坐标，严格递增。答案数组只存对应的纵坐标。</summary>
    public IReadOnlyList<double>? PredictionSamplePoints { get; init; }
    /// <summary>画板的公开纵轴范围。旧题未声明时仍可逐点填写任意有限数值。</summary>
    public PredictionRangePayload? PredictionYRange { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>开放题评分细则单条维度（二期 M2.3）。</summary>
public sealed record RubricCriterionPayload(string Id, string Title, double MaxPoints, string? Description = null);

/// <summary>图上标注题目标锚点（绑定封闭绘图原语的 <c>part_id</c>，二期 M2.3）。</summary>
public sealed record DiagramLabelTargetPayload(string PartId, string Label);

/// <summary>预测图的纵轴范围，两个端点都可绘制。</summary>
public sealed record PredictionRangePayload(double Min, double Max);

/// <summary>表达式题变量的采样定义域。</summary>
public sealed record VariableDomainPayload
{
    public double Min { get; init; } = -6.0;
    public double Max { get; init; } = 6.0;
    public bool IntegerOnly { get; init; }
}

/// <summary>题目独立复核状态与指纹。</summary>
public sealed record ExerciseReviewPayload
{
    public string Status { get; init; } = "pending";
    public string? Fingerprint { get; init; }
}

/// <summary>FSRS 闪卡契约。</summary>
public sealed record CardPayload
{
    public required string Id { get; init; }
    public required string Front { get; init; }
    public required string Back { get; init; }
    /// <summary>题干后显示的填空句，按片段顺序揭示隐藏的内容。普通卡省略。</summary>
    public IReadOnlyList<ClozePartPayload>? Cloze { get; init; }
    public CardMediaPayload? FrontMedia { get; init; }
    public CardMediaPayload? BackMedia { get; init; }
    public required string TopicId { get; init; }
    public IReadOnlyList<string> Refs { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>片段直接存放原文。重复词、组合字符和多语言句子均不依赖字符下标或标记解析。</summary>
public sealed record ClozePartPayload(string Text, bool Hidden = false);

/// <summary>正反面均可附公式和资料页图。ImageRef 是本卡 Refs 内的编号，模型不可提交文件路径。</summary>
public sealed record CardMediaPayload(string? Latex = null, string? ImageRef = null);

/// <summary>实际取样使用的模板编号与种子。</summary>
public sealed record TemplateInstancePayload(string TemplateId, int Seed);

/// <summary>二期参数化练习模板（固定种子确定性生成，不调用模型）。只有附本次证据的模板才能生成可练习的变式。</summary>
public sealed record ExerciseTemplatePayload
{
    public required string Id { get; init; }
    public required string TopicId { get; init; }
    public required string Pattern { get; init; }
    public int DefaultSeed { get; init; }
    public int Difficulty { get; init; } = 3;
    public IReadOnlyList<string> Refs { get; init; } = [];
    public string? ExerciseType { get; init; }
    public string? AnswerExpression { get; init; }
    public double? Tolerance { get; init; }
    public string? Unit { get; init; }
    public Dictionary<string, TemplateParameterSpecPayload>? Parameters { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>模板占位符取值规则（整数区间或离散选项）。</summary>
public sealed record TemplateParameterSpecPayload
{
    public int? Min { get; init; }
    public int? Max { get; init; }
    public IReadOnlyList<string>? Choices { get; init; }
}

/// <summary>可溯源引用定位契约。</summary>
public sealed record CitationPayload
{
    public required string SourceId { get; init; }
    /// <summary>由宿主按确认页写入。精简分享包没有原件，也须能区分基于大纲的推演与讲义摘录。</summary>
    public string? SourceKind { get; init; }
    public required SourceLocatorPayload Locator { get; init; }
    public string? Quote { get; init; }
}

/// <summary>资料内具体定位（页码、幻灯片、时间区间或网页锚点）。</summary>
public sealed record SourceLocatorPayload
{
    public required string Kind { get; init; }
    public int? Page { get; init; }
    public int? Slide { get; init; }
    /// <summary>时间片在原资料内的稳定编号。旧包缺少该字段时按完整起止时间定位。</summary>
    public int? Segment { get; init; }
    public double? Start { get; init; }
    public double? End { get; init; }
    public string? Url { get; init; }
    public string? Anchor { get; init; }
    public double[]? Box { get; init; }
}

/// <summary>课程术语表条目（供本地语音识别热词与纠偏复用）。</summary>
public sealed record GlossaryEntryPayload(string Term, string Definition, IReadOnlyList<string>? Aliases = null);

/// <summary>核心公式表条目（供学习速查与考前收口使用）。</summary>
public sealed record FormulaSheetEntryPayload(string Id, string Title, string Latex, string? Note = null, IReadOnlyList<string>? Refs = null);

/// <summary>模拟考结构模板。</summary>
public sealed record ExamTemplatePayload
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public int DurationMinutes { get; init; } = 60;
    public IReadOnlyList<ExamSectionBlueprintPayload> Sections { get; init; } = [];
    /// <summary>由样卷提取的模板须给出当次已读的样卷页引用。内置模板和旧版课程可缺省。</summary>
    public IReadOnlyList<string> SourceRefs { get; init; } = [];
}

/// <summary>模拟考分节蓝图。空主题范围表示全课，未指定题型表示可混合抽题。</summary>
public sealed record ExamSectionBlueprintPayload(string Title, IReadOnlyList<string> TopicIds, int QuestionCount, int PointsPerQuestion,
    string? ExerciseType = null);
