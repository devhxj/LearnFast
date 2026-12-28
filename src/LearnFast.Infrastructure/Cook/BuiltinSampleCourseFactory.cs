using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Cook;

/// <summary>
/// 自研公有知识内置示例课程包工厂（《三角函数与单位圆》），供首次启动、无网络演示与 G7 自检复用。
/// </summary>
/// <remarks>
/// 全部内容原创自编，不含任何第三方受版权保护教材或外部项目素材；
/// 覆盖一期全部 8 种内容块与全部 6 种练习题型，且每条引用均命中内置 <c>topic_seed</c> 原文摘录并通过 <see cref="ICourseValidator"/>。
/// </remarks>
public static class BuiltinSampleCourseFactory
{
    public const string SampleCourseId = "sample-trig-01";
    public const string SampleSourceId = "s-seed-trig";

    public static (CourseManifestPayload Manifest, IReadOnlyList<TopicFilePayload> Topics, SourceManifestPayload SeedSource, IReadOnlySet<string> AllowedCitations) Create()
    {
        const string seedText =
            "参考角定义为角的终边与 x 轴所夹的锐角（不超过 90°）。例如 150° 位于第二象限，其参考角为 180° - 150° = 30°。\n\n"
            + "单位圆圆心在原点、半径为 1。角 θ 的终边与单位圆交点坐标为 (cos θ, sin θ)，满足恒等式 sin²θ + cos²θ = 1。\n\n"
            + "正弦函数在第一、二象限为正，在第三、四象限为负；余弦函数在第一、四象限为正。";

        var seedHash = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(seedText)))}";
        var seedSource = new SourceManifestPayload
        {
            SourceId = SampleSourceId,
            Title = "三角函数与单位圆（内置种子资料）",
            SourceKind = LearnFastDomainConstants.SourceKinds.TopicSeed,
            TrustLevel = "user",
            RawSha256 = seedHash,
            ConfirmedRawSha256 = seedHash,
            Pages =
            [
                new SourcePagePayload
                {
                    PageNumber = 1,
                    Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed,
                    Text = seedText
                }
            ]
        };

        var citations = new Dictionary<string, CitationPayload>(StringComparer.Ordinal)
        {
            ["cit_ref"] = new()
            {
                SourceId = SampleSourceId,
                Locator = new SourceLocatorPayload { Kind = "page", Page = 1 },
                Quote = "参考角定义为角的终边与 x 轴所夹的锐角（不超过 90°）。"
            },
            ["cit_unit"] = new()
            {
                SourceId = SampleSourceId,
                Locator = new SourceLocatorPayload { Kind = "page", Page = 1 },
                Quote = "单位圆圆心在原点、半径为 1。角 θ 的终边与单位圆交点坐标为 (cos θ, sin θ)，满足恒等式 sin²θ + cos²θ = 1。"
            },
            ["cit_sign"] = new()
            {
                SourceId = SampleSourceId,
                Locator = new SourceLocatorPayload { Kind = "page", Page = 1 },
                Quote = "正弦函数在第一、二象限为正，在第三、四象限为负；余弦函数在第一、四象限为正。"
            }
        };

        var manifest = new CourseManifestPayload
        {
            Id = SampleCourseId,
            Title = "三角函数与单位圆",
            Language = "zh-Hans",
            Origin = LearnFastDomainConstants.CourseOrigins.Local,
            ExamDate = "2027-06-07",
            Topics =
            [
                new TopicSummaryPayload
                {
                    Id = "t01", Title = "参考角与象限符号", Weight = 3, EstimatedMinutes = 20,
                    Status = LearnFastDomainConstants.TopicStatuses.Ready, File = "topics/t01.json"
                },
                new TopicSummaryPayload
                {
                    Id = "t02", Title = "单位圆与基本恒等式", Weight = 4, EstimatedMinutes = 25,
                    PrereqTopicIds = ["t01"],
                    Status = LearnFastDomainConstants.TopicStatuses.Ready, File = "topics/t02.json"
                }
            ],
            Citations = citations,
            Glossary =
            [
                new GlossaryEntryPayload("参考角", "角终边与 x 轴所夹的锐角，范围在 0° 至 90°。"),
                new GlossaryEntryPayload("单位圆", "圆心在原点且半径为 1 的圆，用于直观定义正弦与余弦。")
            ],
            FormulaSheet =
            [
                new FormulaSheetEntryPayload("f01", "第二象限参考角", @"\theta_r = 180^\circ - \theta", "适用于 90° < θ < 180°", ["cit_ref"]),
                new FormulaSheetEntryPayload("f02", "毕达哥拉斯恒等式", @"\sin^2\theta + \cos^2\theta = 1", "对任意实数 θ 成立", ["cit_unit"])
            ],
            ExamTemplates =
            [
                new ExamTemplatePayload
                {
                    Id = "exam-sample",
                    Title = "基础小测（20 分钟）",
                    DurationMinutes = 20,
                    Sections =
                    [
                        new ExamSectionBlueprintPayload("参考角", ["t01"], 3, 10),
                        new ExamSectionBlueprintPayload("恒等式", ["t02"], 3, 10)
                    ]
                }
            ]
        };

        var topic1 = new TopicFilePayload
        {
            TopicId = "t01",
            Templates =
            [
                new ExerciseTemplatePayload
                {
                    Id = "reference_angle", TopicId = "t01", Pattern = "求第二象限角 {{angle}}° 的参考角（用度数作答）。",
                    Parameters = new() { ["angle"] = new() { Min = 91, Max = 179 } },
                    AnswerExpression = "180 - angle", DefaultSeed = 1, Difficulty = 2, Tolerance = 0, Refs = ["cit_ref"]
                }
            ],
            Lessons =
            [
                new LessonPayload
                {
                    Id = "l01",
                    Title = "认识参考角",
                    Steps =
                    [
                        [
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Heading, Text = "什么是参考角" },
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Markdown = "任意角的参考角是它的终边与 **x 轴**所夹的锐角。", Refs = ["cit_ref"] },
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Callout, Variant = "pitfall", Title = "常见易错", Markdown = "参考角总是相对于 x 轴，而不是 y 轴。", Refs = ["cit_ref"] }
                        ],
                        [
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.Ask, Kind = "single_choice",
                                Prompt = "先猜一猜：150° 的参考角是多少？",
                                Options = ["30°", "60°", "150°"],
                                Answer = ParseClonedJson("0"),
                                Diagnosis = new() { ["1"] = "把参考角与余角混淆了。" },
                                Refs = ["cit_ref"]
                            }
                        ],
                        [
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Formula, Latex = @"\theta_r = 180^\circ - \theta", SpokenText = "参考角等于一百八十度减去 theta", Refs = ["cit_ref"] },
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.Film, Kind = LearnFastDomainConstants.AssetSourceKinds.Builtin,
                                Variant = "unit_circle", Title = "参考角旋转演示", Refs = ["cit_ref"],
                                Scenes =
                                [
                                    new FilmScenePayload { Title = "画出单位圆", Focus = "circle", Caption = "先在原点画一个半径为 1 的圆。", Action = LearnFastDomainConstants.FilmActions.Grow },
                                    new FilmScenePayload { Title = "旋转终边", Focus = "ray", Caption = "将终边逆时针旋转至 150°。", Action = LearnFastDomainConstants.FilmActions.Spin, RotationDegrees = 150 },
                                    new FilmScenePayload { Title = "读出锐角", Focus = "arc", Caption = "终边与负 x 轴夹角即为 30°。", Action = LearnFastDomainConstants.FilmActions.Glow }
                                ]
                            }
                        ]
                    ],
                    ExerciseIds = ["e01", "e02", "e03"],
                    CardIds = ["k01"]
                }
            ],
            Exercises =
            [
                new ExercisePayload
                {
                    Id = "e01", Type = LearnFastDomainConstants.ExerciseTypes.SingleChoice, TopicId = "t01", Difficulty = 1,
                    Prompt = "150° 的参考角是多少？", Options = ["30°", "60°", "90°", "150°"],
                    Answer = ParseClonedJson("0"),
                    Diagnosis = new() { ["1"] = "误用了 90° 减去锐角。" },
                    Hints = ["150° 位于第二象限。", "计算 180° 减去 150°。"],
                    Solution = "第二象限参考角为 180° - 150° = 30°。", Refs = ["cit_ref"],
                    Review = new ExerciseReviewPayload { Status = "verified" }
                },
                new ExercisePayload
                {
                    Id = "e02", Type = LearnFastDomainConstants.ExerciseTypes.MultiChoice, TopicId = "t01", Difficulty = 2,
                    Prompt = "以下哪些象限中正弦值为正？", Options = ["第一象限", "第二象限", "第三象限", "第四象限"],
                    Answer = ParseClonedJson("[0,1]"),
                    Hints = ["正弦对应单位圆纵坐标 y。", "看上半平面。"],
                    Solution = "第一、二象限纵坐标为正，因此 sin θ > 0。", Refs = ["cit_sign"],
                    Review = new ExerciseReviewPayload { Status = "verified" }
                },
                new ExercisePayload
                {
                    Id = "e03", Type = LearnFastDomainConstants.ExerciseTypes.TrueFalse, TopicId = "t01", Difficulty = 1,
                    Prompt = "判断：参考角总是与 y 轴形成的夹角。",
                    Answer = ParseClonedJson("false"),
                    Hints = ["回忆定义中的坐标轴。"],
                    Solution = "参考角始终与 x 轴形成夹角。", Refs = ["cit_ref"],
                    Review = new ExerciseReviewPayload { Status = "verified" }
                }
            ],
            Cards =
            [
                new CardPayload { Id = "k01", TopicId = "t01", Front = "参考角的定义", Back = "终边与 x 轴所夹的锐角（≤ 90°）。", Refs = ["cit_ref"] }
            ]
        };

        var topic2 = new TopicFilePayload
        {
            TopicId = "t02",
            Lessons =
            [
                new LessonPayload
                {
                    Id = "l02",
                    Title = "单位圆与恒等式",
                    Steps =
                    [
                        [
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Heading, Text = "单位圆坐标" },
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Markdown = "在半径为 1 的单位圆上，交点坐标即为 $(\\cos\\theta, \\sin\\theta)$。", Refs = ["cit_unit"] },
                            new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Diagram, Kind = LearnFastDomainConstants.AssetSourceKinds.Builtin, Variant = "unit_circle", Title = "单位圆与直角三角形", Refs = ["cit_unit"] },
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.FunctionPlot, Expressions = ["a*sin(x)", "cos(x)"],
                                XRange = [-Math.PI, Math.PI], YRange = [-2.1, 2.1], Parameters = [new("a", 0, 2, 1, 0.1)],
                                Title = "正弦振幅与余弦曲线", Refs = ["cit_unit"]
                            },
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.Diagram, Kind = LearnFastDomainConstants.AssetSourceKinds.Mermaid,
                                Mermaid = "flowchart TD\n  A[单位圆上的点] --> B[横坐标为余弦]\n  A --> C[纵坐标为正弦]",
                                Title = "单位圆坐标关系", Refs = ["cit_unit"]
                            }
                        ]
                    ],
                    ExerciseIds = ["e04", "e05", "e06"],
                    CardIds = ["k02"]
                }
            ],
            Exercises =
            [
                new ExercisePayload
                {
                    Id = "e04", Type = LearnFastDomainConstants.ExerciseTypes.ShortAnswer, TopicId = "t02", Difficulty = 2,
                    Prompt = "圆心在原点、半径为 1 的圆用英语怎么说？",
                    Answer = ParseClonedJson("\"unit circle\""),
                    AcceptedAnswers = ["unit circle"],
                    Hints = ["由两个英文单词组成。", "意思是“单位”的圆。"],
                    Solution = "半径为 1 且圆心在原点的圆称为 unit circle。", Refs = ["cit_unit"],
                    Review = new ExerciseReviewPayload { Status = "verified" }
                },
                new ExercisePayload
                {
                    Id = "e05", Type = LearnFastDomainConstants.ExerciseTypes.Numeric, TopicId = "t02", Difficulty = 1,
                    Prompt = "单位圆的半径长度是多少？",
                    Answer = ParseClonedJson("1"),
                    Tolerance = 0.001, IsApproximateData = false,
                    Hints = ["直接查看定义。"],
                    Solution = "单位圆半径为 1。", Refs = ["cit_unit"],
                    Review = new ExerciseReviewPayload { Status = "verified" }
                },
                new ExercisePayload
                {
                    Id = "e06", Type = LearnFastDomainConstants.ExerciseTypes.Expression, TopicId = "t02", Difficulty = 2,
                    Prompt = "写出与 sin(x)^2 + cos(x)^2 恒等的简化表达式。",
                    Answer = ParseClonedJson("\"1\""),
                    Variables = ["x"],
                    Hints = ["利用单位圆方程 x^2 + y^2 = 1。"],
                    Solution = "由毕达哥拉斯恒等式可得 sin(x)^2 + cos(x)^2 = 1。", Refs = ["cit_unit"],
                    Review = new ExerciseReviewPayload { Status = "verified" }
                }
            ],
            Cards =
            [
                new CardPayload
                {
                    Id = "k02", TopicId = "t02", Front = "毕达哥拉斯三角恒等式", Back = "sin²θ + cos²θ = 1", Refs = ["cit_unit"],
                    Cloze = [new("单位圆上，横坐标是 "), new("cos θ", true), new("，纵坐标是 "), new("sin θ", true), new("。")],
                    BackMedia = new(Latex: @"\sin^2\theta+\cos^2\theta=1")
                }
            ]
        };

        var allowed = new HashSet<string>(citations.Keys, StringComparer.Ordinal);
        return (manifest, [topic1, topic2], seedSource, allowed);
    }

    public static async Task SaveIntoRepositoryAsync(ICourseRepository repository, CancellationToken cancellationToken = default)
    {
        var (manifest, topics, seedSource, _) = Create();
        await repository.SaveSourceAsync(manifest.Id, seedSource, cancellationToken).ConfigureAwait(false);
        await repository.SaveManifestAsync(manifest, expectedBaselineHash: null, cancellationToken).ConfigureAwait(false);
        foreach (var topic in topics)
        {
            await repository.SaveTopicAsync(manifest.Id, topic, expectedBaselineHash: null, cancellationToken).ConfigureAwait(false);
        }
    }

    private static JsonElement ParseClonedJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
