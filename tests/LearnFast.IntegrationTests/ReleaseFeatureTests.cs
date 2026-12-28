using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class ReleaseFeatureTests
{
    [Fact]
    public async Task ImportedCardsAreReviewableWithLocalReferencesAfterReopen()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-deck-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var importer = new FlashcardImportService(runtime.CourseRepository, runtime.Grading);
            var (manifest, count) = await importer.ImportAsync("卡组", "front,back,topic,refs\n温度,temperature,../topic,fake\n湿度,humidity,A,unknown", ct);
            Assert.Equal(2, count);
            Assert.Equal("external", manifest.Origin);
            Assert.DoesNotContain("fake", manifest.Citations.Keys);
            var reopened = await CourseWorkspace.OpenAsync(runtime, manifest.Id, DateTimeOffset.UtcNow);
            Assert.Equal(2, reopened.Review.CardCatalog.Count);
            Assert.NotNull(reopened.Review.CurrentCard);
            foreach (var card in reopened.Review.CardCatalog.Values)
                Assert.Contains(card.Back, manifest.Citations[Assert.Single(card.Refs)].Quote, StringComparison.Ordinal);
            await Assert.ThrowsAsync<InvalidDataException>(() => importer.ImportAsync("bad", "front,back\na,", ct));
            Assert.Single(runtime.CourseRepository.ListCourseIds());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ResumingAnExamPreservesQuestionWeightsAndHistoricalResults()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var template = manifest.ExamTemplates[0];
        var pool = topics.SelectMany(t => t.Exercises).ToList();
        var session = ExamSessionState.CreateFromTemplate("ex", manifest.Id, template, pool);
        var exam = new ExamSessionState(session.Instance, session.Exercises);
        var single = pool.First(e => e.Type == LearnFastDomainConstants.ExerciseTypes.SingleChoice);
        exam.SetDraftAnswer(single.Id, single.Answer!.Value.ToString());
        var report = exam.Submit(new GradingEngine());
        Assert.Equal(template.Sections.Sum(s => s.QuestionCount * s.PointsPerQuestion), report.MaxScore);
        Assert.Equal(template.Sections.First(s => s.TopicIds.Contains(single.TopicId)).PointsPerQuestion, report.TotalScore);
        var restored = new ExamSessionState(exam.Instance, new Dictionary<string, ExercisePayload>());
        Assert.Equal(report.Items, restored.Submit(new GradingEngine()).Items);
    }

    [Fact]
    public void LessonDataSelectsFunctionsAndClosedDrawingPrimitives()
    {
        var graph = new ContentBlockPayload { Type = "function_plot", Expression = "x^2", XMin = -2, XMax = 3 };
        Assert.True(LessonContent.ValidPlot(graph));
        Assert.False(LessonContent.ValidPlot(graph with { XMax = -2 }));
        Assert.False(LessonContent.ValidPlot(graph with { Expression = "?" }));
        var diagram = new ContentBlockPayload { Type = "diagram", Kind = "primitives", Primitives = [new("line", [0, 0, 5, 7], "a")] };
        Assert.Equal("a", Assert.Single(LessonContent.ResolveDiagram(diagram)!.Primitives).PartId);
        Assert.Null(LessonContent.ResolveDiagram(diagram with { Primitives = [new("line", [1, 2, 3])] }));
        Assert.Null(LessonContent.ResolveDiagram(diagram with { Primitives = [new("circle", [0, 0, -4])] }));
    }

    [Fact]
    public async Task WrittenAnswersAreFrozenUntilRubricGradingSurvivesReopen()
    {
        var ct = TestContext.Current.CancellationToken;
        var ex = new ExercisePayload
        {
            Id = "e1", TopicId = "t1", Type = LearnFastDomainConstants.ExerciseTypes.OpenEnded, Prompt = "解释",
            RubricCriteria = [new("proof", "论证", 4), new("example", "举例", 2)]
        };
        var card = new ExerciseCardState(ex, new GradingEngine()) { InputText = "我的作答" };
        card.RubricInputs["proof"] = "4";
        Assert.Null(card.ReadSelfAssessment());
        card.RubricInputs["example"] = "3";
        Assert.Null(card.ReadSelfAssessment());
        card.RubricInputs["example"] = "1";
        var grade = LearnFast.Infrastructure.Grading.OpenEndedGradingService.CreateSelfGraded(ex, card.ReadSelfAssessment()!);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Partial, card.ApplyRubric(grade).Outcome);
        Assert.Equal(1, card.AttemptsUsed);
        var exam = ExamSessionState.CreateFromTemplate("ex", "course", new ExamTemplatePayload
            { Id = "t", Title = "test", Sections = [new("s", ["t1"], 1, 12)] }, [ex]);
        exam.SetDraftAnswer(ex.Id, card.InputText);
        Assert.True(exam.BeginAssessment());
        var restored = new ExamSessionState(exam.Instance, exam.Exercises);
        restored.SetDraftAnswer(ex.Id, "修改");
        Assert.Equal(card.InputText, restored.Instance.DraftAnswers[ex.Id]);
        Assert.Throws<InvalidOperationException>(() => restored.Submit(new GradingEngine()));
        restored.ScoreRubric(ex.Id, grade);
        Assert.False(restored.BeginAssessment());
        Assert.Equal(10, restored.Submit(new GradingEngine()).TotalScore);
        var grader = new LearnFast.Infrastructure.Grading.OpenEndedGradingService(() =>
            new LearnFast.Infrastructure.Llm.FakeChatClient([LearnFast.Infrastructure.Llm.FakeChatTurn.Text("{}")]));
        await Assert.ThrowsAsync<InvalidDataException>(() => grader.GradeAsync(ex, "example", cancellationToken: ct));
    }

    [Fact]
    public void InteractiveSchoolLoginIsLimitedToTheSelectedPlatformAndOrigin()
    {
        const string origin = "https://courses.example.org";
        bool Allowed(string platform, string method, string path) =>
            LearnFast.Core.Security.LmsActionSafetyClassifier.AllowsBrowserRequest(platform, method, origin + path, origin);
        Assert.True(Allowed("moodle", "POST", "/login/index.php"));
        Assert.True(Allowed("canvas", "POST", "/login/canvas"));
        Assert.False(Allowed("canvas", "POST", "/login/index.php"));
        Assert.False(Allowed("canvas", "POST", "/login/canvas/submit"));
        Assert.False(Allowed("moodle", "GET", "/mod/quiz/attempt.php"));
        Assert.False(Allowed("moodle", "GET", ".net/lesson.pdf"));
        Assert.True(Allowed("moodle", "GET", "/course/lesson.pdf"));
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockMutating,
            LearnFast.Core.Security.LmsActionSafetyClassifier.Classify("POST", origin + "/login/index.php", origin).Verdict);
    }

    [Fact]
    public void FloatingPointWaveMixesChannelsBeforeClippingAndSupportsOddReads()
    {
        using var wave = FloatWave(2, [1.5f, -.5f, -1, -1, 1, 1, .25f, -.25f]);
        Assert.Equal(4d / 16000, WavePcmReader.DurationSeconds(wave));
        Assert.Equal(0, wave.Position);
        using var pcm = WavePcmReader.Open(wave);
        var samples = new List<byte>();
        while (pcm.ReadByte() is var value && value >= 0) samples.Add((byte)value);
        Assert.Equal(new byte[] { 0, 64, 0, 128, 255, 127, 0, 0 }, samples);
        Assert.Equal(wave.Length - 8, wave.Position);
    }

    [Fact]
    public void FloatingPointWaveRejectsNonFiniteSamplesAndInconsistentFormat()
    {
        using var wave = FloatWave(1, [-.25f, float.NaN]);
        using var pcm = WavePcmReader.Open(wave);
        var sample = new byte[2];
        pcm.ReadExactly(sample);
        Assert.Equal(-8192, System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(sample));
        Assert.Throws<InvalidDataException>(() => pcm.ReadByte());

        // 同样的 32 位样本改成整数编码，不能当 IEEE 浮点数解释。
        wave.Position = 20;
        wave.WriteByte(1);
        wave.Position = 0;
        Assert.Null(WavePcmReader.DurationSeconds(wave));
        Assert.Throws<InvalidDataException>(() => WavePcmReader.Open(wave));
    }

    private static MemoryStream FloatWave(short channels, float[] values)
    {
        var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(58 + values.Length * sizeof(float));
        writer.Write("WAVEfmt "u8);
        writer.Write(18);
        writer.Write((short)3);
        writer.Write(channels);
        writer.Write(16000);
        writer.Write(16000 * channels * sizeof(float));
        writer.Write((short)(channels * sizeof(float)));
        writer.Write((short)32);
        writer.Write((short)0);
        writer.Write("fact"u8);
        writer.Write(4);
        writer.Write(values.Length / channels);
        writer.Write("data"u8);
        writer.Write(values.Length * sizeof(float));
        foreach (var value in values) writer.Write(value);
        writer.Write("JUNK"u8);
        writer.Write(0);
        wave.Position = 0;
        return wave;
    }

    [Fact]
    public void WaveInputHonorsStereoRateAndDataBoundary()
    {
        using var wave = new MemoryStream();
        using var writer = new BinaryWriter(wave);
        writer.Write("RIFF"u8);
        writer.Write(60);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)2);
        writer.Write(32000);
        writer.Write(128000);
        writer.Write((short)4);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(16);
        foreach (short value in new short[] { 5, 1, 4, 4, -4, -6, 300, 0 }) writer.Write(value);
        writer.Write("JUNK"u8);
        writer.Write(0);
        var last = wave.Position;
        Assert.Equal(4d / 32000, WavePcmReader.DurationSeconds(wave));
        Assert.Equal(last, wave.Position);
        wave.Position = 0;
        using var pcm = WavePcmReader.Open(wave);
        using var result = new MemoryStream();
        pcm.CopyTo(result);
        Assert.Equal(new byte[] { 3, 0, 251, 255 }, result.ToArray());
        wave.SetLength(55);
        wave.Position = 0;
        Assert.Null(WavePcmReader.DurationSeconds(wave));
        Assert.Throws<InvalidDataException>(() => WavePcmReader.Open(wave));
    }
}
