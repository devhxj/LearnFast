using AwA.Arc;
using AwA.Arc.Motion;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Layout;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Cook;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>
/// G4 界面设计系统与高对齐布局回归测试：验证暖纸/松墨双主题全部语义文字对比度、统一控件等高尺度、Markdown 清理与多端无头渲染。
/// </summary>
public sealed class UiAlignmentAndDesignSystemTests
{
    [Fact]
    public void ThemePalettes_MeetWcagContrastAcrossAllSemanticSurfacesAndAccentButtons()
    {
        foreach (var p in new[] { ThemePalette.WarmPaper, ThemePalette.PineInk })
        {
            Assert.True(ThemePalette.ContrastRatio(p.Ink, p.Paper) >= 4.5, $"{p.ModeId}: Ink on Paper contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.Ink, p.Card) >= 4.5, $"{p.ModeId}: Ink on Card contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.MutedInk, p.Card) >= 4.5, $"{p.ModeId}: MutedInk on Card contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.TextOnAccent, p.Indigo) >= 4.5, $"{p.ModeId}: TextOnAccent on Indigo contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.TextOnAccent, p.SuccessButtonBg) >= 4.5, $"{p.ModeId}: TextOnAccent on SuccessButtonBg contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.TextOnAccent, p.Cinnabar) >= 4.5, $"{p.ModeId}: TextOnAccent on Cinnabar contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.Indigo, p.IndigoTint) >= 4.5, $"{p.ModeId}: Indigo on IndigoTint contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.MossText, p.MossTint) >= 4.5, $"{p.ModeId}: MossText on MossTint contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.OchreText, p.OchreTint) >= 4.5, $"{p.ModeId}: OchreText on OchreTint contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.CinnabarText, p.CinnabarTint) >= 4.5, $"{p.ModeId}: CinnabarText on CinnabarTint contrast < 4.5");
            Assert.True(ThemePalette.ContrastRatio(p.LavenderText, p.LavenderTint) >= 4.5, $"{p.ModeId}: LavenderText on LavenderTint contrast < 4.5");
        }
    }

    [Fact]
    public void WatercolorIllustrations_AllIconsAndWoodcutArtworksRenderCleanSvgNodesInBothThemes()
    {
        foreach (var p in new[] { ThemePalette.WarmPaper, ThemePalette.PineInk })
        {
            Assert.IsType<AwAUI.UI.Svg>(WatercolorIllustrations.MorningSunBookArt(p));
            Assert.IsType<AwAUI.UI.Svg>(WatercolorIllustrations.OwlMascot(p));
            Assert.IsType<AwAUI.UI.Svg>(WatercolorIllustrations.CourseCoverArt(p));
            Assert.IsType<AwAUI.UI.Svg>(WatercolorIllustrations.UnitCircleArt(p, 45));
            var film = new LearnFast.Contracts.Course.ContentBlockPayload
            {
                Type = "film", Primitives = [new("circle", [0, 0, 20], "sun")],
                Scenes = [new() { Title = "日出", Focus = "sun", Caption = "太阳升起", Action = "rise" }]
            };
            var frame = LearnFast.Core.Watercolor.WatercolorFilmClock.Evaluate([new("日出", "sun", "太阳升起", "rise")], 2);
            Assert.IsType<DrawingSurface>(WatercolorIllustrations.FilmFrameArt(p, film, frame));
            Assert.Null(WatercolorIllustrations.FilmFrameArt(p, film with { Primitives = null }, frame));

            foreach (var kind in Enum.GetValues<UiIconKind>())
            {
                Assert.IsType<AwAUI.UI.Svg>(WatercolorIllustrations.Icon(kind, p.Indigo, p.Ochre, 18));
            }
        }
    }

    [Fact]
    public void FilmRotationMovesTheRayCounterclockwiseAndReducedMotionShowsTheFinalAngle()
    {
        var block = new ContentBlockPayload
        {
            Type = "film", Primitives = [new("line", [0, 0, 40, 0], "ray")],
            Scenes = [new() { Title = "直角", Focus = "ray", Caption = "转过直角", Action = "spin", RotationDegrees = 90 }]
        };
        LearnFast.Core.Watercolor.FilmSceneSpec[] scenes = [new("直角", "ray", "转过直角", "spin", RotationDegrees: 90)];
        var last = LearnFast.Core.Watercolor.WatercolorFilmClock.GetTotalFrames(scenes) - 1;

        (bool Right, bool Up) Render(int index, bool reduced = false)
        {
            var frame = LearnFast.Core.Watercolor.WatercolorFilmClock.Evaluate(scenes, index, reducedMotion: reduced);
            using var headless = new LearnFast.App.HeadlessSession();
            var platform = headless.Platform;
            var options = new WindowOptions { Size = new Size(220, 220) };
            using var backend = new SoftwareRenderBackend();
            var host = new UIHost(platform.CreateWindow(options), backend, new TestTextEngine(),
                platform.Dispatcher, platform.HeadlessSettings, options);
            host.Mount(Assert.IsType<DrawingSurface>(WatercolorIllustrations.FilmFrameArt(ThemePalette.WarmPaper, block, frame, 220, 220)));
            host.RunFrame();
            using var image = host.CaptureSnapshot(1);
            Assert.NotNull(image);
            VisualEvidence.Capture(image, $"ray-{index}-{reduced}");
            var paper = image.GetPixel(50, 50);
            return (image.GetPixel(160, 110) != paper, image.GetPixel(110, 60) != paper);
        }

        Assert.Equal((true, false), Render(0));
        Assert.Equal((false, true), Render(last));
        Assert.Equal((false, true), Render(0, reduced: true));
    }

    [Fact]
    public void FormulaPaintsNumeratorAndDenominatorAndKeepsFallback()
    {
        const string expression = @"\frac{1}{2}";
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(220, 100) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var surface = Assert.IsType<DrawingSurface>(FormulaView.Build(expression, ThemePalette.WarmPaper));
        host.Mount(new Div { Style = "background-color:#ffffff; width:100%; height:100%;", Children = { surface } });
        host.RunFrame();
        using var image = host.CaptureSnapshot(1);
        Assert.NotNull(image);
        VisualEvidence.Capture(image, "formula");
        var rows = Enumerable.Range(0, image.Height).Where(y =>
            Enumerable.Range(0, image.Width).Any(x => image.GetPixel(x, y) != image.GetPixel(image.Width - 1, y))).ToArray();
        Assert.True(rows.Length > 15);
        Assert.IsType<Text>(FormulaView.Build(null, ThemePalette.WarmPaper));
    }

    [Fact]
    public void UiPrimitives_FormatMathDisplayAndLocalizeStatus_EliminateRawJargon()
    {
        Assert.Equal("θᵣ = 180° - θ", UiPrimitives.FormatMathDisplay(@"\theta_r = 180^\circ - \theta"));
        Assert.Equal("sin²θ + cos²θ = 1", UiPrimitives.FormatMathDisplay(@"\sin^2\theta + \cos^2\theta = 1"));
        Assert.Equal("1/2", UiPrimitives.FormatMathDisplay(@"\frac{1}{2}"));

        Assert.NotEqual("mastered", UiPrimitives.LocalizeStatus("mastered"));
        Assert.NotEqual("completed", UiPrimitives.LocalizeStatus("completed"));
        Assert.NotEqual("draft", UiPrimitives.LocalizeStatus("draft"));
    }

    [Fact]
    public void UiDesignTokens_EnforceUniformControlHeightsAcrossDesktopTabletAndPhone()
    {
        var desktop = AdaptiveLayoutProfile.Resolve(ViewportMetrics.DesktopDefault);
        var tablet = AdaptiveLayoutProfile.Resolve(ViewportMetrics.AndroidTabletLandscape);
        var phone = AdaptiveLayoutProfile.Resolve(ViewportMetrics.AndroidPhonePortrait);

        Assert.Equal(36, UiDesignTokens.ButtonHeight(desktop, compact: false));
        Assert.Equal(30, UiDesignTokens.ButtonHeight(desktop, compact: true));
        Assert.Equal(48, UiDesignTokens.ButtonHeight(tablet, compact: false));
        Assert.Equal(44, UiDesignTokens.ButtonHeight(tablet, compact: true));
        Assert.Equal(48, UiDesignTokens.ButtonHeight(phone, compact: false));
        Assert.Equal(44, UiDesignTokens.ButtonHeight(phone, compact: true));

        var desktopBtnStyle = ResponsiveLayoutStyle.ButtonMetrics(desktop);
        Assert.Contains("height: 36px;", desktopBtnStyle, StringComparison.Ordinal);
        Assert.Contains("box-sizing: border-box;", desktopBtnStyle, StringComparison.Ordinal);
        Assert.Contains("align-items: center;", desktopBtnStyle, StringComparison.Ordinal);
        Assert.Contains("justify-content: center;", desktopBtnStyle, StringComparison.Ordinal);
    }

    [Fact]
    public void UiPrimitives_CleanInlineMarkdown_StripsBoldAndCodeWithoutCorruptingMath()
    {
        Assert.Equal("任意角的参考角是它的终边与 x 轴所夹的锐角。", UiPrimitives.CleanInlineMarkdown("任意角的参考角是它的终边与 **x 轴**所夹的锐角。"));
        Assert.Equal("输入 sin(30°) = 1/2 即可验证。", UiPrimitives.CleanInlineMarkdown("输入 `sin(30°) = 1/2` 即可验证。"));
        Assert.Equal("2 * 3 + 4 * 5", UiPrimitives.CleanInlineMarkdown("2 * 3 + 4 * 5"));
    }

    [Fact]
    public void ArcMotionPolicyAndStyleSheet_ProvideRealSpringCurvesAndRespectMotionLevels()
    {
        Assert.Equal(ArcMotionLevel.Off, ArcMotionPolicy.Resolve("off", systemPrefersReducedMotion: false));
        Assert.Equal(ArcMotionLevel.Reduced, ArcMotionPolicy.Resolve("reduced", systemPrefersReducedMotion: false));
        Assert.Equal(ArcMotionLevel.Full, ArcMotionPolicy.Resolve("full", systemPrefersReducedMotion: true));
        Assert.Equal(ArcMotionLevel.Reduced, ArcMotionPolicy.Resolve("system", systemPrefersReducedMotion: true));
        Assert.Equal(ArcMotionLevel.Full, ArcMotionPolicy.Resolve("system", systemPrefersReducedMotion: false));
        Assert.Equal(ArcMotionLevel.Full, ArcMotionPolicy.Decorations("full", ArcMotionLevel.Full, true));
        Assert.Equal(ArcMotionLevel.Off, ArcMotionPolicy.Decorations("reduced", ArcMotionLevel.Reduced, false));
        Assert.Equal(ArcMotionLevel.Off, ArcMotionPolicy.Decorations("system", ArcMotionLevel.Full, false, preferStatic: true));
        Assert.Equal(ArcMotionLevel.Full, ArcMotionPolicy.Decorations("full", ArcMotionLevel.Full, false, preferStatic: true));
        Assert.Equal(ArcMotionLevel.Full, ArcMotionPolicy.Decorations("system", ArcMotionLevel.Full, false));

        var css = LearnFastStyleSheet.BuildCss();
        Assert.Contains("linear(", css, StringComparison.Ordinal);
        Assert.Contains("@keyframes lf-cloud-drift", css, StringComparison.Ordinal);
        Assert.Contains(".lf-interactive-card:hover", css, StringComparison.Ordinal);
        Assert.Contains(".lf-rating-tile:hover", css, StringComparison.Ordinal);
        Assert.Contains(".lf-motion-off", css, StringComparison.Ordinal);
        Assert.Contains("Morph", ArcSpringStage.DescribeSpring(ArcSpring.Morph), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void DesktopActionsRemainVisibleAfterResizing(string language)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var page = new MainPage { InitialLanguage = language, InitialTab = MainPage.TabNewCourse };
        host.Mount(page);
        foreach (var width in new[] { 1024, 840, 1280 })
        {
            window.SetClientSize(new Size(width, 680));
            host.RunFrame();
            host.RunFrame();
            Assert.Equal(width, page.CurrentLayout.Viewport.WidthDp);
            var actions = Assert.Single(Descendants(host.Root.RootElement), e => e.Id == "desktop-actions");
            Assert.Equal(4, actions.ChildCount);
            Assert.All(actions.Children, button =>
            {
                var rect = button.GetBoundingClientRect();
                Assert.False(string.IsNullOrEmpty(button.AriaLabel));
                Assert.True(rect.Width > 0 && rect.X >= 0 && rect.Right <= width, $"{language} {width}: {button.AriaLabel} {rect}");
            });
            Assert.NotNull(host.Root.FocusManager.FocusedElement);
        }

        static IEnumerable<Element> Descendants(Element element) =>
            element.Children.SelectMany(child => Descendants(child).Prepend(child));
    }

    [Fact]
    public void PaperWashFollowsAspectRatioAndThemeAndRestoresTheSameColors()
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        using var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var daylight = Sample(ThemePalette.WarmPaper);
        var night = Sample(ThemePalette.PineInk);
        Assert.True(daylight.R > .75f && night.R < .35f);
        Assert.Equal(daylight, Sample(ThemePalette.WarmPaper));

        Color Sample(ThemePalette palette)
        {
            host.Mount(new WatercolorAtmosphereBackdrop { Palette = palette, MotionLevel = ArcMotionLevel.Off });
            var landscape = Measure(1024, 680);
            var portrait = Measure(680, 1024);
            // 径向光晕仍然是圆形，窗口旋转后同一相对位置的颜色会变化。
            Assert.NotEqual(landscape, portrait);
            Assert.Equal(landscape, Measure(1024, 680));
            return landscape;
        }

        Color Measure(int width, int height)
        {
            window.SetClientSize(new Size(width, height));
            host.RunFrame();
            using var image = host.CaptureSnapshot(1);
            Assert.NotNull(image);
            Assert.Equal((width, height), (image.Width, image.Height));
            // 在中央阅读区比较色带，避免把靠边的插画当作纸面。
            var color = image.GetPixel(width * 3 / 10, height / 2);
            Assert.NotEqual(color, image.GetPixel(width / 2, height * 3 / 5));
            return color;
        }
    }

    [Theory]
    [InlineData(false, false, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, false)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void BackdropCoversTheViewportWhenChangingDisplayScale(bool dark, bool software, bool animate)
    {
        using var session = new LearnFast.App.HeadlessSession();
        var platform = session.Platform;
        var options = new WindowOptions { Size = new Size(816, 552) };
        using var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        host.ClearColor = Color.Transparent;
        host.Root.Clock = new ManualUIClock();
        host.Mount(new WatercolorAtmosphereBackdrop
        {
            Palette = dark ? ThemePalette.PineInk : ThemePalette.WarmPaper,
            MotionLevel = animate ? ArcMotionLevel.Full : ArcMotionLevel.Off,
            SoftwareMode = software
        });
        foreach (var scale in new[] { 1f, 1.25f, 2f, 1f })
        {
            Assert.True(window.SetClientSizeAndScale(options.Size, scale));
            host.RunFrame();
            using var image = host.CaptureSnapshot();
            Assert.NotNull(image);
            Assert.Equal((int)(options.Size.Width * scale), image.Width);
            Assert.Equal((int)(options.Size.Height * scale), image.Height);
            // 透明清屏才能发现色带间的细缝。两边同时检查，避免漏掉靠近插画的边界。
            foreach (var x in new[] { 0, image.Width / 2, image.Width - 1 })
            {
                for (var y = 0; y < image.Height; y++)
                    Assert.True(image.GetPixel(x, y).IsOpaque, $"scale={scale}, x={x}, y={y}");
            }
            var center = image.GetPixel(image.Width / 2, image.Height / 2);
            Assert.True(dark ? center.R < .35f : center.R > .75f);
            Assert.NotEqual(center, image.GetPixel(image.Width / 2, 0));
            Assert.Equal(animate, ArcAmbientMotion.GetActiveCount(host.Root) > 0);
        }
    }

    [Theory]
    [InlineData(MainPage.TabToday, true, false, false)]
    [InlineData(MainPage.TabStudy, false, true, false)]
    [InlineData(MainPage.TabExam, true, false, false)]
    [InlineData(MainPage.TabToday, false, false, true)]
    [InlineData(MainPage.TabIngestReview, false, false, true)]
    public void EmptyPagesStopRequestingFramesWhenDecorationsAreDisabled(string tab, bool software, bool reduceMotion, bool preferStatic)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1024, 680) };
        using var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        using var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var clock = new ManualUIClock();
        host.Root.Clock = clock;
        host.Mount(new MainPage
        {
            SoftwareMode = software,
            PreferStaticDecorations = preferStatic,
            SystemPrefersReducedMotion = reduceMotion,
            AllowBackdropBlur = false,
            InitialTab = tab
        });
        for (var i = 0; i < 4; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(500));
            host.RunFrame();
        }

        // 空页也有插画。即使背景已经静止，遗漏一个无限动画仍会让整个窗口持续提交画面。
        var requests = 0;
        host.Root.FrameRequested += _ => requests++;
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(0, requests);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void HeadlessAdvancesArcMotionAndWatercolorBackdropAcrossTabTransitions(bool software, bool allowBlur)
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var topic = topics[0];
        var plan = new DailyPlanPayload(
            "2026-12-26",
            30,
            24,
            [new DailyPlanItemPayload(manifest.Id, "learn", topic.TopicId, topic.Lessons[0].Title, 12, 1.0, "主线推进")]);

        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast Arc Motion", Size = new Size(1280, 800) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var page = new MainPage
        {
            SoftwareMode = software,
            AllowBackdropBlur = allowBlur,
            Viewport = ViewportMetrics.DesktopDefault,
            InitialTab = MainPage.TabToday,
            InitialThemeMode = "warm_paper",
            TodayPlan = plan
        };

        host.Mount(page);
        host.RunFrame();
        Assert.Equal(!software, ArcAmbientMotion.GetActiveCount(host.Root) > 0);
        Assert.Equal(!software && allowBlur, host.PresentedFrame.HasBackdrop);

        // 触发切页弹簧动画并连续推进多帧，确认无异常且稳定渲染
        page.NavigateTo(MainPage.TabCourses);
        for (var i = 0; i < 6; i++)
        {
            host.RunFrame();
        }

        using var snap = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snap);
        Assert.Equal(1280, snap.Width);
        Assert.Equal(800, snap.Height);
    }

    [Theory]
    [InlineData(MainPage.TabToday, "warm_paper", 1280, 800, false)]
    [InlineData(MainPage.TabCourses, "warm_paper", 1280, 800, false)]
    [InlineData(MainPage.TabStudy, "warm_paper", 1280, 800, false)]
    [InlineData(MainPage.TabReview, "pine_ink", 1280, 800, false)]
    [InlineData(MainPage.TabSettings, "warm_paper", 1280, 800, false)]
    [InlineData(MainPage.TabToday, "warm_paper", 390, 844, true)]
    [InlineData(MainPage.TabStudy, "pine_ink", 1280, 800, true)]
    public void HeadlessRendersRefactoredAlignedViewsWithSvgAndDualThemes(
        string tab,
        string themeMode,
        int width,
        int height,
        bool isTouch)
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var topic = topics[0];
        var study = new StudyPageState(manifest, topic, topic.Lessons[0])
        {
            Mode = StudyWalkMode.Reading,
            ActiveCitationId = manifest.Citations.Keys.First()
        };
        var reviewSnap = new ReviewsSnapshotPayload
        {
            Cards = topic.Cards.ToDictionary(c => c.Id, c => new FsrsCardStatePayload { CardId = c.Id, DueUtc = DateTimeOffset.UtcNow })
        };
        var review = new ReviewSessionState(topic.Cards.ToDictionary(c => c.Id, StringComparer.Ordinal), reviewSnap, new Fsrs6Scheduler());
        review.LoadDailyQueue(DateTimeOffset.UtcNow, "2026-12-26");
        review.Flip();

        var plan = new DailyPlanPayload(
            "2026-12-26",
            30,
            24,
            [new DailyPlanItemPayload(manifest.Id, "learn", topic.TopicId, topic.Lessons[0].Title, 12, 1.0, "主线推进")]);

        var vp = new ViewportMetrics(
            width,
            height,
            DensityScale: isTouch ? 2.0 : 1.0,
            SafeArea: isTouch ? new SafeAreaInsets(Top: 28, Bottom: 20) : SafeAreaInsets.Zero,
            IsTouchPrimary: isTouch,
            HasHardwareKeyboard: !isTouch);

        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast G4", Size = new Size(width, height) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var page = new MainPage
        {
            SoftwareMode = true,
            Viewport = vp,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            TodayPlan = plan,
            StudyState = study,
            ReviewState = review
        };

        host.Mount(page);
        host.RunFrame();

        using var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(width, snapshot.Width);
        Assert.Equal(height, snapshot.Height);
    }
}
