using System.Globalization;
using AwA.Arc;
using AwA.Arc.Motion;
using AwAUI.UI;

namespace LearnFast.App.UI.Styles;

/// <summary>全仓动效等级的单一事实源：将设置字符串与系统减少动效偏好统一解析为 <see cref="ArcMotionLevel"/>。</summary>
public static class ArcMotionPolicy
{
    /// <summary>设置页展示顺序，与 ui-theme.json 存储值一致。</summary>
    public static IReadOnlyList<string> Options { get; } = ["system", "full", "reduced", "off"];

    /// <summary>软件绘制或宿主偏好静态装饰时，跟随系统默认只暂停无限循环的装饰动画，保留切页、翻卡和课内播放。
    /// 用户选择全部动效时仍可开启装饰，减弱和关闭时避免持续的背景运动。</summary>
    public static ArcMotionLevel Decorations(string? setting, ArcMotionLevel resolved, bool software, bool preferStatic = false) =>
        resolved == ArcMotionLevel.Full && ((!software && !preferStatic) || string.Equals(setting, "full", StringComparison.OrdinalIgnoreCase))
            ? ArcMotionLevel.Full : ArcMotionLevel.Off;

    public static ArcMotionLevel Resolve(string? setting, bool systemPrefersReducedMotion = false)
    {
        if (string.Equals(setting, "off", StringComparison.OrdinalIgnoreCase))
        {
            return ArcMotionLevel.Off;
        }

        if (string.Equals(setting, "reduced", StringComparison.OrdinalIgnoreCase))
        {
            return ArcMotionLevel.Reduced;
        }

        if (string.Equals(setting, "full", StringComparison.OrdinalIgnoreCase))
        {
            return ArcMotionLevel.Full;
        }

        return systemPrefersReducedMotion ? ArcMotionLevel.Reduced : ArcMotionLevel.Full;
    }

    /// <summary>返回根节点附加的动效 CSS 类名，确保 CSS 过渡与关键帧严格遵循用户动效偏好。</summary>
    public static string RootClassFor(ArcMotionLevel level, bool isDark)
    {
        var themeClass = isDark ? "lf-root lf-dark" : "lf-root lf-light";
        return level switch
        {
            ArcMotionLevel.Off => themeClass + " lf-motion-off",
            ArcMotionLevel.Reduced => themeClass + " lf-motion-reduced",
            _ => themeClass + " lf-motion-full"
        };
    }
}

/// <summary>
/// 统一注册基于 AwA.Arc 物理弹簧曲线（<see cref="SpringSpec.ToCssLinear"/>）的全局交互样式表：
/// 赋予全站按钮、卡片、任务行、导航胶囊、复习评分卡柔和弹簧悬停/按压反馈与轻量水彩呼吸关键帧。
/// </summary>
public static class LearnFastStyleSheet
{
    public const string SourceName = "learnfast.arc.motion.css";
    private static int _registered;

    public static void EnsureRegistered()
    {
        if (Interlocked.Exchange(ref _registered, 1) != 0)
        {
            return;
        }

        AppStyleSheets.RegisterOrUpdate(BuildCss(), SourceName);
    }

