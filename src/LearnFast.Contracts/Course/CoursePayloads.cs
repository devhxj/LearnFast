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
    public Dictionary<string, string>? Diagnosis { get; init; }
    public IReadOnlyList<string> Refs { get; init; } = [];
    public string? Expression { get; init; }
    public double? XMin { get; init; }
    public double? XMax { get; init; }
    public IReadOnlyList<DiagramPartPayload>? Primitives { get; init; }
    public IReadOnlyList<FilmScenePayload>? Scenes { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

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
    public IReadOnlyList<RubricCriterionPayload>? RubricCriteria { get; init; }
    public IReadOnlyList<DiagramLabelTargetPayload>? LabelTargets { get; init; }
    public IReadOnlyList<double>? PredictionSamplePoints { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>开放题评分细则单条维度（二期 M2.3）。</summary>
public sealed record RubricCriterionPayload(string Id, string Title, double MaxPoints, string? Description = null);

/// <summary>图上标注题目标锚点（绑定封闭绘图原语的 <c>part_id</c>，二期 M2.3）。</summary>
public sealed record DiagramLabelTargetPayload(string PartId, string Label);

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
    public required string TopicId { get; init; }
    public IReadOnlyList<string> Refs { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>二期参数化练习模板（固定种子确定性生成，不调用模型）。</summary>
public sealed record ExerciseTemplatePayload
{
    public required string Id { get; init; }
    public required string TopicId { get; init; }
    public required string Pattern { get; init; }
    public int DefaultSeed { get; init; }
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
    public required SourceLocatorPayload Locator { get; init; }
    public string? Quote { get; init; }
}

/// <summary>资料内具体定位（页码、幻灯片、时间区间或网页锚点）。</summary>
public sealed record SourceLocatorPayload
{
    public required string Kind { get; init; }
    public int? Page { get; init; }
    public int? Slide { get; init; }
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
}

/// <summary>模拟考分节蓝图。</summary>
public sealed record ExamSectionBlueprintPayload(string Title, IReadOnlyList<string> TopicIds, int QuestionCount, int PointsPerQuestion);
