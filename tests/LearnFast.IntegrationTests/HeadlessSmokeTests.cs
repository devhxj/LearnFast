using LearnFast.App;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class HeadlessSmokeTests
{
    [Fact]
    public void HeadlessMainPageRendersFirstFrame()
    {
        var (width, height) = SmokeTestRunner.VerifyHeadlessRender();

        Assert.Equal(640, width);
        Assert.Equal(360, height);
    }
}
