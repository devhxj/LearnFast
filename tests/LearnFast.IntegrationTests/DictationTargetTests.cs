using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Speech;
using Xunit;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

/// <summary>通过桌面实际使用的口述绑定投递最终文本，不依赖麦克风或识别模型。</summary>
public sealed class DictationTargetTests
{
    private static readonly HotwordCorrectionResult Spoken = new("甲", "乙", [("甲", "乙")]);
    private static DictationTarget Capture(MainPage page) => Assert.IsType<DictationTarget>(page.CaptureDictationTarget());

    private static MainPage MakeReview()
    {
        var source = new SourceManifestPayload
        {
            SourceId = "s", SourceKind = Kinds.Image, Title = "Board", RawSha256 = "raw",
            Pages =
            [
                new()
                {
                    PageNumber = 1, Status = Status.Confirmed, Text = "a\nb", ImagePath = "pages/p.png",
                    Lines = [new("a", [0, 0, 1, .1], .95), new("b", [0, .1, 1, .1], .3)],
                    FormulaRegions = [new("f", [0, .2, 1, .1], "x")],
                    FigureRegions = [new("c", [0, .3, 1, .1], Caption: "fig")]
                },
                new() { PageNumber = 2, Status = Status.PendingOcr },
                new() { PageNumber = 3, Status = Status.Failed }
            ]
        };
        return new MainPage { InitialTab = MainPage.TabIngestReview, IngestState = new([source]) };
    }

    [Fact]
    public void DictationUsesSelectedLineFormulaCaptionOrExplicitWholePageAndUndoPreservesPrefix()
    {
        var page = MakeReview();
        var review = page.IngestState!;
        var target = Capture(page);
        Assert.Equal(new ReviewRegionKey(ReviewRegionKind.Line, 1), review.SelectedRegion);
        Assert.True(target.TryAppend(Spoken));
        Assert.False(target.TryAppend(Spoken));
        Assert.Equal("a\nb乙", review.SelectedPage!.Text);
        Assert.True(review.SelectedPage.Lines[1].EditedByUser);
        Assert.False(review.SelectedPage.Lines[0].EditedByUser);
        Assert.False(review.CanEnterPlanning());
        Assert.True(target.TryUndoCorrection());
        Assert.False(target.TryUndoCorrection());
        Assert.Equal("a\nb甲", review.SelectedPage.Text);
        Assert.True(review.SelectRegion(new(ReviewRegionKind.Formula, Id: "f")));
        Assert.True(Capture(page).TryAppend(Spoken));
        Assert.True(review.SelectRegion(new(ReviewRegionKind.Figure, Id: "c")));
        Assert.True(Capture(page).TryAppend(Spoken));
        Assert.Equal("x乙", Assert.Single(review.SelectedPage.FormulaRegions).Latex);
        Assert.Equal("fig乙", Assert.Single(review.SelectedPage.FigureRegions).Caption);
        Assert.Equal(2, review.SelectedPage.Lines.Count);
        Assert.True(review.SelectRegion(ReviewRegionKey.WholePage));
        Assert.True(Capture(page).TryAppend(Spoken));
        Assert.Equal("a\nb甲乙", review.SelectedPage.Text);
        Assert.Empty(review.SelectedPage.Lines);
        Assert.Equal(ReviewRegionKey.WholePage, review.SelectedRegion);
        Assert.Single(review.SelectedPage.FigureRegions);
    }

