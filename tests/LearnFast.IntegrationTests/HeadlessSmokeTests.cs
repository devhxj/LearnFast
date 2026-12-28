using AwAUI.UI;
using LearnFast.App;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class HeadlessSmokeTests
{
    [Fact]
    public void HeadlessMainPageRendersFirstFrame()
    {
        var previous = Reactive.CurrentThreadDispatcher;
        var (width, height) = SmokeTestRunner.VerifyHeadlessRender();

        Assert.Same(previous, Reactive.CurrentThreadDispatcher);
        Assert.Equal(640, width);
        Assert.Equal(360, height);
    }

    [Fact]
    public void NestedHeadlessHostRestoresItsCallersDispatcher()
    {
        using var outer = new HeadlessSession();
        Reactive.CurrentThreadDispatcher = outer.Platform.Dispatcher;
        SmokeTestRunner.VerifyHeadlessRender();
        Assert.Same(outer.Platform.Dispatcher, Reactive.CurrentThreadDispatcher);
    }
}