    /// <summary>生成嵌入 AwA.Arc 真实弹簧曲线的样式表文本（公开供自动化测试验证）。</summary>
    public static string BuildCss()
    {
        var snappy = ArcMotionPresets.Get(ArcSpring.Snappy).ToCssLinear(12);
        var gentle = ArcMotionPresets.Get(ArcSpring.Gentle).ToCssLinear(12);
        var morph = ArcMotionPresets.Get(ArcSpring.Morph).ToCssLinear(12);

        // AwAUI 0.3.28 默认的 Segoe UI 在多数 Linux 系统上不存在。每个新字形都会重试这个
        // 具体族名，长表单首次布局明显变慢。只声明通用族，让 fontconfig 处理缺字与用户偏好。
        // 上游缓存缺失族名后，可用中日韩设置页的首次切换耗时复核并移除此覆盖。
        var systemFonts = OperatingSystem.IsLinux() ? ".lf-root { font-family: system-ui, sans-serif; }" : string.Empty;

        // AwAUI.Controls 的 Slider 用轨道实际宽度换算指针位置。只有滑杆外框有宽度时，键盘可操作但拖动无效。
        return $$"""
            {{systemFonts}}
            .aw-slider { display:flex; align-items:center; height:36px; width:100%; padding:0 10px; box-sizing:border-box; cursor:pointer; }
            .aw-slider [data-slot="slider-track"] { width:100%; height:6px; border-radius:3px; background-color:{{ThemePalette.WarmPaper.Border}}; }
            .aw-slider [data-slot="slider-range"] { border-radius:3px; background-color:{{ThemePalette.WarmPaper.Indigo}}; }
            .aw-slider [data-slot="slider-thumb"] { width:16px; height:16px; border-radius:8px; background-color:{{ThemePalette.WarmPaper.Indigo}}; }
            .lf-dark .aw-slider [data-slot="slider-track"] { background-color:{{ThemePalette.PineInk.Border}}; }
            .lf-dark .aw-slider [data-slot="slider-range"], .lf-dark .aw-slider [data-slot="slider-thumb"] { background-color:{{ThemePalette.PineInk.Indigo}}; }
            @keyframes lf-cloud-drift {
              0% { transform: translateX(-10px) translateY(0px); }
              50% { transform: translateX(12px) translateY(-4px); }
              100% { transform: translateX(-10px) translateY(0px); }
            }
            @keyframes lf-wash-breathe {
              0% { opacity: 0.78; transform: scale(1.0); }
              50% { opacity: 1.0; transform: scale(1.03); }
              100% { opacity: 0.78; transform: scale(1.0); }
            }
            @keyframes lf-gentle-float {
              0% { transform: translateY(0px) rotate(0deg); }
              50% { transform: translateY(-3.5px) rotate(1.2deg); }
              100% { transform: translateY(0px) rotate(0deg); }
            }
            @keyframes lf-soft-rise {
              0% { opacity: 0.25; transform: translateY(8px) scale(0.99); }
              100% { opacity: 1.0; transform: translateY(0px) scale(1.0); }
            }
            .lf-btn {
              transition: transform 260ms {{snappy}}, box-shadow 240ms ease-out, background-color 180ms ease, border-color 180ms ease;
            }
            .lf-btn:hover {
              transform: translateY(-2px) scale(1.015);
            }
            .lf-btn:active {
              transform: translateY(0px) scale(0.97);
            }
            .lf-btn-disabled:hover,
            .lf-btn-disabled:active {
              transform: none;
            }
            .lf-interactive-card {
              transition: transform 300ms {{snappy}}, box-shadow 280ms ease-out, border-color 220ms ease, background-color 220ms ease;
            }
            .lf-interactive-card:hover {
              transform: translateY(-3px) scale(1.012);
              box-shadow: 0 14px 34px rgba(108, 84, 46, 0.13), 0 3px 10px rgba(108, 84, 46, 0.06);
            }
            .lf-interactive-card:active {
              transform: translateY(-1px) scale(0.985);
            }
            .lf-dark .lf-interactive-card:hover {
              box-shadow: 0 16px 36px rgba(0, 0, 0, 0.42), 0 3px 10px rgba(0, 0, 0, 0.22);
            }
            .lf-interactive-row {
              transition: transform 240ms {{gentle}}, background-color 180ms ease;
            }
            .lf-interactive-row:hover {
              background-color: rgba(230, 241, 248, 0.46);
              transform: translateX(4px);
            }
            .lf-dark .lf-interactive-row:hover {
              background-color: rgba(110, 181, 219, 0.12);
            }
            .lf-nav-pill {
              transition: transform 240ms {{snappy}}, background-color 200ms ease, box-shadow 220ms ease;
            }
            .lf-nav-pill:hover {
              background-color: rgba(230, 241, 248, 0.52);
              transform: translateY(-1px);
            }
            .lf-dark .lf-nav-pill:hover {
              background-color: rgba(110, 181, 219, 0.14);
            }
            .lf-nav-pill:active {
              transform: scale(0.96);
            }
            .lf-seg-item {
              transition: transform 220ms {{snappy}}, background-color 200ms ease, box-shadow 200ms ease;
            }
            .lf-seg-item:hover {
              transform: translateY(-1px);
            }
            .lf-seg-item:active {
              transform: scale(0.96);
            }
            .lf-flashcard {
              transition: transform 340ms {{morph}}, box-shadow 300ms ease-out;
            }
            .lf-flashcard:hover {
              transform: translateY(-3px);
              box-shadow: 0 16px 40px rgba(108, 84, 46, 0.14), 0 4px 12px rgba(108, 84, 46, 0.06);
            }
            .lf-dark .lf-flashcard:hover {
              box-shadow: 0 18px 42px rgba(0, 0, 0, 0.46);
            }
            .lf-flashcard:active {
              transform: scale(0.99);
            }
            .lf-rating-tile {
              transition: transform 260ms {{snappy}}, box-shadow 240ms ease-out;
            }
            .lf-rating-tile:hover {
              transform: translateY(-4px) scale(1.028);
              box-shadow: 0 12px 26px rgba(108, 84, 46, 0.14);
            }
            .lf-dark .lf-rating-tile:hover {
              box-shadow: 0 12px 26px rgba(0, 0, 0, 0.38);
            }
            .lf-rating-tile:active {
              transform: translateY(0px) scale(0.96);
            }
            .lf-pill-chip {
              transition: transform 220ms {{snappy}}, background-color 180ms ease;
            }
            .lf-pill-chip:hover {
              transform: translateY(-1.5px) scale(1.03);
            }
            .lf-pill-chip:active {
              transform: scale(0.96);
            }
            .lf-float-slow {
              animation: lf-gentle-float 5.2s ease-in-out infinite;
            }
            .lf-wash-breathe {
              animation: lf-wash-breathe 8.5s ease-in-out infinite;
            }
            .lf-cloud-drift {
              animation: lf-cloud-drift 13s ease-in-out infinite;
            }
            .lf-motion-reduced .lf-float-slow,
            .lf-motion-reduced .lf-cloud-drift,
            .lf-motion-off .lf-float-slow,
            .lf-motion-off .lf-wash-breathe,
            .lf-motion-off .lf-cloud-drift {
              animation: none;
            }
            .lf-motion-off .lf-btn,
            .lf-motion-off .lf-interactive-card,
            .lf-motion-off .lf-interactive-row,
            .lf-motion-off .lf-nav-pill,
            .lf-motion-off .lf-seg-item,
            .lf-motion-off .lf-flashcard,
            .lf-motion-off .lf-rating-tile,
            .lf-motion-off .lf-pill-chip {
              transition: none;
            }
            .lf-motion-off .lf-btn:hover,
            .lf-motion-off .lf-interactive-card:hover,
            .lf-motion-off .lf-interactive-row:hover,
            .lf-motion-off .lf-nav-pill:hover,
            .lf-motion-off .lf-flashcard:hover,
            .lf-motion-off .lf-rating-tile:hover,
            .lf-motion-off .lf-pill-chip:hover {
              transform: none;
            }
            """;
    }
}

