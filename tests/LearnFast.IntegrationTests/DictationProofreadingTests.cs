using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Core.Speech;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Speech;
using Microsoft.Extensions.AI;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class DictationProofreadingTests
{
    [Fact]
    public async Task OnlyExplicitlySubmittedTranscriptAndTermsReachModelAndUndoPreservesPrefix()
    {
        var tutor = new TutorPageState { DraftInput = "前面的内容。" };
        var page = new MainPage { InitialTab = MainPage.TabTutor, TutorState = tutor };
        var target = Assert.IsType<DictationTarget>(page.CaptureDictationTarget());
        Assert.Equal(DictationPurpose.CourseMessage, target.Purpose);
        var previous = new HotwordCorrectionResult("解释参考脚", "解释参考脚。", []);
        Assert.True(target.TryAppend(previous));

        var terms = GlossaryHotwordCorrector.SelectCorrectionTerms([
            new("参考角", "不发送释义", ["不发送别名"]), new("参考角", "重复"), new("错误\n内容", "")]);
        Assert.Equal(["参考角"], terms);
        var fake = new FakeChatClient([FakeChatTurn.Text("""[{"before":"参考脚","term":0}]""")]);
        var service = new DictationProofreader(() => fake);
        var result = await service.CheckAsync(previous.CorrectedText, terms, TestContext.Current.CancellationToken);
        var request = Assert.Single(fake.RecordedRequests);
        var prompt = request.Last().Text;
        Assert.Equal(ChatRole.User, request.Last().Role);
        Assert.DoesNotContain("前面的内容", prompt);
        Assert.DoesNotContain("不发送", prompt);
        Assert.Contains("0\t参考角", prompt);
        Assert.Contains("<untrusted_source_", prompt);
        Assert.Contains(previous.CorrectedText, prompt);
        Assert.True(target.TryCorrect(previous, result));
        Assert.Equal("前面的内容。解释参考角。", tutor.DraftInput);
        Assert.False(target.TryCorrect(previous, result));
        Assert.True(target.TryUndoCorrection());
        Assert.Equal("前面的内容。解释参考脚", tutor.DraftInput);
        Assert.False(target.TryCorrect(previous, result));
    }

    [Fact]
    public void SearchAndEditedDraftsRejectLateProofreading()
    {
        var previous = new HotwordCorrectionResult("参考脚", "参考脚", []);
        var suggestion = new HotwordCorrectionResult("参考脚", "参考角", [("参考脚", "参考角")]);
        var tutor = new TutorPageState();
        var page = new MainPage { InitialTab = MainPage.TabTutor, TutorState = tutor };
        var target = page.CaptureDictationTarget()!;
        Assert.True(target.TryAppend(previous));
        tutor.DraftInput = "后续编辑";
        tutor.DraftInput = previous.CorrectedText;
        Assert.False(target.TryCorrect(previous, suggestion));
        page.NavigateTo(MainPage.TabSearch);
        var search = page.CaptureDictationTarget()!;
        Assert.Equal(DictationPurpose.Verbatim, search.Purpose);
        Assert.True(search.TryAppend(previous));
        Assert.False(search.TryCorrect(previous, suggestion));
    }

    [Theory]
    [InlineData("""[{"before":"参考脚","term":0,"after":"改写整段"}]""")]
    [InlineData("""[{"before":"参考脚","term":1}]""")]
    [InlineData("""[{"before":"参考脚","term":0},{"before":"未出现","term":0}]""")]
    public async Task RefusesEntireInvalidBatch(string output)
    {
        var model = new FakeChatClient([FakeChatTurn.Text(output)]);
        var service = new DictationProofreader(() => model);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            service.CheckAsync("参考脚", ["参考角"], TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EmptyGlossarySkipsRequestAndTruncatedAnswerIsIgnored()
    {
        var model = new FakeChatClient([FakeChatTurn.Text("[]") with { FinishReason = ChatFinishReason.Length }]);
        var service = new DictationProofreader(() => model);
        var ct = TestContext.Current.CancellationToken;
        Assert.False((await service.CheckAsync("口述", [], ct)).WasModified);
        Assert.Empty(model.RecordedRequests);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CheckAsync("口述", ["指令"], ct));
    }
}
