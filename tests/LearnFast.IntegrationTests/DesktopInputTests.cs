using System.Text.Json;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Platform;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Grading;
using LearnFast.Infrastructure.Cook;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>每次输入都跨越一帧。整串一次性粘贴测不到重绘销毁编辑器导致的失焦。</summary>
public sealed class DesktopInputTests
{
    [Theory]
    [InlineData(6, 0, 0)]
    [InlineData(8, 0, 5)]
    [InlineData(12, 0, 8)]
    [InlineData(32, 0, 8)]
    [InlineData(12, 2, 2)]
    public void SoftwareRasterBudgetTracksPhysicalWindowAndRespectsExplicitSettings(
        int processors, int initial, int highDpi)
    {
        using var session = new LearnFast.App.HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions { Size = new Size(1920, 1080) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend { RasterThreads = initial };
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        SoftwareRasterPolicy.Attach(host, backend, processors);
        host.Mount(new MainPage { SoftwareMode = true });
        host.RunFrame();
        Assert.Equal(initial, backend.RasterThreads);
        // 内容缩放不改变物理帧缓冲。相同逻辑尺寸移到高 DPI 屏幕才需要更多条带。
        host.ContentScale = 2;
        host.RunFrame();
        Assert.Equal(initial, backend.RasterThreads);
        window.Resize(options.Size, 2);
        host.RunFrame();
        Assert.Equal(highDpi, backend.RasterThreads);
        window.Resize(new Size(960, 540), 2);
        host.RunFrame();
        Assert.Equal(initial, backend.RasterThreads);
    }

    [Fact]
    public void TodayOpensOneTaskPerButtonOrRowClick()
    {
        using var ui = new InteractionWindow(1320, 960);
        var task = new DailyPlanItemPayload("course", "review", "due", "单元复习", 5, 1, "due") { Count = 2 };
        var opened = new List<(DailyPlanItemPayload, string)>();
        ui.Mount(new TodayPlanView
        {
            Plan = new("2026-12-28", 15, 5, [task]),
            Layout = ui.Layout, Palette = ThemePalette.WarmPaper,
            OnOpenItem = (item, tab) => opened.Add((item, tab))
        });
        ui.Click(AppStrings.Get("today.start_item"));
        Assert.Equal((task, MainPage.TabReview), Assert.Single(opened));
        opened.Clear();
        ui.Click(AppStrings.Format("today.review", task.Title, 2));
        Assert.Equal((task, MainPage.TabReview), Assert.Single(opened));
        var start = Assert.Single(ui.Host.Root.Accessibility.FindByName(AppStrings.Get("today.start_item")));
        Assert.Equal("button", start.Role);
        start.Element.Focus();
        foreach (var key in new[] { PhysicalKey.Enter, PhysicalKey.Space })
        {
            opened.Clear();
            ui.TypeKey(key);
            Assert.Equal((task, MainPage.TabReview), Assert.Single(opened));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WheelMovesVisibleSettingsWhileDecorationsAnimate(bool precise)
    {
        using var session = new LearnFast.App.HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.Mount(new MainPage { InitialTab = MainPage.TabSettings });
        Advance(4);
        var field = Descendants(host.Root.RootElement).OfType<InputElement>().First();
        var top = field.GetBoundingClientRect().Top;
        Assert.InRange(top, 1, options.Size.Height);
        var position = new Point(512, 390);
        SendWheel(-1);
        Advance(5);
        // 只检查控制器的逻辑偏移会漏报。持续合成期间必须同步命中测试和真实布局的位置。
        var midway = field.GetBoundingClientRect().Top;
        Assert.True(midway < top, $"First scroll did not move the field: {top} -> {midway}");
        SendWheel(-1);
        Advance(6);
        Assert.True(field.GetBoundingClientRect().Top < midway);
        Advance(20);
        var lowest = field.GetBoundingClientRect().Top;
        SendWheel(1);
        Advance(8);
        Assert.True(field.GetBoundingClientRect().Top > lowest);

        void SendWheel(int direction) => window.SendPointer(RawPointerEvent.CreateWheel(position,
            0, direction * (precise ? 64 : WheelDeltas.NotchesToPixels(1, WheelDeltas.DefaultLinesPerNotch)),
            precise ? WheelDeltaMode.Pixel : WheelDeltaMode.Line,
            precise, ScrollPhase.None, ScrollPhase.None, PointerButtons.None, default, clock.Now));

        void Advance(int frames)
        {
            for (var i = 0; i < frames; i++)
            {
                clock.Advance(TimeSpan.FromMilliseconds(17));
                host.RunFrame();
            }
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public void RepeatedWheelNotchesAtFrameBoundariesKeepMovingThePage(int framesBetweenNotches)
    {
        using var ui = new InteractionWindow(1024, 680);
        var host = ui.Host;
        var window = Assert.IsType<HeadlessWindow>(host.Window);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        ui.Mount(new MainPage { InitialTab = MainPage.TabSettings, AllowBackdropBlur = false });
        clock.Advance(TimeSpan.FromSeconds(1));
        host.RunFrame();
        var field = Descendants(host.Root.RootElement).OfType<InputElement>().First();
        var scroll = InteractionWindow.VerticalScrollContainer(field).ScrollController;
        var top = field.GetBoundingClientRect().Top;
        var notch = WheelDeltas.NotchesToPixels(1, WheelDeltas.DefaultLinesPerNotch);
        const int steps = 8;
        Assert.True(scroll.MaxOffset.Y > steps * notch);

        foreach (var direction in new[] { 1, -1 })
        {
            void SendNotch() => window.SendPointer(RawPointerEvent.CreateWheel(new Point(512, 390), 0,
                -direction * notch, WheelDeltaMode.Line, false, ScrollPhase.None, ScrollPhase.None,
                PointerButtons.None, default, clock.Now));
            SendNotch();
            for (var i = 1; i < steps * framesBetweenNotches; i++)
            {
                var before = scroll.OffsetY;
                clock.Advance(TimeSpan.FromSeconds(1d / 60));
                // 新刻度在时钟推进之后、帧绘制之前到达。前一段动画经过的时间仍然有效。
                if (i % framesBetweenNotches == 0) SendNotch();
                host.RunFrame();
                Assert.True((scroll.OffsetY - before) * direction > 0,
                    $"Frame {i}, direction {direction}: {before} -> {scroll.OffsetY}");
                // 1x 屏幕上的实际绘制和命中位置按物理像素取整。
                Assert.Equal(top - Math.Round(scroll.OffsetY), field.GetBoundingClientRect().Top, 1);
            }
            Assert.True(scroll.IsScrolling);
            clock.Advance(TimeSpan.FromSeconds(1));
            host.RunFrame();
            Assert.Equal(direction > 0 ? steps * notch : 0, scroll.Offset.Y);
            Assert.False(scroll.IsScrolling);
        }
    }

    [Fact]
    public void WheelRespectsTheControllerAndDiscardsInterruptedTargets()
    {
        using var ui = new InteractionWindow(1280, 800);
        var host = ui.Host;
        var window = Assert.IsType<HeadlessWindow>(host.Window);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        var page = new MainPage { InitialTab = MainPage.TabSettings, SoftwareMode = true };
        ui.Mount(page);
        Advance(500);
        var field = Descendants(host.Root.RootElement).OfType<InputElement>().First();
        var scroll = InteractionWindow.VerticalScrollContainer(field).ScrollController;
        scroll.WheelAnimation = new ScrollAnimation(TimeSpan.FromMilliseconds(100), ScrollEasing.Linear);
        Wheel(80);
        Advance(25);
        Assert.Equal(20, scroll.OffsetY, 3);
        Wheel(20);
        Wheel(40);
        Advance(50);
        Assert.Equal(80, scroll.OffsetY, 3);
        scroll.JumpTo(0, 300);
        Wheel(-40);
        Advance(120);
        Assert.Equal(260, scroll.OffsetY, 3);

        // 精确手势直接接管，后续不得回到旧动画目标。
        Wheel(80);
        Advance(25);
        window.SendPointer(RawPointerEvent.CreateWheel(new Point(512, 390), 0, 16, WheelDeltaMode.Pixel, true,
            ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, default, clock.Now, PointerType.Touch));
        Advance(500);
        Assert.Equal(264, scroll.OffsetY, 3);
        Wheel(80, KeyModifiers.Shift);
        Advance(120);
        Assert.Equal(264, scroll.OffsetY, 3);

        host.Pipeline.SmoothScrolling = false;
        Wheel(80);
        Assert.Equal(344, scroll.OffsetY, 3);
        host.Pipeline.SmoothScrolling = true;
        scroll.JumpTo(0, scroll.MaxOffset.Y - 20);
        Wheel(80);
        Advance(120);
        Assert.Equal(scroll.MaxOffset.Y, scroll.Offset.Y);
        Wheel(-80);
        Assert.True(scroll.IsScrolling);
        page.NavigateTo(MainPage.TabToday);
        Assert.False(scroll.IsScrolling);

        void Wheel(float delta, KeyModifiers modifiers = default) =>
            window.SendPointer(RawPointerEvent.CreateWheel(new Point(512, 390), 0, -delta, WheelDeltaMode.Line,
                false, ScrollPhase.None, ScrollPhase.None, PointerButtons.None, modifiers, clock.Now));

        void Advance(int milliseconds)
        {
            clock.Advance(TimeSpan.FromMilliseconds(milliseconds));
            host.RunFrame();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReducedMotionScrollsImmediatelyAndRestoresTheHostPreference(bool smoothing)
    {
        using var ui = new InteractionWindow(1280, 800);
        var host = ui.Host;
        var window = Assert.IsType<HeadlessWindow>(host.Window);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.Pipeline.SmoothScrolling = smoothing;
        ui.Mount(new MainPage { InitialTab = MainPage.TabSettings, SystemPrefersReducedMotion = true });
        var field = Descendants(host.Root.RootElement).OfType<InputElement>().First();
        var scroll = InteractionWindow.VerticalScrollContainer(field).ScrollController;
        Wheel();
        Assert.Equal(60, scroll.OffsetY);
        ui.Frame();

        var full = AppStrings.Get("settings.motion.full");
        ui.Reveal(full, "button");
        ui.Click(full);
        Assert.Equal(smoothing, host.Pipeline.SmoothScrolling);
        Wheel();
        Assert.Equal(smoothing, scroll.IsScrolling);
        ui.Click(AppStrings.Get("settings.motion.off"));
        Assert.False(scroll.IsScrolling);
        var before = scroll.OffsetY;
        Wheel();
        Assert.Equal(before + 60, scroll.OffsetY);
        ui.Mount(new Div());
        Assert.Equal(smoothing, host.Pipeline.SmoothScrolling);

        void Wheel() => window.SendPointer(RawPointerEvent.CreateWheel(new Point(512, 390), 0, -60,
            WheelDeltaMode.Line, false, ScrollPhase.None, ScrollPhase.None, PointerButtons.None, default, clock.Now));
    }

    [Fact]
    public void SwitchingBetweenLongPagesDoesNotCarryOverThePreviousScrollOffset()
    {
        using var ui = new InteractionWindow(900, 500);
        var host = ui.Host;
        var window = Assert.IsType<HeadlessWindow>(host.Window);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        var page = new MainPage { InitialTab = MainPage.TabSettings };
        ui.Mount(page);
        var field = Descendants(ui.Host.Root.RootElement).OfType<InputElement>().First();
        var scroll = InteractionWindow.VerticalScrollContainer(field).ScrollController;
        scroll.JumpTo(0, 300);
        ui.Frame();
        page.NavigateTo(MainPage.TabSettings);
        ui.Frame();
        Assert.Equal(300, scroll.OffsetY);
        Touchpad(ScrollPhase.Began, ScrollPhase.None);
        Touchpad(ScrollPhase.Ended, ScrollPhase.None);
        Touchpad(ScrollPhase.None, ScrollPhase.Began);
        Assert.True(scroll.OffsetY > 300);
        page.NavigateTo(MainPage.TabNewCourse);
        ui.Frame();
        var nextField = Descendants(ui.Host.Root.RootElement).OfType<InputElement>().First();
        var next = InteractionWindow.VerticalScrollContainer(nextField).ScrollController;
        Assert.True(next.MaxOffset.Y > 0);
        Assert.Equal(0, next.OffsetY);
        // 触控板惯性包可能在切页后才送达，只有新手势能移动新页面。
        Touchpad(ScrollPhase.None, ScrollPhase.Changed);
        Assert.Equal(0, next.OffsetY);
        Touchpad(ScrollPhase.Began, ScrollPhase.None);
        Assert.True(next.OffsetY > 0);

        void Touchpad(ScrollPhase phase, ScrollPhase momentum)
        {
            window.SendPointer(RawPointerEvent.CreateWheel(new Point(450, 250), 0,
                phase == ScrollPhase.Ended ? 0 : -20, WheelDeltaMode.Pixel, true, phase, momentum,
                PointerButtons.None, default, clock.Now, PointerType.Touch));
            clock.Advance(TimeSpan.FromMilliseconds(17));
            host.RunFrame();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OpeningLongSettingsKeepsTextOpaqueAtItsOriginalScale(bool reduced)
    {
        using var ui = new InteractionWindow(1024, 680);
        var clock = new ManualUIClock();
        ui.Host.Root.Clock = clock;
        var page = new MainPage { AllowBackdropBlur = false, SystemPrefersReducedMotion = reduced };
        ui.Mount(page);
        page.NavigateTo(MainPage.TabSettings);
        ui.Frame();
        clock.Advance(TimeSpan.FromMilliseconds(17));
        ui.Frame();
        // 检查输入框所属的整条祖先链，捕获误加在工作区外层的透明度或缩放。
        var moved = false;
        var field = Descendants(ui.Host.Root.RootElement).OfType<InputElement>().First();
        for (Element? item = field; item is not null; item = item.Parent)
        {
            var visual = item.VisualOverride;
            Assert.Equal(1f, visual.Opacity);
            Assert.Equal(1f, visual.ScaleX);
            Assert.Equal(1f, visual.ScaleY);
            moved |= visual.TranslateY != 0;
        }
        Assert.Equal(!reduced, moved);
        clock.Advance(TimeSpan.FromSeconds(2));
        ui.Frame();
        for (Element? item = field; item is not null; item = item.Parent)
            Assert.Equal(0f, item.VisualOverride.TranslateY);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClassicScrollbarRendersInTheSelectedTheme(bool dark)
    {
        using var session = new LearnFast.App.HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        window.ScrollbarStyle = ScrollbarStyle.Classic;
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var palette = dark ? ThemePalette.PineInk : ThemePalette.WarmPaper;
        host.Mount(new MainPage { InitialTab = MainPage.TabSettings, SoftwareMode = true, InitialThemeMode = palette.ModeId });
        host.RunFrame();
        using var image = host.CaptureSnapshot(1);
        Assert.NotNull(image);
        // 直接检查继承了 CSS 的滑块与轨道。ScrollController 上的颜色仅表示调用方手工覆盖值。
        var edge = Enumerable.Range(0, image.Height).Select(y => image.GetPixel(image.Width - 6, y)).ToHashSet();
        Assert.Contains(Color.Parse(palette.MutedInk), edge);
        Assert.Contains(Color.Parse(palette.Paper), edge);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContinuousTrackpadAndScrollbarApplyEveryOffsetToTheVisiblePage(bool animationFirst)
    {
        using var session = new LearnFast.App.HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.Mount(new MainPage { InitialTab = MainPage.TabSettings, AllowBackdropBlur = false });
        // 等到切页动画结束，只有背景仍在合成。输入每 17 ms 到达一次，手势中间没有空帧。
        for (var i = 0; i < 25; i++) Frame(static () => { });
        var field = Descendants(host.Root.RootElement).OfType<InputElement>().First();
        var scroll = InteractionWindow.VerticalScrollContainer(field).ScrollController;
        var initial = field.GetBoundingClientRect().Top;
        const int distance = 16;
        const int steps = 12;
        Assert.True(scroll.MaxOffset.Y > steps * distance);
        for (var i = 1; i <= steps; i++)
        {
            var phase = i == 1 ? ScrollPhase.Began : i == steps ? ScrollPhase.Ended : ScrollPhase.Changed;
            Frame(() => window.SendPointer(RawPointerEvent.CreateWheel(new Point(512, 390), 0, -distance, WheelDeltaMode.Pixel,
                true, phase, ScrollPhase.None, PointerButtons.None, default, clock.Now, PointerType.Touch)));
            CheckPosition(i);
        }
        for (var i = steps - 1; i >= 0; i--)
        {
            Frame(() => scroll.JumpTo(new Point(0, i * distance)));
            CheckPosition(i);
        }
        // 间隔足以让滚动条和滚动时钟停下。此时第一次手势或拖动仍需在本帧生效。
        for (var i = 1; i <= 4; i++)
        {
            for (var j = 0; j < 36; j++) Frame(static () => { });
            if (i % 2 == 1)
                Frame(() => window.SendPointer(RawPointerEvent.CreateWheel(new Point(512, 390), 0, -distance, WheelDeltaMode.Pixel,
                    true, ScrollPhase.Began, ScrollPhase.None, PointerButtons.None, default, clock.Now, PointerType.Touch)));
            else
                Frame(() => scroll.JumpTo(new Point(0, i * distance)));
            CheckPosition(i);
        }

        void CheckPosition(int step)
        {
            Assert.Equal(step * distance, scroll.Offset.Y);
            Assert.Equal(initial - scroll.Offset.Y, field.GetBoundingClientRect().Top, 1);
        }

        void Frame(Action input)
        {
            if (!animationFirst) input();
            clock.Advance(TimeSpan.FromMilliseconds(17));
            if (animationFirst) input();
            host.RunFrame();
        }
    }

    [Fact]
    public void NewlyMountedSourceListScrollsIndependentlyOfThePage()
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        using var session = new LearnFast.App.HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions { Size = new Size(1280, 800) };
        using var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        var page = new MainPage
        {
            InitialTab = MainPage.TabSettings, AllowBackdropBlur = false,
            IngestState = new IngestReviewState([new()
            {
                SourceId = "notes", Title = "讲义", SourceKind = LearnFastDomainConstants.SourceKinds.Pdf, RawSha256 = "hash",
                Pages = Enumerable.Range(1, 80).Select(i => new SourcePagePayload { PageNumber = i, Text = $"段落 {i}" }).ToArray()
            }])
        };
        host.Mount(page);
        host.RunFrame();
        page.NavigateTo(MainPage.TabIngestReview);
        for (var i = 0; i < 40; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(17));
            host.RunFrame();
        }

        var label = AppStrings.Format("ingest.page_item", 2);
        Element Row() => host.Root.Accessibility.FindFirstByName(label)!.Element;
        var list = InteractionWindow.VerticalScrollContainer(Row());
        var top = Row().GetBoundingClientRect().Top;
        var listTop = list.GetBoundingClientRect().Top;
        Assert.True(list.ScrollController.MaxOffset.Y > 40);
        clock.Advance(TimeSpan.FromMilliseconds(17));
        list.ScrollController.JumpTo(new Point(0, 32));
        host.RunFrame();
        Assert.Equal(listTop, list.GetBoundingClientRect().Top, 1);
        Assert.Equal(top - 32, Row().GetBoundingClientRect().Top, 1);

        // 指针落在子列表时，连续滚轮只能交给列表。外层工作区不能截走事件。
        var point = Row().GetBoundingClientRect().Center;
        Assert.InRange(point.Y, 1, options.Size.Height);
        Assert.IsType<HeadlessWindow>(window).SendPointer(RawPointerEvent.CreateWheel(point, 0, -40,
            WheelDeltaMode.Line, false, ScrollPhase.None, ScrollPhase.None, PointerButtons.None, default, clock.Now));
        clock.Advance(TimeSpan.FromMilliseconds(300));
        host.RunFrame();
        Assert.Equal(72, list.ScrollController.Offset.Y);
        Assert.Equal(listTop, list.GetBoundingClientRect().Top, 1);
    }

    [Fact]
    public void LongReviewListKeepsTheTargetAndScrollPositionWhenRowsAreReused()
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        using var ui = new InteractionWindow(1280, 900);
        var review = new IngestReviewState([new()
        {
            SourceId = "notes", Title = "讲义", SourceKind = LearnFastDomainConstants.SourceKinds.Pdf, RawSha256 = "hash",
            Pages = Enumerable.Range(1, 1000).Select(number => new SourcePagePayload
            {
                PageNumber = number, Text = $"段落 {number}",
                Lines = [new($"段落 {number}", [.1, .2, .65, .2], number % 5 == 0 ? .6 : 1)]
            }).ToArray()
        }]);
        ui.Mount(new MainPage { InitialTab = MainPage.TabIngestReview, IngestState = review, SoftwareMode = true });
        ui.Frame();
        var first = AppStrings.Format("ingest.page_item", 1);
        var last = AppStrings.Format("ingest.page_item", 1000);
        var previous = AppStrings.Format("ingest.page_item", 999);
        var tree = ui.Host.Root.Accessibility;
        Assert.True(ui.Has(first));
        Assert.False(ui.Has(last));
        var scroll = InteractionWindow.VerticalScrollContainer(tree.FindFirstByName(first)!.Element).ScrollController;
        Assert.True(scroll.MaxOffset.Y > ui.Layout.Viewport.HeightDp);
        // 模拟拖动滚动条到列表尾部，等待变高行测量后再定位。
        scroll.JumpTo(scroll.MaxOffset);
        ui.Frame();
        ui.Frame();
        Assert.False(ui.Has(first));
        Assert.True(ui.Has(last));
        ui.Click(previous);
        Assert.Equal(999, review.SelectedPageNumber);
        ui.Click(AppStrings.Get("ingest.move_down"));
        Assert.True(ui.Bounds(previous).Top > ui.Bounds(last).Top);
        ui.Click(last);
        Assert.Equal(1000, review.SelectedPageNumber);
        ui.Type(AppStrings.Format("ingest.line", 1, .6.ToString("P0", System.Globalization.CultureInfo.InvariantCulture)), "注");
        Assert.Contains("注", review.EditorText);
        ui.Click(AppStrings.Get("ingest.confirm_page"));
        var confirmed = Assert.Single(tree.FindByName(last));
        Assert.Equal("page", confirmed.Current);
        Assert.Contains(AppStrings.Get("ingest.status_confirmed"), confirmed.Description);
        Assert.Null(Assert.Single(tree.FindByName(previous)).Current);
        Assert.False(ui.Has(first));
        Assert.Single(review.Sources[0].Pages, p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed && p.PageNumber == 1000);
        Assert.Equal("段落 999", review.Sources[0].Pages[^1].Text);
    }

    [Theory]
    [InlineData(MainPage.TabSearch, "learnfast")]
    [InlineData(MainPage.TabIngestReview, "三角函数")]
    [InlineData(MainPage.TabStudy, "30.5")]
    [InlineData(MainPage.TabExam, "2/3")]
    public void EditorSurvivesRedrawAndKeepsCaret(string tab, string text)
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var review = new IngestReviewState([new SourceManifestPayload
        {
            SourceId = "s", Title = "Notes", SourceKind = LearnFastDomainConstants.SourceKinds.TopicSeed,
            RawSha256 = "sha256:x", Pages = [new SourcePagePayload { PageNumber = 1 }]
        }]);
        using var answer = JsonDocument.Parse("30");
        var ex = new ExercisePayload { Id = "n", TopicId = "t", Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
            Prompt = "x?", Answer = answer.RootElement };
        var card = new ExerciseCardState(ex, new GradingEngine());
        var exam = new ExamSessionState(new ExamInstancePayload { ExamId = "e", CourseId = "c", QuestionIds = [ex.Id],
            RemainingSeconds = 60, Status = "in_progress" }, new Dictionary<string, ExercisePayload> { [ex.Id] = ex });
        var page = new MainPage { InitialTab = tab, IngestState = review, ExamState = exam };
        if (tab == MainPage.TabStudy)
        {
            var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
            var state = new StudyPageState(manifest, topics[0], topics[0].Lessons[0]);
            host.Mount(new StudyView { State = state, Palette = ThemePalette.WarmPaper, PracticeCards = [card] });
        }
        else host.Mount(page);
        host.RunFrame();
        host.RunFrame();
        var editor = Assert.Single(Descendants(host.Root.RootElement).OfType<InputElement>());
        if (tab == MainPage.TabSearch) Assert.Same(editor, host.Root.FocusManager.FocusedElement);
        else editor.Focus();
        for (var i = 0; i < text.Length; i++)
        {
            window.SendText(text[i].ToString());
            // 倒计时及并发的后台任务都可能触发父组件重绘。
            if (tab == MainPage.TabExam)
            {
                exam.TickSeconds(1);
                page.UpdateViewport(page.CurrentLayout.Viewport with { WidthDp = 1023 });
            }
            host.RunFrame();
            Assert.Same(editor, host.Root.FocusManager.FocusedElement);
            Assert.Equal(text[..(i + 1)], editor.Value);
            Assert.Equal(i + 1, editor.SelectionStart);
        }
        if (tab == MainPage.TabIngestReview) Assert.Equal(text, review.SelectedPage!.Text);
        if (tab == MainPage.TabExam) Assert.Equal(text, exam.Instance.DraftAnswers[ex.Id]);
        if (tab == MainPage.TabStudy)
        {
            Assert.Equal(text, card.InputText);
            Assert.NotEmpty(host.Root.Accessibility.FindByName(AppStrings.Format("exercise.parsed_number", 30.5, "").TrimEnd()));
        }
    }

    [Fact]
    public void ClockUpdatesWithoutAParentRedrawAndStopsListeningWhenSwitchingExams()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        using var ui = new InteractionWindow(1024, 680);
        using var answer = JsonDocument.Parse("30");
        var question = new ExercisePayload { Id = "q", TopicId = "t", Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
            Prompt = "x?", Answer = answer.RootElement };
        ExamSessionState Session(string id, int seconds) => new(new ExamInstancePayload
        {
            ExamId = id, CourseId = "c", QuestionIds = [question.Id], RemainingSeconds = seconds
        }, new Dictionary<string, ExercisePayload> { [question.Id] = question });
        var first = Session("old", 60);
        ui.Mount(new ExamView { Palette = ThemePalette.WarmPaper, Session = first });
        Assert.True(ui.Has("01:00"));
        var editor = Assert.Single(Descendants(ui.Host.Root.RootElement).OfType<InputElement>());
        editor.Focus();
        first.TickSeconds(1);
        ui.Frame();
        Assert.True(ui.Has("00:59"));
        Assert.Same(editor, ui.Host.Root.FocusManager.FocusedElement);
        var current = Session("new", 10);
        ui.Mount(new ExamView { Palette = ThemePalette.WarmPaper, Session = current });
        first.TickSeconds(8);
        ui.Frame();
        Assert.True(ui.Has("00:10"));
        current.TickSeconds(12);
        ui.Frame();
        Assert.True(ui.Has("00:00"));
        Assert.Equal(0, current.Instance.RemainingSeconds);
    }

    [Fact]
    public void ExamNavigationKeepsDraftButDoesNotCarryEditorOrSubmissionConsentToAnotherQuestion()
    {
        using var language = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1100, 760) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        using var answer = JsonDocument.Parse("30");
        var first = new ExercisePayload { Id = "first", TopicId = "t", Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
            Prompt = "first?", Answer = answer.RootElement };
        var second = first with { Id = "second", Prompt = "second?" };
        var outside = first with { Id = "outside" };
        var exam = new ExamSessionState(new ExamInstancePayload { ExamId = "e", CourseId = "c",
            QuestionIds = [first.Id, second.Id], RemainingSeconds = 60 }, new[] { first, second, outside }.ToDictionary(e => e.Id));
        var page = new MainPage { InitialTab = MainPage.TabExam, ExamState = exam };
        host.Mount(page);
        host.RunFrame();
        var editor = Assert.Single(Descendants(host.Root.RootElement).OfType<InputElement>());
        editor.Focus();
        window.SendText("30");
        host.RunFrame();
        Assert.False(exam.RequestSubmission());
        Assert.True(exam.ConfirmingSubmission);
        Assert.False(page.HandleShortcut("ArrowRight", false, isComposing: true, alt: true));
        Assert.Equal(0, exam.CurrentIndex);
        Assert.True(page.HandleShortcut("ArrowRight", false, focusInTextInput: true, alt: true));
        host.RunFrame();
        var next = Assert.Single(Descendants(host.Root.RootElement).OfType<InputElement>());
        Assert.NotSame(editor, next);
        Assert.Empty(next.Value);
        Assert.False(exam.ConfirmingSubmission);
        Assert.Equal(second.Id, exam.Instance.CurrentQuestionId);
        exam.ToggleMark(second.Id);
        Assert.False(exam.RequestSubmission());
        var restored = new ExamSessionState(exam.Instance, exam.Exercises);
        Assert.Equal(1, restored.CurrentIndex);
        Assert.False(restored.ConfirmingSubmission);
        Assert.Equal(1, restored.UnansweredCount);
        Assert.Equal("30", restored.Instance.DraftAnswers[first.Id]);
        restored.SetDraftAnswer(outside.Id, "30");
        restored.ToggleMark(outside.Id);
        Assert.DoesNotContain(outside.Id, restored.Instance.DraftAnswers.Keys);
        Assert.DoesNotContain(outside.Id, restored.Instance.FlaggedQuestionIds);
        Assert.False(restored.RequestSubmission());
        restored.SetDraftAnswer(second.Id, "10");
        Assert.False(restored.ConfirmingSubmission);
        Assert.False(restored.RequestSubmission());
        Assert.True(restored.RequestSubmission());
        Assert.Equal(1, restored.Submit(new GradingEngine()).TotalScore);
        var frozen = restored.Instance;
        restored.ToggleMark(first.Id);
        restored.SetDraftAnswer(second.Id, "30");
        restored.TickSeconds(2);
        Assert.False(restored.SelectQuestion(0));
        Assert.Same(frozen, restored.Instance);
    }

    private static IEnumerable<Element> Descendants(Element parent) =>
        parent.Children.SelectMany(child => Descendants(child).Prepend(child));
}