/// <summary>AwA.Arc 物理动态氛围模式（服务于全屏水印木刻活画卷与轻盈插画）。</summary>
public enum LivingFloatMode
{
    /// <summary>轻盈上下浮动伴随极轻微俏皮倾角（适合小猫头鹰吉祥物与插画）。</summary>
    GentleBob,
    /// <summary>水平柔波云影缓漂（适合湖水烟波与夜幕流云）。</summary>
    CloudDrift,
    /// <summary>借助 <see cref="ArcAmbientMotion"/> 驱动的柔和呼吸光晕（适合天际白日与冬夜书院暖灯）。</summary>
    AmbientBreathe,
    /// <summary>林梢微风轻摆（适合白桦树群与冬夜覆雪疏枝）。</summary>
    TreeSway,
    /// <summary>掠空飞鸟与流云舒展滑翔（长周期横向微幅优雅漂移）。</summary>
    BirdGlide,
    /// <summary>蒲公英光絮与细雪轻盈浮沉。</summary>
    SporeRise
}

/// <summary>
/// 接入 AwA.Arc 真实合成器层动效（<see cref="ArcAmbientMotion"/> 与 <see cref="ArcCoalescedClock"/>）的灵动包装组件：
/// 直接驱动 GPU/软件合成层 <see cref="VisualProps"/>，零布局重排，严格响应 <see cref="ArcMotionLevel"/>。
/// </summary>
public sealed partial class ArcLivingFloat : Component
{
    private readonly Ref<Element> _targetRef = new();
    private IDisposable? _activeSubscription;

