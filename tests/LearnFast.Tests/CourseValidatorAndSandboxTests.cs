using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using Xunit;

namespace LearnFast.Tests;

public sealed class CourseValidatorAndSandboxTests
{
    private readonly CourseValidator _validator = new(new GradingEngine());

    [Fact]
    public void PathSandboxAllowsSubPathsAndBlocksTraversal()
    {
        var root = Path.Combine(Path.GetTempPath(), "learnfast-sandbox-test");
        var ok = PathSandbox.ResolveSafePath(root, "topics/t01.json");
        Assert.StartsWith(Path.GetFullPath(root), ok, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<InvalidOperationException>(() => PathSandbox.ResolveSafePath(root, "../secret.json"));
        Assert.Throws<InvalidOperationException>(() => PathSandbox.ResolveSafePath(root, "topics/../../secret.json"));
        Assert.Throws<InvalidOperationException>(() => PathSandbox.ResolveSafePath(root, "/etc/passwd"));
        Assert.Throws<InvalidOperationException>(() => PathSandbox.ResolveSafePath(root, "C:\\Windows\\System32\\cmd.exe"));
        Assert.Throws<ArgumentException>(() => PathSandbox.ValidateSafeIdentifier("../bad", "courseId"));
    }

    [Fact]
    public void CourseValidatorAcceptsValidTopicAndRejectsInvalidContentRules()
    {
        var manifest = new CourseManifestPayload
        {
            Id = "c01",
            Title = "三角函数",
            Citations = new()
            {
                ["c01"] = new CitationPayload
                {
                    SourceId = "s01",
                    Locator = new SourceLocatorPayload { Kind = "page", Page = 3 },
                    Quote = "150° 的参考角是 30°"
                },
                ["c_no_quote"] = new CitationPayload
                {
                    SourceId = "s01",
                    Locator = new SourceLocatorPayload { Kind = "page", Page = 4 },
                    Quote = "  "
                }
            }
        };

        var validTopic = new TopicFilePayload
        {
            TopicId = "t01",
            Lessons =
            [
                new LessonPayload
                {
                    Id = "l01", Title = "参考角",
                    Steps =
                    [
                        [new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Markdown = "参考角总是锐角。", Refs = ["c01"] }],
                        [
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.Film, Title = "旋转演示", Refs = ["c01"],
                                Scenes = [new FilmScenePayload { Title = "第一幕", Focus = "circle", Caption = "画圆" }, new FilmScenePayload { Title = "第二幕", Focus = "ray", Caption = "看锐角" }]
                            }
                        ]
                    ]
                }
            ],
            Exercises =
            [
                new ExercisePayload
                {
                    Id = "e1", Type = LearnFastDomainConstants.ExerciseTypes.Numeric, TopicId = "t01", Prompt = "150° 的参考角？",
                    Answer = JsonDocument.Parse("30").RootElement.Clone(), Tolerance = 0.01, IsApproximateData = true, Refs = ["c01"]
                }
            ],
            Cards = [new CardPayload { Id = "k1", Front = "参考角定义", Back = "终边与 x 轴所夹锐角", TopicId = "t01", Refs = ["c01"] }]
        };

        var ok = _validator.ValidateTopic(manifest, validTopic, new HashSet<string> { "c01" });
        Assert.True(ok.IsValid);

        // 负面集合：未授权引用、缺 quote、表情符号、近似题缺容差、提示泄答案、答案自检失败、动画重名标题、重复题
        var badTopic = new TopicFilePayload
        {
            TopicId = "t01",
            Lessons =
            [
                new LessonPayload
                {
                    Id = "l01", Title = "坏课 😀",
                    Steps =
                    [
                        [new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Markdown = "未授权引用", Refs = ["c_evil"] }],
                        [new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Markdown = "缺摘录", Refs = ["c_no_quote"] }],
                        [
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.Film, Title = "重名幕", Refs = ["c01"],
                                Scenes = [new FilmScenePayload { Title = "同一幕", Focus = "a", Caption = "1" }, new FilmScenePayload { Title = "同一幕", Focus = "b", Caption = "2" }]
                            }
                        ],
                        [
                            new ContentBlockPayload
                            {
                                Type = LearnFastDomainConstants.BlockTypes.Diagram, Kind = LearnFastDomainConstants.AssetSourceKinds.Svg, Refs = ["c01"],
                                ExtraFields = new() { ["svg"] = JsonDocument.Parse("\"<svg><script>alert(1)</script></svg>\"").RootElement.Clone() }
                            }
                        ]
                    ]
                }
            ],
            Exercises =
            [
                new ExercisePayload
                {
                    Id = "e1", Type = LearnFastDomainConstants.ExerciseTypes.Numeric, TopicId = "t01", Prompt = "近似值",
                    Answer = JsonDocument.Parse("3.14").RootElement.Clone(), IsApproximateData = true, Tolerance = null, Refs = ["c01"]
                },
                new ExercisePayload
                {
                    Id = "e2", Type = LearnFastDomainConstants.ExerciseTypes.ShortAnswer, TopicId = "t01", Prompt = "写出参考角定义",
                    AcceptedAnswers = ["锐角"], Hints = ["提示：它是一个锐角"], Refs = ["c01"]
                },
                new ExercisePayload
                {
                    Id = "e3", Type = LearnFastDomainConstants.ExerciseTypes.SingleChoice, TopicId = "t01", Prompt = "坏答案索引",
                    Options = ["A", "B"], Answer = JsonDocument.Parse("9").RootElement.Clone(), Refs = ["c01"]
                }
            ],
            Cards = [new CardPayload { Id = "k1", Front = "f", Back = "b", TopicId = "t01", Refs = ["c01"] }]
        };

        var dupFp = CourseValidator.ComputeExerciseFingerprint(badTopic.Exercises[0]);
        var fail = _validator.ValidateTopic(
            manifest,
            badTopic,
            new HashSet<string> { "c01", "c_no_quote" },
            new HashSet<string> { dupFp });

        Assert.False(fail.IsValid);
        Assert.Contains(fail.Issues, i => i.Code == "forbidden_emoji");
        Assert.Contains(fail.Issues, i => i.Code == "unauthorized_citation");
        Assert.Contains(fail.Issues, i => i.Code == "missing_citation_quote");
        Assert.Contains(fail.Issues, i => i.Code == "invalid_film_scenes");
        Assert.Contains(fail.Issues, i => i.Code.StartsWith("svg_", StringComparison.Ordinal));
        Assert.Contains(fail.Issues, i => i.Code == "missing_tolerance");
        Assert.Contains(fail.Issues, i => i.Code == "hint_leaks_answer");
        Assert.Contains(fail.Issues, i => i.Code == "answer_self_check_failed");
        Assert.Contains(fail.Issues, i => i.Code == "duplicate_exercise");
    }
}
