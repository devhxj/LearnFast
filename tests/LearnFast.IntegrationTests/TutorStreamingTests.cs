using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class TutorStreamingTests
{
    [Fact]
    public async Task ManyWorkerDeltasArePresentedOnceAndCannotLeakIntoANewTurn()
    {
        var state = new TutorPageState();
        var first = state.BeginStreaming();
        var count = 0;
        first.Changed += () => count++;
        await Task.Run(() =>
        {
            for (var i = 0; i < 16000; i++) first.Append("字");
        }, TestContext.Current.CancellationToken);
        Assert.Equal(0, count);
        first.Present();
        first.Present();
        Assert.Equal(1, count);
        Assert.Equal(new string('字', 16000), state.StreamingReplyText);
        Assert.Same(first.Text, state.StreamingReplyText);
        state.EndStreaming();
        var next = state.BeginStreaming();
        next.Append("新回答");
        first.Append("过时的增量");
        first.Present();
        Assert.Equal("新回答", state.StreamingReplyText);
        state.EndStreaming();
        Assert.Empty(state.StreamingReplyText);
    }

    [Fact]
    public void OnlyReplyChangesWhileTheUserIsTyping()
    {
        using var window = new InteractionWindow(1024, 900);
        var state = new TutorPageState { CourseId = "c" };
        var reply = state.BeginStreaming();
        window.Mount(new TutorView { State = state, Palette = ThemePalette.WarmPaper });
        var box = Assert.Single(window.Host.Root.Accessibility.Nodes, n => n.Role == "textbox").Element;
        box.Focus();
        reply.Append("单位");
        reply.Append("圆");
        window.Frame();
        Assert.False(window.Has("单位圆"));
        reply.Present();
        window.Frame();
        Assert.True(window.Has("单位圆"));
        reply.Append("的半径是 1。");
        reply.Present();
        window.Frame();
        Assert.True(window.Has("单位圆的半径是 1。"));
        Assert.Same(box, window.Host.Root.FocusManager.FocusedElement);
    }
}