    public required Node Child { get; init; }
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public LivingFloatMode Mode { get; init; } = LivingFloatMode.GentleBob;
    public float AmplitudePx { get; init; } = 3.5f;
    public double PeriodSeconds { get; init; } = 5.4;
    public double PhaseOffset { get; init; }
    public string? Style { get; init; }
    public string? Class { get; init; }

    protected override void OnMount()
    {
        base.OnMount();
        SyncMotion();
    }

    protected override void OnUnmount()
    {
        StopMotion();
        base.OnUnmount();
    }

    protected override Node Build()
    {
        UseEffect(() =>
        {
            SyncMotion();
            return StopMotion;
        }, [MotionLevel, Mode, AmplitudePx, PeriodSeconds, PhaseOffset]);

        return new Div
        {
            Ref = _targetRef,
            Class = Class ?? string.Empty,
            Style = Style ?? "display: flex; align-items: center; justify-content: center; flex-shrink: 0;",
            Children = { Child }
        };
    }

    private void SyncMotion()
    {
        StopMotion();
        var root = Root;
        if (root is null || MotionLevel == ArcMotionLevel.Off)
        {
            _targetRef.Current?.ClearVisualOverride();
            return;
        }

        if (Mode == LivingFloatMode.AmbientBreathe)
        {
            _activeSubscription = ArcAmbientMotion.Attach(root, _targetRef, ArcAmbientEffect.Breathe, ArcAmbientEntrance.Fade);
            return;
        }

        // Reduced 模式下仅保留极轻呼吸透明度，不位移旋转，保护前庭敏感用户。
        var clock = root.Clock;
        if (clock is null)
        {
            return;
        }

        var startSeconds = clock.Now.TotalSeconds;
        var period = Math.Max(1.2, PeriodSeconds);
        var amp = MotionLevel == ArcMotionLevel.Reduced ? 0f : AmplitudePx;

        _activeSubscription = ArcCoalescedClock.Subscribe(root, () =>
        {
            var el = _targetRef.Current;
            if (el is null)
            {
                return;
            }

            var elapsed = clock.Now.TotalSeconds - startSeconds;
            var angle = (elapsed / period) * Math.PI * 2.0 + PhaseOffset;
            var wave = Math.Sin(angle);
            var cosWave = Math.Cos(angle * 0.5);

            var props = VisualProps.Identity;
            if (MotionLevel == ArcMotionLevel.Reduced)
            {
                props.Opacity = (float)(0.90 + 0.10 * (0.5 + 0.5 * wave));
            }
            else if (Mode == LivingFloatMode.CloudDrift)
            {
                props.TranslateX = (float)(wave * amp);
                props.TranslateY = (float)(cosWave * (amp * 0.28f));
                props.ScaleX = (float)(1.0 + 0.012 * wave);
                props.ScaleY = (float)(1.0 + 0.012 * wave);
                props.Opacity = (float)(0.90 + 0.10 * (0.5 + 0.5 * cosWave));
            }
            else if (Mode == LivingFloatMode.TreeSway)
            {
                props.TranslateX = (float)(wave * amp * 0.65f);
                props.RotationRad = (float)(wave * 0.012);
                props.OriginX = 0.5f;
                props.OriginY = 1.0f;
            }
            else if (Mode == LivingFloatMode.BirdGlide)
            {
                props.TranslateX = (float)(wave * amp);
                props.TranslateY = (float)(Math.Sin(angle * 2.0) * (amp * 0.18f));
                props.Opacity = (float)(0.86 + 0.14 * (0.5 + 0.5 * cosWave));
            }
            else if (Mode == LivingFloatMode.SporeRise)
            {
                props.TranslateX = (float)(cosWave * amp * 0.55f);
                props.TranslateY = (float)(-Math.Abs(wave) * amp);
                props.Opacity = (float)(0.72 + 0.28 * (0.5 + 0.5 * wave));
            }
            else
            {
                props.TranslateY = (float)(wave * amp);
                props.RotationRad = (float)(cosWave * 0.024);
                var s = (float)(1.0 + 0.016 * (0.5 + 0.5 * wave));
                props.ScaleX = s;
                props.ScaleY = s;
            }

            el.SetVisualOverride(in props);
        }, isStreamLoad: false);
    }

