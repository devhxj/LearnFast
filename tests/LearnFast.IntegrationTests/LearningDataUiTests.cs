using LearnFast.App;
using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>把目录和文件对话框固定到临时目录，所有确认、取消、工作区重载均通过实际窗口控件触发。</summary>
public sealed class LearningDataUiTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-data-ui-");
    private string Config => Path.Join(_root.FullName, "cfg");
    private string Current => Path.Join(_root.FullName, "data");
    private string Target => Path.Join(_root.FullName, "target");
    private string Archive => Path.Join(_root.FullName, "private.zip");
    public void Dispose() => _root.Delete(true);

    private sealed class Dialogs(string target, string archive) : IPlatformFileDialogService
    {
        public bool SupportsDirectorySelection => true;
        public Task<string?> PickDirectoryAsync(string title, CancellationToken cancellationToken) => Task.FromResult<string?>(target);
        public Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<string?> PickSaveFileAsync(string title, string fileName, string extension, CancellationToken cancellationToken) =>
            Task.FromResult<string?>(archive);
    }

    private DesktopAppRuntime Create() => new(Config, Current, new InMemoryMasterKeyProvider(),
        fileDialogs: new Dialogs(Target, Archive), useFakeAi: true);

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void FirstRunAllowsCancellingAndSwitchingToACheckedCopyInTheSameWindow(string language)
    {
        using var culture = AppStrings.PushScopedCulture(language);
        var current = Create();
        try
        {
            File.WriteAllText(Path.Combine(Current, "memory.json"), "{}");
            Directory.CreateDirectory(Target);
            using var window = new InteractionWindow(420, 900);
            window.Mount(new DesktopWorkspaceHost
            {
                GetRuntime = () => current,
                Reload = () =>
                {
                    current.Dispose();
                    current = Create();
                }
            });
            window.Click(AppStrings.Get("data.choose"));
            window.WaitFor(AppStrings.Get("data.move"));
            window.Capture("data-move-" + language);
            window.Click(AppStrings.Get("cook.cancel"));
            Assert.False(File.Exists(Path.Join(Config, "config.json")));
            Assert.True(window.Has(AppStrings.Get("data.choose")));
            window.Click(AppStrings.Get("data.choose"));
            window.Click(AppStrings.Get("data.move"));
            window.WaitFor(AppStrings.Get("data.reopen"));
            window.Click(AppStrings.Get("data.reopen"));
            window.WaitFor(AppStrings.Format("main.onboarding_detail_1", Target));
            Assert.Equal(Target, current.DataDirectory);
            Assert.True(File.Exists(Path.Join(Current, "memory.json")));
            Assert.Equal("{}", File.ReadAllText(Path.Join(Target, "memory.json")));
        }
        finally { current.Dispose(); }
    }

    [Fact]
    public void PrivateBackupExplainsContentsAndDeletionNeedsASecondAction()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        using var runtime = Create();
        var memory = Path.Join(Current, "memory.json");
        File.WriteAllText(memory, "{}");
        var reopened = false;
        using var window = new InteractionWindow(1040, 6400);
        window.Mount(new MainPage
        {
            Runtime = runtime, InitialTab = MainPage.TabSettings, OnReopenData = () => reopened = true
        });
        window.Click(AppStrings.Get("data.backup"));
        Assert.False(File.Exists(Archive));
        Assert.True(window.Has(AppStrings.Get("data.privacy")));
        window.Click(AppStrings.Get("data.save"));
        window.WaitFor(AppStrings.Format("data.exported", 1, Archive));
        Assert.True(File.Exists(Archive));
        window.Click(AppStrings.Get("nav.back"));
        window.Click(AppStrings.Get("data.delete"));
        window.WaitFor(AppStrings.Get("data.erase"));
        Assert.True(File.Exists(memory));
        window.Click(AppStrings.Get("cook.cancel"));
        Assert.True(File.Exists(memory));
        window.Click(AppStrings.Get("data.delete"));
        window.WaitFor(AppStrings.Get("data.erase"));
        window.Click(AppStrings.Get("data.erase"));
        window.WaitFor(AppStrings.Get("data.reopen"));
        Assert.False(File.Exists(memory));
        Assert.True(File.Exists(Archive));
        Assert.False(reopened);
        window.Click(AppStrings.Get("data.reopen"));
        Assert.True(reopened);
    }
}