    [Fact]
    public void OldAudioCannotOverwriteReselectionIdenticalRecognitionOrDeletedRegion()
    {
        var page = MakeReview();
        var review = page.IngestState!;
        var target = Capture(page);
        review.SelectedPageNumber = 2;
        review.SelectedPageNumber = 1;
        Assert.False(target.TryAppend(Spoken));
        target = Capture(page);
        Assert.True(review.SelectRegion(new(ReviewRegionKind.Line, 0)));
        Assert.True(review.SelectRegion(new(ReviewRegionKind.Line, 1)));
        Assert.False(target.TryAppend(Spoken));
        target = Capture(page);
        review.UpdateLineText("s", 1, 1, "manual");
        review.UpdateLineText("s", 1, 1, "b");
        Assert.False(target.TryAppend(Spoken));
        target = Capture(page);
        review.ReplaceText("s", 1, "a\nb", [.. review.SelectedPage!.Lines]);
        Assert.False(target.TryAppend(Spoken));
        Assert.True(review.SelectRegion(new(ReviewRegionKind.Figure, Id: "c")));
        target = Capture(page);
        review.RemoveRegion("s", 1, ReviewRegionKind.Figure, "c");
        Assert.False(target.TryAppend(Spoken));
        Assert.False(review.SelectRegion(new(ReviewRegionKind.Figure, Id: "c")));
        Assert.Equal("a\nb", review.SelectedPage.Text);
        review.ToggleExcludePage("s", 1);
        Assert.Null(page.CaptureDictationTarget());
        review.SelectedPageNumber = 3;
        Assert.Null(page.CaptureDictationTarget());
        review.SelectedPageNumber = 2;
        Assert.True(Capture(page).TryAppend(Spoken));
        Assert.Equal(Status.PendingCheck, review.SelectedPage!.Status);
    }

    [Fact]
    public void TutorSideQuestionAndMainChatHaveIndependentTargetsAndStaleUndoDoesNothing()
    {
        var tutor = new TutorPageState();
        var page = new MainPage { InitialTab = MainPage.TabTutor, TutorState = tutor };
        var target = Capture(page);
        Assert.True(target.TryAppend(Spoken));
        tutor.DraftInput = "手改";
        Assert.False(target.TryUndoCorrection());
        tutor.PanelMode = TutorPanelMode.SideQuestion;
        Assert.True(Capture(page).TryAppend(Spoken));
        Assert.Equal("乙", tutor.SidePrompt);
        tutor.FocusInput(true);
        Assert.True(Capture(page).TryAppend(Spoken));
        Assert.Equal("乙", tutor.SideQuestionExcerpt);
        target = Capture(page);
        tutor.CloseAndDiscardSideQuestion();
        Assert.False(target.TryAppend(Spoken));
        Assert.Equal("手改", tutor.DraftInput);
        Assert.Empty(tutor.SidePrompt);
        Assert.Null(tutor.SideQuestionExcerpt);
        tutor.PanelMode = TutorPanelMode.MemoryPreview;
        Assert.Null(page.CaptureDictationTarget());
        tutor.PanelMode = TutorPanelMode.MainChat;
        target = Capture(page);
        page.NavigateTo(MainPage.TabSearch);
        Assert.True(page.HandleBackNavigation());
        Assert.Equal(MainPage.TabTutor, page.ActiveTabId);
        Assert.False(target.TryAppend(Spoken));
        target = Capture(page);
        tutor.BeginStreaming();
        tutor.EndStreaming();
        Assert.False(target.TryAppend(Spoken));
    }

    [Fact]
    public void ExamClockIsIndependentOfTheCurrentQuestionAndDraftRevision()
    {
        var shortAnswer = new ExercisePayload { Id = "a", TopicId = "t", Type = Types.ShortAnswer, Prompt = "Text" };
        var exam = new ExamSessionState(new() { ExamId = "e", CourseId = "c", RemainingSeconds = 60, QuestionIds = ["a", "b"] },
            new Dictionary<string, ExercisePayload> { ["a"] = shortAnswer, ["b"] = shortAnswer with { Id = "b", Type = Types.TrueFalse } });
        var page = new MainPage { InitialTab = MainPage.TabExam, ExamState = exam };
        var target = Capture(page);
        exam.TickSeconds(2);
        Assert.True(target.TryAppend(Spoken));
        Assert.Equal("乙", exam.Instance.DraftAnswers["a"]);
        target = Capture(page);
        Assert.True(exam.SelectQuestion(1));
        Assert.Null(page.CaptureDictationTarget());
        Assert.True(exam.SelectQuestion(0));
        Assert.False(target.TryAppend(Spoken));
        Assert.Single(exam.Instance.DraftAnswers);
    }
}