    private void StopMotion()
    {
        _activeSubscription?.Dispose();
        _activeSubscription = null;
        _targetRef.Current?.ClearVisualOverride();
    }
}

/// <summary>
/// 首次挂载立即显示。仅当 <see cref="TransitionKey"/> 变化时，用 <see cref="MotionValue"/> 驱动弹簧过渡。
/// </summary>
public sealed partial class ArcSpringStage : Component
{
    private readonly Ref<Element> _stageRef = new();
    private readonly MotionValue _progress = new(1.0);
    private string? _lastTransitionKey;

    // AwAUI 的生成器只会为 set 属性生成 AdoptProps。若 Child 为 init，父页面每次重绘
    // 都会卸载整棵子树，打断输入法、光标及正在执行的弹簧动画。
    public required string TransitionKey { get; set; }
    public required Node Child { get; set; }
    /// <summary>整页过渡只平移，避免为长表单生成整页的透明缩放层。卡片和学习步骤仍可缩放淡入。</summary>
    public bool IsPage { get; init; }
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public ArcSpring SpringPreset { get; init; } = ArcSpring.Morph;
    public float SlideDistancePx { get; init; } = 12f;
    public string? Style { get; init; }

    protected override void OnMount()
    {
        base.OnMount();
        _lastTransitionKey = TransitionKey;
        _progress.OnUpdate = ApplyVisual;
    }

    protected override void OnUnmount()
    {
        _progress.OnUpdate = null;
        _progress.Dispose();
        _stageRef.Current?.ClearVisualOverride();
        base.OnUnmount();
    }

    protected override Node Build()
    {
        UseEffect(() =>
        {
            if (_lastTransitionKey is null)
            {
                _lastTransitionKey = TransitionKey;
                return null;
            }

            if (string.Equals(_lastTransitionKey, TransitionKey, StringComparison.Ordinal))
            {
                return null;
            }

            _lastTransitionKey = TransitionKey;
            TriggerSpringTransition();
            return null;
        }, [TransitionKey, MotionLevel]);

        return new Div
        {
            Ref = _stageRef,
            Style = Style ?? "width: 100%; display: flex; flex-direction: column;",
            Children = { Child }
        };
    }

    private void TriggerSpringTransition()
    {
        var clock = Root?.Clock;
        if (clock is null || MotionLevel == ArcMotionLevel.Off || (IsPage && MotionLevel == ArcMotionLevel.Reduced))
        {
            _progress.Jump(1.0);
            _stageRef.Current?.ClearVisualOverride();
            return;
        }

        _progress.Jump(0.0);
        ApplyVisual(0.0);
        var preset = MotionLevel == ArcMotionLevel.Reduced ? ArcSpring.Quick : SpringPreset;
        _progress.AnimateTo(clock, 1.0, preset, onSettled: () => _stageRef.Current?.ClearVisualOverride());
    }

    private void ApplyVisual(double rawProgress)
    {
        var el = _stageRef.Current;
        if (el is null)
        {
            return;
        }

        var t = Math.Clamp(rawProgress, 0.0, 1.08);
        var props = VisualProps.Identity;
        if (MotionLevel == ArcMotionLevel.Reduced)
        {
            props.Opacity = (float)Math.Clamp(0.45 + 0.55 * t, 0.0, 1.0);
        }
        else
        {
            props.TranslateY = (float)((1.0 - t) * SlideDistancePx);
            if (!IsPage)
            {
                var scale = (float)(0.986 + 0.014 * t);
                props.ScaleX = scale;
                props.ScaleY = scale;
                props.Opacity = (float)Math.Clamp(0.32 + 0.68 * t, 0.0, 1.0);
            }
        }

        el.SetVisualOverride(in props);
    }

    /// <summary>返回当前物理弹簧进度（供自动化单元测试验证动效帧推进）。</summary>
    public double CurrentProgress => _progress.Peek();

    /// <summary>供单元测试/交互调试格式化弹簧物理参数摘要。</summary>
    public static string DescribeSpring(ArcSpring spring)
    {
        var spec = ArcMotionPresets.Get(spring);
        return string.Create(CultureInfo.InvariantCulture, $"{spring} (k={spec.Stiffness:F0}, ζ={spec.DampingRatio:F2})");
    }
}
