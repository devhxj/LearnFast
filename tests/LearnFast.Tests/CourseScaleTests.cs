using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using Xunit;
using Blocks = LearnFast.Contracts.LearnFastDomainConstants.BlockTypes;

namespace LearnFast.Tests;

public sealed class CourseScaleTests
{
    private readonly CourseValidator _validator = new(new GradingEngine());
    private readonly HashSet<string> _evidence = ["page"];
    private readonly CourseManifestPayload _manifest = new()
    {
        Id = "course", Title = "course", Citations = new()
        {
            ["page"] = new() { SourceId = "source", Locator = new() { Kind = "page", Page = 1 }, Quote = "text" }
        }
    };

    [Theory]
    [InlineData("compact", 3, 6, 1, 2, 6, 12, 1, 5, 8, 4, 8, 25)]
    [InlineData("standard", 6, 12, 1, 3, 10, 18, 2, 8, 14, 8, 14, 40)]
    [InlineData("deep", 10, 20, 2, 4, 14, 24, 3, 14, 24, 12, 20, 60)]
    public void QuotasApplyToIndividualDraftsAndAssemblyButNotLegacyPacks(string tier,
        int topics, int maxTopics, int lessons, int maxLessons, int blocks, int maxBlocks, int visuals,
        int exercises, int maxExercises, int cards, int maxCards, int iterations)
    {
        var scale = CourseScaleProfile.Resolve(tier);
        Assert.Equal(new CourseScaleProfile(tier, new(topics, maxTopics), new(lessons, maxLessons),
            new(blocks, maxBlocks), visuals, new(exercises, maxExercises), new(cards, maxCards), iterations,
            scale.MinutesPerTopic, scale.TokensPerTopic), scale);

        var outline = new CookOutlinePayload
        {
            CourseTitle = "test",
            Topics = Enumerable.Range(0, topics).Select(i => Topic($"t{i}")).ToArray()
        };
        Assert.True(_validator.ValidateOutline(outline, _evidence, scale).IsValid);
        var small = outline with { Topics = [outline.Topics[0]] };
        Assert.False(_validator.ValidateOutline(small, _evidence, scale).IsValid);
        Assert.True(_validator.ValidateOutline(small, _evidence, scale, editedByUser: true).IsValid);
        var large = outline with { Topics = Enumerable.Range(0, maxTopics + 1).Select(i => Topic($"t{i}")).ToArray() };
        Assert.False(_validator.ValidateOutline(large, _evidence, scale, editedByUser: true).IsValid);

        CourseValidationResult Check(TopicFilePayload draft, DraftPart part = DraftPart.Lesson) =>
            _validator.ValidateDraft(_manifest, draft, _evidence, part, scale);
        var complete = Content(lessons, blocks, visuals);
        Assert.True(Check(complete).IsValid);
        Assert.True(Check(Content(maxLessons, maxBlocks, visuals)).IsValid);
        Assert.Contains(Check(Content(lessons, blocks - 1, visuals)).Issues, i => i.Code == "block_count_out_of_range");
        Assert.Contains(Check(Content(lessons, maxBlocks + 1, visuals)).Issues, i => i.Code == "block_count_out_of_range");
        Assert.Contains(Check(Content(maxLessons + 1, blocks, visuals)).Issues, i => i.Code == "lesson_count_out_of_range");
        Assert.Contains(Check(Content(lessons, blocks, visuals - 1)).Issues, i => i.Code == "too_few_visuals");
        Assert.Contains(Check(complete, DraftPart.Exercises).Issues, i => i.Code == "exercise_count_out_of_range");
        Assert.Contains(Check(complete, DraftPart.Cards).Issues, i => i.Code == "card_count_out_of_range");

        var legacy = new TopicFilePayload
        {
            TopicId = "t",
            Cards = [new CardPayload { Id = "c", TopicId = "t", Front = "front", Back = "back", Refs = ["page"] }],
            Exercises = [new ExercisePayload { Id = "e", Type = LearnFastDomainConstants.ExerciseTypes.Numeric, TopicId = "t",
                Prompt = "2+2", Answer = System.Text.Json.JsonDocument.Parse("4").RootElement.Clone(), Refs = ["page"] }]
        };
        Assert.True(_validator.ValidateTopic(_manifest, legacy, _evidence).IsValid);
        var result = _validator.ValidateNextTopic(_manifest, legacy, _evidence, null, scale: scale);
        Assert.Contains(result.Issues, i => i.Code == "exercise_count_out_of_range");
        Assert.Contains(result.Issues, i => i.Code == "card_count_out_of_range");
        Assert.Contains(result.Issues, i => i.Code == "lesson_count_out_of_range");
    }

