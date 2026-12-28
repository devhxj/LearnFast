using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Layout;
using LearnFast.Core.Speech;
using Xunit;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.IntegrationTests;

public sealed class SourceInteractionTests
{
    [Fact]
    public void SourceDropAcceptsLocalCopiesOnlyAndSwitchingToTopicRemovesTheTarget()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1200, 820) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var page = new MainPage { InitialTab = MainPage.TabNewCourse, InitialLanguage = "en", SystemPrefersReducedMotion = true };
        host.Mount(page);
        Frame();
        var dir = Directory.CreateTempSubdirectory("lf-drop-");
        try
        {
            var accepted = Path.Combine(dir.FullName, "my lecture.PDF");
            var ignored = Path.Combine(dir.FullName, "other.log");
            File.WriteAllText(accepted, "local");
            File.WriteAllText(ignored, "other");
            var hint = AppStrings.Get("new_course.drop");
            var target = Center(hint);
            var hover = new DataTransfer { Uris = [new Uri("file:///")] };
            var files = new DataTransfer { Uris = [new Uri(accepted), new Uri(accepted), new Uri(ignored),
                new Uri("https://example.com/other.pdf"), new Uri("file://remote.example/other.pdf")] };
            Assert.Equal(DragDropEffects.Copy, window.SendDragEnter(hover, target, DragDropEffects.Copy, default));
            Assert.Equal(DragDropEffects.Copy, window.SendDragOver(hover, target, DragDropEffects.Copy, default));
            Assert.Equal(DragDropEffects.Copy, window.SendDrop(files, target, DragDropEffects.Copy, default));
            Frame();
            Assert.Single(host.Root.Accessibility.FindByName("my lecture.PDF ×"), n => n.Role == "button");
            Assert.Null(host.Root.Accessibility.FindFirstByName("other.log ×"));
            Assert.Equal(DragDropEffects.None, window.SendDragEnter(files, target, DragDropEffects.Move, default));
            Assert.Equal(DragDropEffects.None, window.SendDrop(files, target, DragDropEffects.Move, default));
            Click("Paste text");
            Click("Web page");
            var webHint = AppStrings.Get("new_course.web_hint");
            Assert.NotNull(host.Root.Accessibility.FindFirstByName(webHint));
            Assert.Contains(host.Root.Accessibility.FindByName("Paste text"), n => n.Role == "textbox");
            Click("Start from Topic");
            Assert.Null(host.Root.Accessibility.FindFirstByName(hint));
            Assert.Null(host.Root.Accessibility.FindFirstByName(webHint));
            Assert.Null(host.Root.Accessibility.FindFirstByName("Paste text"));
            Assert.NotNull(page.CaptureDictationTarget());
            Assert.Equal(DragDropEffects.None, window.SendDragEnter(files, target, DragDropEffects.Copy, default));
            Assert.Equal(DragDropEffects.None, window.SendDrop(files, target, DragDropEffects.Copy, default));
            Click("Import Sources");
            Assert.NotNull(host.Root.Accessibility.FindFirstByName(webHint));
            Click("Web page");
            Assert.Null(host.Root.Accessibility.FindFirstByName(webHint));
            Assert.Single(host.Root.Accessibility.FindByName("my lecture.PDF ×"), n => n.Role == "button");
            Assert.NotNull(host.Root.Accessibility.FindFirstByName(hint));
        }
        finally { dir.Delete(true); }

        Point Center(string name)
        {
            var item = host.Root.Accessibility.FindByName(name).FirstOrDefault(n => n.Role == "button")
                ?? host.Root.Accessibility.FindFirstByName(name);
            Assert.NotNull(item);
            var box = item.Element.GetBoundingClientRect();
            return new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
        }
        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
        }
        void Click(string label)
        {
            var point = Center(label);
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            Frame();
        }
    }

    [Fact]
    public void SourceAndTopicDictationAreIndependentAndRejectHiddenOrEditedTargets()
    {
        using var language = AppStrings.PushScopedCulture("en");
        using var window = new InteractionWindow(1200, 1000);
        var page = new MainPage { InitialTab = MainPage.TabNewCourse, InitialLanguage = "en", SystemPrefersReducedMotion = true };
        window.Mount(page);
        var paste = AppStrings.Get("new_course.paste");
        Assert.Null(page.CaptureDictationTarget());
        window.Click(window.Bounds(paste, "button").Center);
        var pasted = Assert.IsType<DictationTarget>(page.CaptureDictationTarget());
        Assert.Equal(DictationPurpose.Verbatim, pasted.Purpose);
        Assert.True(pasted.TryAppend(new("source", "Source", [])));
        window.Click(window.Bounds(paste, "button").Center);
        Assert.Null(page.CaptureDictationTarget());
        window.Click(window.Bounds(paste, "button").Center);
        Assert.False(pasted.TryUndoCorrection());
        var latePaste = Assert.IsType<DictationTarget>(page.CaptureDictationTarget());
        window.Click(AppStrings.Get("new_course.mode_seed"));
        var seed = Assert.IsType<DictationTarget>(page.CaptureDictationTarget());
        Assert.Equal(DictationPurpose.Prose, seed.Purpose);
        Assert.True(seed.TryAppend(new("study", "Study.", [])));
        window.Click(AppStrings.Get("new_course.mode_files"));
        Assert.False(seed.TryUndoCorrection());
        Assert.False(latePaste.TryAppend(new("late", "Late", [])));
        var restored = Assert.IsType<DictationTarget>(page.CaptureDictationTarget());
        Assert.True(restored.TryAppend(new(" text", " Text", [])));
        Assert.True(restored.TryUndoCorrection());
        window.Click(AppStrings.Get("new_course.web"));
        var text = Assert.Single(window.Host.Root.Accessibility.FindByName(paste), n => n.Role == "textbox");
        Assert.Equal("Source text", text.Value);
        var manual = Assert.IsType<DictationTarget>(page.CaptureDictationTarget());
        window.Type(paste, "update");
        Assert.False(manual.TryAppend(new("late", "Late", [])));
    }

    private sealed class SuspendedAudio : ISourceAudioReader
    {
        public bool SupportsAudioClips => true;
        public CancellationToken Token { get; private set; }

        public async Task<byte[]> ReadAudioClipAsync(SourceAudioClip clip, CancellationToken cancellationToken = default)
        {
            Token = cancellationToken;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return [];
        }
    }

    [Fact]
    public void PlaybackStartsOnlyOnClickAndCancelsWhenClipLeavesTheScreen()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(460, 180) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var reader = new SuspendedAudio();
        host.Mount(new SourceAudioPlayer
        {
            Reader = reader, Clip = new("c", "s", "raw", 3, 5, 8),
            Palette = ThemePalette.WarmPaper, Layout = AdaptiveLayoutProfile.DesktopDefault
        });
        host.RunFrame();
        Assert.False(reader.Token.CanBeCanceled);
        var play = host.Root.Accessibility.FindFirstByName("Play this excerpt");
        Assert.NotNull(play);
        var button = play.Element.GetBoundingClientRect();
        var point = new Point(button.X + button.Width / 2, button.Y + button.Height / 2);
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
            PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
            PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
        platform.RunFrame();
        host.RunFrame();
        Assert.True(reader.Token.CanBeCanceled);
        Assert.NotNull(host.Root.Accessibility.FindFirstByName("Stop playback"));
        host.Mount(new Div());
        host.RunFrame();
        Assert.True(reader.Token.IsCancellationRequested);
    }

    private sealed class PreviewReader : ISourcePageReader
    {
        public int Loads { get; private set; }
        public CancellationToken Token { get; private set; }
        public Task<PagePreviewPixels> LoadPreviewAsync(SourcePageImage image, CancellationToken cancellationToken = default)
        {
            Loads++;
            Token = cancellationToken;
            return Task.FromResult(new PagePreviewPixels(120, 60, Enumerable.Repeat((byte)255, 120 * 60 * 4).ToArray()));
        }

        public Task<SourceEvidence?> ResolveCitationAsync(string courseId, CitationPayload citation,
            CancellationToken cancellationToken = default) => Task.FromResult<SourceEvidence?>(null);
    }

    [Fact]
    public void ClickInsideLetterboxedImageFocusesTheCorrectLineAndDoesNotReloadImage()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1050, 760) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var page = new SourcePagePayload
        {
            PageNumber = 4, Status = Status.Confirmed, Text = "first\nsecond", ImagePath = "pages/page-0004.png",
            Lines = [new("first", [.1, .1, .5, .2], .70), new("second", [.1, .6, .5, .2], .93)]
        };
        var review = new IngestReviewState([new SourceManifestPayload
        {
            SourceId = "s", Title = "Board", SourceKind = Kinds.Image, RawSha256 = "raw", Pages = [page]
        }]);
        var reader = new PreviewReader();
        host.Mount(new PageCorrectionEditor
        {
            Review = review, Page = page, CourseId = "course", SourceId = "s", Reader = reader,
            Palette = ThemePalette.WarmPaper, Layout = AdaptiveLayoutProfile.DesktopDefault
        });
        Frame();
        Frame();
        var surface = Assert.Single(host.Root.Accessibility.FindByName("Page preview")).Element.GetBoundingClientRect();
        var image = PageImageView.Fit(surface, 120, 60);
        Assert.True(surface.Width > image.Width);
        Click(new Point(surface.X + 4, surface.Y + surface.Height * .7f));
        Assert.NotNull(host.Root.Accessibility.FindFirstByName("Line 1 · 70 %"));
        Click(new Point(image.X + .35f * image.Width, image.Y + .7f * image.Height));
        var editor = Assert.IsType<InputElement>(host.Root.FocusManager.FocusedElement);
        Assert.Equal("second", editor.Value);
        window.SendText("X");
        Frame();
        Assert.True(review.SelectedPage!.Lines[1].EditedByUser);
        Assert.Contains("X", review.SelectedPage.Lines[1].Text);
        Assert.Equal("first", review.SelectedPage.Lines[0].Text);
        Assert.False(review.CanEnterPlanning());
        Assert.Equal(1, reader.Loads);
        Assert.False(reader.Token.IsCancellationRequested);
        host.Mount(new Div());
        Frame();
        Assert.True(reader.Token.IsCancellationRequested);

        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
        }

        void Click(Point point)
        {
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            Frame();
            Frame();
        }
    }

    [Fact]
    public void RegionLookupIncludesAnnotationsInTheSameCoordinateSpaceAsConfirmedText()
    {
        var page = new SourcePagePayload
        {
            PageNumber = 1, Text = "one\ntwo", Lines = [new("one", [0, .1, .5, .1], 1), new("two", [0, .3, .5, .1], 1)],
            FormulaRegions = [new("formula", [.1, .6, .5, .1], " a+b ")],
            FigureRegions = [new("fig", [.2, .8, .5, .1], Caption: "diagram")]
        };
        var boxes = DocumentChunker.FindExcerptBoxes(page, "wo\na+b\ndi");
        Assert.Equal(3, boxes.Count);
        Assert.Same(page.Lines[1].Box, boxes[0]);
        Assert.Same(page.FormulaRegions[0].Box, boxes[1]);
        Assert.Same(page.FigureRegions[0].Box, boxes[2]);
        Assert.Empty(DocumentChunker.FindExcerptBoxes(page with { Text = "one\none" }, "one"));
        Assert.Empty(DocumentChunker.FindExcerptBoxes(page, "missing"));
    }

    [Fact]
    public void SourceLabelsUseRealSlideOrTimeWithoutInventingPageOne()
    {
        using var english = AppStrings.PushScopedCulture("en");
        Assert.Equal("Slide 3", SourceLabel.Location(new() { Kind = "slide", Slide = 3 }));
        Assert.Equal("00:01.25–01:10", SourceLabel.Location(new() { Kind = "time", Start = 1.25, End = 70 }));
        Assert.Equal("25:00:00", SourceLabel.Location(new() { Kind = "time", Start = 90000 }));
        Assert.Equal("Unknown", SourceLabel.Location(new() { Kind = "time" }));
        Assert.Equal("Segment 3", SourceLabel.Location(new() { Kind = "time", Segment = 3 }));
        using var chinese = AppStrings.PushScopedCulture("zh-Hans");
        Assert.Equal("幻灯片 3", SourceLabel.Location(new() { Kind = "slide", Slide = 3 }));
    }
}