    [Fact]
    public void GeneratedFilmsNeedRenderableArtAndActionsAndLessonsMustLinkToRealExercisesAndCards()
    {
        var baseline = Content(1, 6, 1);
        var film = new ContentBlockPayload
        {
            Type = Blocks.Film, Kind = "builtin", Variant = "unit_circle", Refs = ["page"],
            Scenes = [new() { Title = "A", Focus = "circle", Caption = "Start", Action = "grow" },
                new() { Title = "B", Focus = "ray", Caption = "Next", Action = "still" }]
        };
        var lesson = baseline.Lessons[0];
        CourseValidationResult Check(ContentBlockPayload first)
        {
            var changed = lesson with { Steps = [[first, .. lesson.Steps[0].Skip(1)]] };
            return _validator.ValidateDraft(_manifest, baseline with { Lessons = [changed] }, _evidence,
                DraftPart.Lesson, CourseScaleProfile.Compact);
        }
        Assert.True(Check(film).IsValid);
        Assert.Contains(Check(film with { Variant = "unknown" }).Issues, i => i.Code == "invalid_film");
        Assert.Contains(Check(film with { Scenes = [film.Scenes[0], film.Scenes[1] with { Action = "invalid" }] }).Issues,
            i => i.Code == "invalid_film");
        Assert.Contains(Check(film with { Scenes = [null!] }).Issues, i => i.Code == "invalid_topic_structure");
        var unknown = new ContentBlockPayload { Type = "future_block", Scenes = [null!], Refs = null! };
        Assert.Contains(Check(unknown).Issues, i => i.Code == "unknown_block_type");
        Assert.True(CourseValidator.IsReadableTopic(baseline with { Lessons = [lesson with { Steps = [[unknown]] }] }));
        foreach (var orphan in new[] { lesson with { ExerciseIds = ["e"] }, lesson with { CardIds = ["c"] } })
        {
            var assembly = _validator.ValidateNextTopic(_manifest, baseline with { Lessons = [orphan] }, _evidence,
                null, scale: CourseScaleProfile.Compact);
            Assert.Contains(assembly.Issues, i => i.Code == "missing_lesson_item");
        }
    }

    [Fact]
    public void OutlineChecksSourceReferencesIncludingFormulaSheetAndRejectsCyclicOrUnknownPrerequisites()
    {
        var a = Topic("a");
        var b = Topic("b") with { PrereqTopicIds = ["a"] };
        var c = Topic("c") with { PrereqTopicIds = ["b"] };
        var outline = new CookOutlinePayload
        {
            CourseTitle = "course", Topics = [c, b, a],
            FormulaSheet = [new("f", "formula", "a+b", Refs: ["page"])]
        };
        Assert.True(_validator.ValidateOutline(outline, _evidence, CourseScaleProfile.Compact).IsValid);
        void Reject(CookOutlineTopicPayload changed, string code)
        {
            var reviewed = outline with { Topics = [changed, b, c] };
            Assert.Contains(_validator.ValidateOutline(reviewed, _evidence, CourseScaleProfile.Compact).Issues, i => i.Code == code);
        }

        Reject(a with { Id = "../topic" }, "invalid_topic_id");
        Reject(a with { Id = b.Id }, "duplicate_topic_id");
        Reject(a with { Title = " " }, "invalid_topic_title");
        Reject(a with { Weight = 0 }, "invalid_topic_weight");
        Reject(a with { Weight = 11 }, "invalid_topic_weight");
        Reject(a with { EstimatedMinutes = 0 }, "invalid_topic_duration");
        Reject(a with { SourceRefs = [] }, "missing_citation");
        Reject(a with { SourceRefs = ["other"] }, "unauthorized_citation");
        Reject(a with { PrereqTopicIds = ["c"] }, "cyclic_prerequisites");
        Reject(a with { PrereqTopicIds = ["missing"] }, "invalid_prerequisite");
        var forged = outline with { FormulaSheet = [outline.FormulaSheet[0] with { Refs = ["other"] }] };
        Assert.Contains(_validator.ValidateOutline(forged, _evidence).Issues,
            i => i.Code == "unauthorized_citation" && i.Path == "$.formula_sheet[0].refs");
        Assert.Throws<ArgumentOutOfRangeException>(() => CourseScaleProfile.Resolve("unknown"));
    }

    private static CookOutlineTopicPayload Topic(string id) => new() { Id = id, Title = id, SourceRefs = ["page"] };

    private static TopicFilePayload Content(int lessons, int blocks, int visuals)
    {
        var contents = Enumerable.Range(0, blocks).Select(i => i < visuals
            ? new ContentBlockPayload { Type = Blocks.Diagram, Kind = "builtin", Variant = "unit_circle", Refs = ["page"] }
            : new ContentBlockPayload { Type = Blocks.Text, Markdown = "text", Refs = ["page"] }).ToArray();
        return new()
        {
            TopicId = "t",
            Lessons = Enumerable.Range(0, lessons).Select(i => new LessonPayload
            {
                Id = $"lesson-{i}", Title = $"lesson {i}", Steps = [contents.Where((_, k) => k % lessons == i).ToArray()]
            }).ToArray()
        };
    }
}
