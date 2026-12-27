using System.Collections.Concurrent;
using System.Globalization;
using AwAUI.Svg;
using LearnFast.App.State;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Watercolor;
using LearnFast.Core.Validation;
using LearnFast.Core.Diagrams;
using AwAUI.UI;
using LearnFast.App.UI.Styles;

namespace LearnFast.App.UI.Illustrations;

/// <summary>全仓复用的国风水彩绘本 × 经典课本双色矢量图标种类。</summary>
public enum UiIconKind
{
    Sun,
    Book,
    Star,
    Trophy,
    Owl,
    Search,
    Plus,
    Gear,
    Moon,
    Clock,
    Flame,
    Target,
    Cards,
    Compass,
    Sparkles,
    Camera,
    WaveChart,
    Puzzle,
    BarChart,
    Speaker,
    Lightbulb,
    Refresh,
    Sprout,
    Rocket,
    Play,
    Mic,
    Check
}

/// <summary>
/// 原创「国风水彩绘本 × 经典课本朝气插画」矢量图形引擎：
/// 彻底摆脱呆板黑框，以柔和水彩晕染光晕 + 轻盈彩墨笔触 + 朝气红日青峰与小猫头鹰书童为视觉核心，
/// 全部基于 AwAUI.Svg 原生矢量与渐变原语生成（零 filter/mask/text，100% NativeAOT 兼容）。
/// </summary>
public static class WatercolorIllustrations
{
    private const int MaxCacheEntries = 256;
    private static readonly ConcurrentDictionary<string, SvgDocument> DocumentCache = new(StringComparer.Ordinal);

    /// <summary>清空已解析的 SVG 缓存（供低内存回调调用）。</summary>
    public static void ClearCaches()
    {
        DocumentCache.Clear();
        WatercolorAtmosphereBackdrop.ClearCaches();
    }

    /// <summary>渲染套色水彩双色矢量图标（柔和色块晕染 + 清朗流畅笔触）。</summary>
    public static Node Icon(UiIconKind kind, string primaryHex, string? accentHex = null, int sizePx = 18)
    {
        var accent = accentHex ?? primaryHex;
        var key = $"wicon2|{kind}|{primaryHex}|{accent}";
        var doc = GetOrParse(key, () => BuildWoodcutIconSvg(kind, primaryHex, accent));
        return doc is not null
            ? new Svg(doc) { Width = sizePx, Height = sizePx }
            : new Div { Style = $"width: {sizePx}px; height: {sizePx}px; border-radius: 6px; background-color: {primaryHex};" };
    }

    /// <summary>渲染轻盈水彩滴珠风图标徽章（大圆角柔边 + 浅染柔光 + 极浅描边，彻底告别厚重方框）。</summary>
    public static Node IconBadge(UiIconKind kind, string bgHex, string primaryHex, string? accentHex = null, int boxSizePx = 38, int iconSizePx = 20, string? borderHex = null)
    {
        var borderRule = string.IsNullOrWhiteSpace(borderHex)
            ? string.Empty
            : $"border: 1px solid {ToSoftBorder(borderHex)};";
        return new Div
        {
            Style = $"width: {boxSizePx}px; height: {boxSizePx}px; border-radius: 12px; background-color: {bgHex}; {borderRule} box-shadow: 0 3px 10px rgba(96, 76, 44, 0.08); display: flex; align-items: center; justify-content: center; flex-shrink: 0; box-sizing: border-box;",
            Children = { Icon(kind, primaryHex, accentHex ?? primaryHex, iconSizePx) }
        };
    }

    /// <summary>渲染无硬框、水彩晕染融于纸面的「朝气红日 × 青山飞燕 × 展卷课本」插画（用于今日欢迎横幅与空状态）。</summary>
    public static Node MorningSunBookArt(ThemePalette p, int widthPx = 136, int heightPx = 92)
    {
        var key = $"wc_sunrise_v2|{p.ModeId}";
        var doc = GetOrParse(key, () => BuildMorningSunBookSvg(p));
        return doc is not null
            ? new Svg(doc) { Width = widthPx, Height = heightPx }
            : new Div { Style = $"width: {widthPx}px; height: {heightPx}px; border-radius: 14px; background-color: {p.OchreTint};" };
    }

    /// <summary>渲染无硬框、圆润灵动的「红领结小猫头鹰书童」水彩吉祥物（适合顶栏标志、学习页小导师与欢迎区）。</summary>
    public static Node OwlMascot(ThemePalette p, int sizePx = 56)
    {
        var key = $"wc_owl_v2|{p.ModeId}";
        var doc = GetOrParse(key, () => BuildWoodcutOwlSvg(p));
        return doc is not null
            ? new Svg(doc) { Width = sizePx, Height = sizePx }
            : new Div { Style = $"width: {sizePx}px; height: {sizePx}px; border-radius: 999px; background-color: {p.IndigoTint};" };
    }

    /// <summary>渲染柔和无黑框的水彩课本风格「单位圆与三角尺」教学插画（淡彩纸晕 + 明快红绿蓝向量 + 金星）。</summary>
    public static Node UnitCircleArt(ThemePalette p, double angleDegrees = 35.0, int widthPx = 280, int heightPx = 204)
    {
        var snappedAngle = Math.Round(angleDegrees / 5.0) * 5.0;
        var key = $"wc_uc_v2|{p.ModeId}|{snappedAngle.ToString("F0", CultureInfo.InvariantCulture)}";
        var doc = GetOrParse(key, () => BuildWoodcutUnitCircleSvg(p, snappedAngle));
        return doc is not null
            ? new Svg(doc) { Width = widthPx, Height = heightPx }
            : new Div { Style = $"width: {widthPx}px; height: {heightPx}px; border-radius: 14px; background-color: {p.Paper};" };
    }

    /// <summary>焦点只解析当前动画的图元或显式内置对象。旧课件缺少关联时仍展示旁白。</summary>
    public static Node? FilmFrameArt(ThemePalette p, ContentBlockPayload block, FilmFrameState frame,
        int widthPx = 280, int heightPx = 204)
    {
        if (block.Scenes is not { Count: > 0 } scenes || (uint)frame.SceneIndex >= scenes.Count) return null;
        var scene = scenes[frame.SceneIndex];
        if (LessonContent.ResolveDiagram(block) is { } spec && spec.Primitives.Any(part => part.PartId == scene.Focus))
        {
            // 数学坐标的旋转方向与 SVG 的 y 轴方向相反。
            var markup = DiagramSerializer.RenderToSvg(spec, BuiltinWatercolorObjects.ToCorePalette(p.ModeId),
                scene.Focus, frame with { RotationDeg = -frame.RotationDeg });
            return SvgDocument.TryParse(markup, out var doc, out _) && doc is not null
                ? new Svg(doc) { Width = widthPx, Height = heightPx } : null;
        }
        if (block.Kind != LearnFastDomainConstants.AssetSourceKinds.Builtin || block.Variant != "unit_circle") return null;
        var angle = scenes.Take(frame.SceneIndex + 1).LastOrDefault(s => s.Action == LearnFastDomainConstants.FilmActions.Spin)?.RotationDegrees ?? 0;
        if (scene.Action == LearnFastDomainConstants.FilmActions.Spin && frame.SceneLocalFrame < frame.SceneTotalFrames - 1)
            angle = frame.RotationDeg;
        var scale = frame.Scale * (1.0 + 0.04 * frame.GlowIntensity);
        return UnitCircleArt(p, angle, (int)Math.Round(widthPx * scale), (int)Math.Round(heightPx * scale));
    }

    /// <summary>渲染无黑框圆融水彩晕染课本封面插画（晴空水彩晕 + 单位圆 + 朝阳 + 青山）。</summary>
    public static Node CourseCoverArt(ThemePalette p, int sizePx = 84)
    {
        var key = $"wc_cover_v2|{p.ModeId}";
        var doc = GetOrParse(key, () => BuildCourseCoverSvg(p));
        return doc is not null
            ? new Svg(doc) { Width = sizePx, Height = sizePx }
            : new Div { Style = $"width: {sizePx}px; height: {sizePx}px; border-radius: 16px; background-color: {p.IndigoTint};" };
    }

    /// <summary>渲染带柔光晕的矢量圆环进度表（中间嵌套清晰数字百分比）。</summary>
    public static Node ProgressRing(ThemePalette p, double ratio, string accentHex, string centerLabel, int sizePx = 64)
    {
        var clamped = Math.Clamp(double.IsFinite(ratio) ? ratio : 0.0, 0.0, 1.0);
        var pctBucket = (int)Math.Round(clamped * 100.0);
        var key = $"wring2|{p.ModeId}|{accentHex}|{pctBucket}";
        var doc = GetOrParse(key, () => BuildProgressRingSvg(p, pctBucket / 100.0, accentHex));

        var container = new Div
        {
            Style = $"position: relative; width: {sizePx}px; height: {sizePx}px; flex-shrink: 0;"
        };
        if (doc is not null)
        {
            container.Children.Add(new Div
            {
                Style = "position: absolute; left: 0; top: 0; width: 100%; height: 100%; display: flex; align-items: center; justify-content: center;",
                Children = { new Svg(doc) { Width = sizePx, Height = sizePx } }
            });
        }

        container.Children.Add(new Div
        {
            Style = "position: absolute; left: 0; top: 0; width: 100%; height: 100%; display: flex; align-items: center; justify-content: center;",
            Children =
            {
                new Text(centerLabel)
                {
                    Style = $"font-size: 13px; font-weight: 700; color: {p.Ink}; font-variant-numeric: tabular-nums;"
                }
            }
        });
        return container;
    }

    /// <summary>渲染明快温润的金星成长行（无硬黑边，饱满柔和）。</summary>
    public static Node StarRow(ThemePalette p, int filledCount, int totalCount = 5, int starSizePx = 16)
    {
        var row = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 3px; flex-shrink: 0;" };
        var safeTotal = Math.Clamp(totalCount, 1, 10);
        var safeFilled = Math.Clamp(filledCount, 0, safeTotal);
        for (var i = 0; i < safeTotal; i++)
        {
            var isFilled = i < safeFilled;
            var key = $"wstar2|{p.ModeId}|{(isFilled ? 1 : 0)}";
            var doc = GetOrParse(key, () => BuildWoodcutStarSvg(p, isFilled));
            if (doc is not null)
            {
                row.Children.Add(new Svg(doc) { Width = starSizePx, Height = starSizePx });
            }
        }

        return row;
    }

    /// <summary>渲染温润水彩朱红圆章（用于课表节次、核心编号与通关印记）。</summary>
    public static Node RedSealStamp(ThemePalette p, string shortText, bool solid = false, int sizePx = 30)
    {
        var bg = solid
            ? $"linear-gradient(135deg, {p.Cinnabar} 0%, #D95A3A 100%)"
            : p.CinnabarTint;
        var fg = solid ? p.TextOnAccent : p.CinnabarText;
        var shadow = solid ? "0 4px 12px rgba(200, 62, 43, 0.24)" : "0 2px 6px rgba(200, 62, 43, 0.10)";
        var borderRule = solid ? "none" : $"1px solid {ToSoftBorder(p.Cinnabar)}";
        return new Div
        {
            Style = $"width: {sizePx}px; height: {sizePx}px; border-radius: 9px; background: {bg}; border: {borderRule}; box-shadow: {shadow}; display: flex; align-items: center; justify-content: center; flex-shrink: 0; box-sizing: border-box;",
            Children =
            {
                new Text(shortText)
                {
                    Style = $"font-size: 12px; font-weight: 700; color: {fg}; font-variant-numeric: tabular-nums;"
                }
            }
        };
    }

    private static string ToSoftBorder(string hex)
    {
        var clean = hex.Trim().TrimStart('#');
        if (clean.Length == 6
            && byte.TryParse(clean[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var r)
            && byte.TryParse(clean[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var g)
            && byte.TryParse(clean[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
        {
            return $"rgba({r}, {g}, {b}, 0.34)";
        }

        return hex;
    }

    private static SvgDocument? GetOrParse(string key, Func<string> factory)
    {
        if (DocumentCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var markup = factory();
        if (!SvgDocument.TryParse(markup, out var doc, out _) || doc is null)
        {
            return null;
        }

        if (DocumentCache.Count >= MaxCacheEntries)
        {
            DocumentCache.Clear();
        }

        DocumentCache[key] = doc;
        return doc;
    }

    /// <summary>
    /// 无硬框、水彩晕染融于纸面的「朝气红日 × 青山 × 展卷课本 × 纸燕」插画（viewBox 156×104）：
    /// 彻底去除黑色方框囚禁，以柔和径向水彩晕染 + 暖阳放射光 + 透叠青绿山峰 + 轻盈展卷课本营造明快朝气。
    /// </summary>
    private static string BuildMorningSunBookSvg(ThemePalette p)
    {
        var ink = p.IsDark ? "#E9E1CF" : "#343731";
        var sun = p.Cinnabar;
        var rays = p.Ochre;
        var hillBack = p.Indigo;
        var hillFront = p.Moss;
        var bookPage = p.Card;

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 156 104">
              <defs>
                <radialGradient id="msbGlow" cx="50%" cy="46%" r="52%">
                  <stop offset="0%" stop-color="{rays}" stop-opacity="0.44"/>
                  <stop offset="58%" stop-color="{sun}" stop-opacity="0.14"/>
                  <stop offset="100%" stop-color="{rays}" stop-opacity="0"/>
                </radialGradient>
                <radialGradient id="msbSky" cx="28%" cy="45%" r="48%">
                  <stop offset="0%" stop-color="{hillBack}" stop-opacity="0.22"/>
                  <stop offset="100%" stop-color="{hillBack}" stop-opacity="0"/>
                </radialGradient>
                <linearGradient id="msbSun" x1="0%" y1="0%" x2="100%" y2="100%">
                  <stop offset="0%" stop-color="#F2944B"/>
                  <stop offset="100%" stop-color="{sun}"/>
                </linearGradient>
                <linearGradient id="msbHill1" x1="0%" y1="0%" x2="0%" y2="100%">
                  <stop offset="0%" stop-color="{hillBack}" stop-opacity="0.72"/>
                  <stop offset="100%" stop-color="{hillBack}" stop-opacity="0.22"/>
                </linearGradient>
                <linearGradient id="msbHill2" x1="0%" y1="0%" x2="0%" y2="100%">
                  <stop offset="0%" stop-color="{hillFront}" stop-opacity="0.86"/>
                  <stop offset="100%" stop-color="{hillFront}" stop-opacity="0.30"/>
                </linearGradient>
              </defs>
              <ellipse cx="78" cy="52" rx="72" ry="46" fill="url(#msbGlow)"/>
              <ellipse cx="42" cy="56" rx="40" ry="30" fill="url(#msbSky)"/>
              <ellipse cx="118" cy="40" rx="28" ry="18" fill="{p.Indigo}" opacity="0.12"/>
              <line x1="78" y1="8" x2="78" y2="18" stroke="{rays}" stroke-width="2.4" stroke-linecap="round" opacity="0.88"/>
              <line x1="50" y1="15" x2="57" y2="23" stroke="{rays}" stroke-width="2.2" stroke-linecap="round" opacity="0.82"/>
              <line x1="106" y1="15" x2="99" y2="23" stroke="{rays}" stroke-width="2.2" stroke-linecap="round" opacity="0.82"/>
              <line x1="32" y1="33" x2="43" y2="38" stroke="{rays}" stroke-width="2.1" stroke-linecap="round" opacity="0.75"/>
              <line x1="124" y1="33" x2="113" y2="38" stroke="{rays}" stroke-width="2.1" stroke-linecap="round" opacity="0.75"/>
              <circle cx="78" cy="48" r="22" fill="{rays}" opacity="0.24"/>
              <circle cx="78" cy="48" r="17.5" fill="url(#msbSun)"/>
              <path d="M12 80 Q44 48 76 70 Q108 44 144 78 Q128 92 78 92 Q28 92 12 80 Z" fill="url(#msbHill1)"/>
              <path d="M16 84 Q52 60 86 78 Q116 64 142 82 Q122 95 78 95 Q34 95 16 84 Z" fill="url(#msbHill2)"/>
              <path d="M40 66 L78 74 L78 91 L40 83 Z" fill="{bookPage}" stroke="{ink}" stroke-width="1.6" stroke-linejoin="round"/>
              <path d="M116 66 L78 74 L78 91 L116 83 Z" fill="{bookPage}" stroke="{ink}" stroke-width="1.6" stroke-linejoin="round"/>
              <line x1="48" y1="73" x2="70" y2="77.5" stroke="{p.Indigo}" stroke-width="1.8" stroke-linecap="round" opacity="0.85"/>
              <line x1="48" y1="78.5" x2="66" y2="82" stroke="{p.Indigo}" stroke-width="1.5" stroke-linecap="round" opacity="0.65"/>
              <line x1="108" y1="73" x2="86" y2="77.5" stroke="{p.Cinnabar}" stroke-width="1.8" stroke-linecap="round" opacity="0.85"/>
              <line x1="108" y1="78.5" x2="90" y2="82" stroke="{p.Cinnabar}" stroke-width="1.5" stroke-linecap="round" opacity="0.65"/>
              <polygon points="114,20 137,13 124,28 122,22" fill="{bookPage}" stroke="{ink}" stroke-width="1.4" stroke-linejoin="round"/>
              <path d="M104 28 Q110 25 114 23" fill="none" stroke="{p.Indigo}" stroke-width="1.2" stroke-dasharray="2.5 2.5" opacity="0.6"/>
              <polygon points="{BuildStarPolygonPoints(28, 22, 6.2, 2.7)}" fill="{p.Ochre}"/>
              <circle cx="136" cy="46" r="3" fill="{p.Cinnabar}" opacity="0.55"/>
            </svg>
            """;
    }

    /// <summary>无硬框圆融水彩风「红领结学童小猫头鹰」吉祥物：柔光圆晕 + 灵动大眼 + 暖心红领结与展卷书本。</summary>
    private static string BuildWoodcutOwlSvg(ThemePalette p)
    {
        var ink = p.IsDark ? "#EAE2D0" : "#2D312C";
        var halo = p.IsDark ? "#335870" : "#F5C678";
        var featherTop = p.IsDark ? "#5BA2CA" : "#2C6E9E";
        var featherBot = p.IsDark ? "#3A7296" : "#1B4E76";
        var belly = p.Card;

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 84 84">
              <defs>
                <radialGradient id="owlHalo" cx="50%" cy="48%" r="50%">
                  <stop offset="0%" stop-color="{halo}" stop-opacity="0.46"/>
                  <stop offset="72%" stop-color="{halo}" stop-opacity="0.16"/>
                  <stop offset="100%" stop-color="{halo}" stop-opacity="0"/>
                </radialGradient>
                <linearGradient id="owlBody" x1="0%" y1="0%" x2="100%" y2="100%">
                  <stop offset="0%" stop-color="{featherTop}"/>
                  <stop offset="100%" stop-color="{featherBot}"/>
                </linearGradient>
              </defs>
              <circle cx="42" cy="42" r="40" fill="url(#owlHalo)"/>
              <circle cx="66" cy="18" r="3.2" fill="{p.Ochre}" opacity="0.72"/>
              <circle cx="16" cy="24" r="2.2" fill="{p.Moss}" opacity="0.58"/>
              <polygon points="22,27 25,13 37,22" fill="{featherTop}" stroke="{ink}" stroke-width="1.6" stroke-linejoin="round"/>
              <polygon points="62,27 59,13 47,22" fill="{featherTop}" stroke="{ink}" stroke-width="1.6" stroke-linejoin="round"/>
              <ellipse cx="42" cy="44" rx="23" ry="22.5" fill="url(#owlBody)" stroke="{ink}" stroke-width="1.7"/>
              <ellipse cx="42" cy="51" rx="14.5" ry="13.5" fill="{belly}"/>
              <circle cx="33" cy="35" r="8.6" fill="#FFFDF7" stroke="{ink}" stroke-width="1.7"/>
              <circle cx="51" cy="35" r="8.6" fill="#FFFDF7" stroke="{ink}" stroke-width="1.7"/>
              <circle cx="34.2" cy="35" r="4.0" fill="#1F2220"/>
              <circle cx="50.0" cy="35" r="4.0" fill="#1F2220"/>
              <circle cx="35.6" cy="33.3" r="1.5" fill="#FFFFFF"/>
              <circle cx="51.4" cy="33.3" r="1.5" fill="#FFFFFF"/>
              <ellipse cx="26" cy="43" rx="3.2" ry="1.8" fill="{p.Cinnabar}" opacity="0.34"/>
              <ellipse cx="58" cy="43" rx="3.2" ry="1.8" fill="{p.Cinnabar}" opacity="0.34"/>
              <polygon points="42,39.5 38,45.5 46,45.5" fill="{p.Ochre}" stroke="{ink}" stroke-width="1.3" stroke-linejoin="round"/>
              <polygon points="42,50 33,55.5 35,61 42,55.8 49,61 51,55.5" fill="{p.Cinnabar}"/>
              <path d="M23 59 L42 64.5 L42 74 L23 68.5 Z" fill="{p.Moss}" stroke="{ink}" stroke-width="1.4" stroke-linejoin="round"/>
              <path d="M61 59 L42 64.5 L42 74 L61 68.5 Z" fill="{p.Ochre}" stroke="{ink}" stroke-width="1.4" stroke-linejoin="round"/>
            </svg>
            """;
    }

    /// <summary>无黑框水彩圆融课本封面插画（96×96：柔和晴空水彩晕 + 单位圆 + 朝阳 + 翠山）。</summary>
    private static string BuildCourseCoverSvg(ThemePalette p)
    {
        var ink = p.IsDark ? "#E9E1CF" : "#343731";
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 96 96">
              <defs>
                <radialGradient id="covHalo" cx="46%" cy="46%" r="50%">
                  <stop offset="0%" stop-color="{p.Indigo}" stop-opacity="0.22"/>
                  <stop offset="65%" stop-color="{p.Ochre}" stop-opacity="0.16"/>
                  <stop offset="100%" stop-color="{p.Indigo}" stop-opacity="0"/>
                </radialGradient>
                <linearGradient id="covCircle" x1="0%" y1="0%" x2="100%" y2="100%">
                  <stop offset="0%" stop-color="{p.Card}" stop-opacity="0.95"/>
                  <stop offset="100%" stop-color="{p.IndigoTint}" stop-opacity="0.90"/>
                </linearGradient>
              </defs>
              <circle cx="48" cy="48" r="45" fill="url(#covHalo)"/>
              <circle cx="72" cy="23" r="10.5" fill="{p.Cinnabar}" opacity="0.88"/>
              <circle cx="72" cy="23" r="14.5" fill="{p.Ochre}" opacity="0.24"/>
              <circle cx="48" cy="52" r="27" fill="url(#covCircle)" stroke="{p.Indigo}" stroke-width="2.4"/>
              <line x1="15" y1="52" x2="81" y2="52" stroke="{ink}" stroke-width="1.4" stroke-linecap="round" opacity="0.72"/>
              <line x1="48" y1="19" x2="48" y2="83" stroke="{ink}" stroke-width="1.4" stroke-linecap="round" opacity="0.72"/>
              <polygon points="48,52 69,52 69,35" fill="{p.Ochre}" opacity="0.34"/>
              <line x1="48" y1="52" x2="69" y2="52" stroke="{p.Cinnabar}" stroke-width="3.2" stroke-linecap="round"/>
              <line x1="69" y1="52" x2="69" y2="35" stroke="{p.Moss}" stroke-width="3.2" stroke-linecap="round"/>
              <line x1="48" y1="52" x2="69" y2="35" stroke="{p.Indigo}" stroke-width="2.4" stroke-linecap="round"/>
              <polygon points="{BuildStarPolygonPoints(69, 35, 6.8, 3.0)}" fill="{p.Ochre}"/>
              <polygon points="14,82 37,82 14,62" fill="{p.Moss}" opacity="0.78"/>
              <polygon points="18,78 27,78 18,70" fill="{p.Card}" opacity="0.9"/>
            </svg>
            """;
    }

    /// <summary>无黑框柔光水彩数学课本单位圆教学插画（viewBox 280×204）。</summary>
    private static string BuildWoodcutUnitCircleSvg(ThemePalette p, double angleDeg)
    {
        var rad = angleDeg * Math.PI / 180.0;
        const double cx = 140.0;
        const double cy = 102.0;
        const double r = 68.0;
        var px = cx + r * Math.Cos(rad);
        var py = cy - r * Math.Sin(rad);
        const double arcR = 24.0;
        var ax = cx + arcR * Math.Cos(rad);
        var ay = cy - arcR * Math.Sin(rad);
        var largeArc = angleDeg > 180.0 ? 1 : 0;

        var f = (double v) => v.ToString("F1", CultureInfo.InvariantCulture);
        var ink = p.IsDark ? "#E8DFCD" : "#353A34";
        var grid = p.IsDark ? "rgba(150, 175, 190, 0.16)" : "rgba(30, 90, 138, 0.12)";
        var starPts = BuildStarPolygonPoints(px, py, outerR: 8.6, innerR: 3.8);

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 280 204">
              <defs>
                <radialGradient id="ucWashA" cx="35%" cy="35%" r="55%">
                  <stop offset="0%" stop-color="{p.Ochre}" stop-opacity="0.22"/>
                  <stop offset="100%" stop-color="{p.Ochre}" stop-opacity="0"/>
                </radialGradient>
                <radialGradient id="ucWashB" cx="70%" cy="62%" r="52%">
                  <stop offset="0%" stop-color="{p.Indigo}" stop-opacity="0.18"/>
                  <stop offset="100%" stop-color="{p.Indigo}" stop-opacity="0"/>
                </radialGradient>
                <radialGradient id="ucWashC" cx="24%" cy="80%" r="44%">
                  <stop offset="0%" stop-color="{p.Moss}" stop-opacity="0.18"/>
                  <stop offset="100%" stop-color="{p.Moss}" stop-opacity="0"/>
                </radialGradient>
              </defs>
              <ellipse cx="110" cy="78" rx="108" ry="76" fill="url(#ucWashA)"/>
              <ellipse cx="182" cy="118" rx="96" ry="72" fill="url(#ucWashB)"/>
              <ellipse cx="74" cy="148" rx="76" ry="52" fill="url(#ucWashC)"/>
              <line x1="72" y1="22" x2="72" y2="182" stroke="{grid}" stroke-width="1"/>
              <line x1="208" y1="22" x2="208" y2="182" stroke="{grid}" stroke-width="1"/>
              <line x1="34" y1="34" x2="246" y2="34" stroke="{grid}" stroke-width="1"/>
              <line x1="34" y1="170" x2="246" y2="170" stroke="{grid}" stroke-width="1"/>
              <circle cx="240" cy="30" r="10" fill="{p.Cinnabar}" opacity="0.82"/>
              <circle cx="240" cy="30" r="15" fill="{p.Ochre}" opacity="0.22"/>
              <circle cx="{f(cx + 3)}" cy="{f(cy + 3)}" r="{f(r)}" fill="{p.Indigo}" opacity="0.10"/>
              <circle cx="{f(cx)}" cy="{f(cy)}" r="{f(r)}" fill="{p.Card}" opacity="0.86" stroke="{p.Indigo}" stroke-width="2.6"/>
              <line x1="26" y1="{f(cy)}" x2="254" y2="{f(cy)}" stroke="{ink}" stroke-width="1.5" stroke-linecap="round" opacity="0.78"/>
              <polyline points="248,97 255,102 248,107" fill="none" stroke="{ink}" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" opacity="0.78"/>
              <line x1="{f(cx)}" y1="16" x2="{f(cx)}" y2="188" stroke="{ink}" stroke-width="1.5" stroke-linecap="round" opacity="0.78"/>
              <polyline points="135,22 140,15 145,22" fill="none" stroke="{ink}" stroke-width="1.5" stroke-linecap="round" stroke-linejoin="round" opacity="0.78"/>
              <path d="M {f(cx)} {f(cy)} L {f(cx + arcR)} {f(cy)} A {f(arcR)} {f(arcR)} 0 {largeArc} 0 {f(ax)} {f(ay)} Z" fill="{p.Ochre}" opacity="0.38"/>
              <path d="M {f(cx + arcR)} {f(cy)} A {f(arcR)} {f(arcR)} 0 {largeArc} 0 {f(ax)} {f(ay)}" fill="none" stroke="{p.Ochre}" stroke-width="2.2" stroke-linecap="round"/>
              <polygon points="{f(cx)},{f(cy)} {f(px)},{f(cy)} {f(px)},{f(py)}" fill="{p.Moss}" opacity="0.20"/>
              <line x1="{f(cx)}" y1="{f(cy)}" x2="{f(px)}" y2="{f(cy)}" stroke="{p.Cinnabar}" stroke-width="3.6" stroke-linecap="round"/>
              <line x1="{f(px)}" y1="{f(cy)}" x2="{f(px)}" y2="{f(py)}" stroke="{p.Moss}" stroke-width="3.6" stroke-linecap="round"/>
              <line x1="{f(cx)}" y1="{f(cy)}" x2="{f(px)}" y2="{f(py)}" stroke="{p.Indigo}" stroke-width="2.8" stroke-linecap="round"/>
              <circle cx="{f(cx)}" cy="{f(cy)}" r="4" fill="{p.Indigo}"/>
              <circle cx="{f(px)}" cy="{f(py)}" r="12" fill="{p.Ochre}" opacity="0.22"/>
              <polygon points="{starPts}" fill="{p.Ochre}"/>
              <polygon points="22,184 52,184 22,158" fill="{p.Moss}" opacity="0.74"/>
              <polygon points="27,179 39,179 27,168" fill="{p.Card}" opacity="0.88"/>
            </svg>
            """;
    }

    private static string BuildProgressRingSvg(ThemePalette p, double ratio, string accentHex)
    {
        const double cx = 32.0;
        const double cy = 32.0;
        const double r = 24.0;
        var f = (double v) => v.ToString("F2", CultureInfo.InvariantCulture);

        if (ratio <= 0.005)
        {
            return $"""
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
                  <circle cx="32" cy="32" r="24" fill="none" stroke="{p.Divider}" stroke-width="6"/>
                </svg>
                """;
        }

        if (ratio >= 0.995)
        {
            return $"""
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
                  <circle cx="32" cy="32" r="27" fill="{accentHex}" opacity="0.12"/>
                  <circle cx="32" cy="32" r="24" fill="none" stroke="{accentHex}" stroke-width="6"/>
                </svg>
                """;
        }

        var angle = ratio * Math.PI * 2.0 - Math.PI / 2.0;
        var ex = cx + r * Math.Cos(angle);
        var ey = cy + r * Math.Sin(angle);
        var large = ratio > 0.5 ? 1 : 0;

        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 64 64">
              <circle cx="32" cy="32" r="26.5" fill="{accentHex}" opacity="0.10"/>
              <circle cx="32" cy="32" r="24" fill="none" stroke="{p.SurfaceSubtle}" stroke-width="6"/>
              <path d="M 32 8 A 24 24 0 {large} 1 {f(ex)} {f(ey)}" fill="none" stroke="{accentHex}" stroke-width="6" stroke-linecap="round"/>
            </svg>
            """;
    }

    private static string BuildWoodcutStarSvg(ThemePalette p, bool filled)
    {
        var pts = BuildStarPolygonPoints(12.0, 12.0, outerR: 9.8, innerR: 4.5);
        var fill = filled ? p.Ochre : p.SurfaceSubtle;
        var stroke = filled ? p.OchreText : p.Border;
        return $"""
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
              <polygon points="{pts}" fill="{fill}" stroke="{stroke}" stroke-width="1.2" stroke-linejoin="round"/>
            </svg>
            """;
    }

    private static string BuildStarPolygonPoints(double cx, double cy, double outerR, double innerR)
    {
        var coords = new List<string>(10);
        for (var i = 0; i < 10; i++)
        {
            var r = (i % 2 == 0) ? outerR : innerR;
            var angle = -Math.PI / 2.0 + i * Math.PI / 5.0;
            var x = cx + r * Math.Cos(angle);
            var y = cy + r * Math.Sin(angle);
            coords.Add($"{x.ToString("F1", CultureInfo.InvariantCulture)},{y.ToString("F1", CultureInfo.InvariantCulture)}");
        }

        return string.Join(" ", coords);
    }

    /// <summary>柔和彩墨双色矢量图标：透明水彩衬色块 + 清朗圆润线条。</summary>
    private static string BuildWoodcutIconSvg(UiIconKind kind, string primary, string accent)
    {
        var body = kind switch
        {
            UiIconKind.Sun =>
                $"""
                <circle cx="12.6" cy="12.6" r="4.8" fill="{accent}" opacity="0.42"/>
                <circle cx="12" cy="12" r="4.5" fill="none" stroke="{primary}" stroke-width="1.9"/>
                <path d="M12 2.4V5M12 19V21.6M2.4 12H5M19 12H21.6M5.2 5.2L7 7M17 17L18.8 18.8M18.8 5.2L17 7M7 17L5.2 18.8" stroke="{primary}" stroke-width="1.9" stroke-linecap="round"/>
                """,
            UiIconKind.Play =>
                $"""
                <polygon points="7.5,5 19.5,12 7.5,19" fill="{primary}" stroke="{primary}" stroke-width="1.5" stroke-linejoin="round"/>
                """,
            UiIconKind.Book =>
                $"""
                <path d="M4.5 5.5C4.5 4.7 5.2 4 6 4H10.5C11.3 4 12 4.7 12 5.5V19C12 18.2 11.3 17.5 10.5 17.5H6C5.2 17.5 4.5 18.2 4.5 19V5.5Z" fill="{accent}" opacity="0.38" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                <path d="M19.5 5.5C19.5 4.7 18.8 4 18 4H13.5C12.7 4 12 4.7 12 5.5V19C12 18.2 12.7 17.5 13.5 17.5H18C18.8 17.5 19.5 18.2 19.5 19V5.5Z" fill="{accent}" opacity="0.18" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                """,
            UiIconKind.Star =>
                $"""
                <polygon points="{BuildStarPolygonPoints(12.6, 12.6, 8.8, 4.1)}" fill="{accent}" opacity="0.40"/>
                <polygon points="{BuildStarPolygonPoints(12, 12, 9.2, 4.3)}" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                """,
            UiIconKind.Trophy =>
                $"""
                <path d="M7.5 4.5H17.5V10.5C17.5 13 15.3 15 12.5 15C9.7 15 7.5 13 7.5 10.5V4.5Z" fill="{accent}" opacity="0.40"/>
                <path d="M7 4H17V10C17 12.8 14.8 15 12 15C9.2 15 7 12.8 7 10V4Z" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                <path d="M7 6H4.2C4.2 9 5.3 10.5 7 10.5M17 6H19.8C19.8 9 18.7 10.5 17 10.5M12 15V19.5M8 19.5H16" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linecap="round"/>
                """,
            UiIconKind.Owl =>
                $"""
                <rect x="5" y="5.5" width="15" height="14" rx="7" fill="{accent}" opacity="0.34"/>
                <rect x="4.5" y="5" width="15" height="14" rx="7" fill="none" stroke="{primary}" stroke-width="1.8"/>
                <circle cx="9.2" cy="11" r="2.2" fill="none" stroke="{primary}" stroke-width="1.6"/>
                <circle cx="14.8" cy="11" r="2.2" fill="none" stroke="{primary}" stroke-width="1.6"/>
                <polygon points="12,13.2 10.6,15.6 13.4,15.6" fill="{primary}"/>
                """,
            UiIconKind.Search =>
                $"""
                <circle cx="11.2" cy="11.2" r="5.8" fill="{accent}" opacity="0.28"/>
                <circle cx="10.5" cy="10.5" r="6" fill="none" stroke="{primary}" stroke-width="1.9"/>
                <line x1="15.2" y1="15.2" x2="20" y2="20" stroke="{primary}" stroke-width="2.1" stroke-linecap="round"/>
                """,
            UiIconKind.Plus =>
                $"""
                <line x1="12" y1="5" x2="12" y2="19" stroke="{primary}" stroke-width="2.2" stroke-linecap="round"/>
                <line x1="5" y1="12" x2="19" y2="12" stroke="{primary}" stroke-width="2.2" stroke-linecap="round"/>
                """,
            UiIconKind.Gear =>
                $"""
                <circle cx="12" cy="12" r="3.6" fill="{accent}" opacity="0.40" stroke="{primary}" stroke-width="1.8"/>
                <circle cx="12" cy="12" r="7.4" fill="none" stroke="{primary}" stroke-width="1.8" stroke-dasharray="3.2 2.5"/>
                """,
            UiIconKind.Moon =>
                $"""
                <path d="M18.5 14.5A7.5 7.5 0 0 1 9.5 5.5A7.5 7.5 0 1 0 18.5 14.5Z" fill="{accent}" opacity="0.38" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                """,
            UiIconKind.Clock =>
                $"""
                <circle cx="12.6" cy="12.6" r="8" fill="{accent}" opacity="0.32"/>
                <circle cx="12" cy="12" r="8.4" fill="none" stroke="{primary}" stroke-width="1.8"/>
                <path d="M12 7.2V12L15.4 13.8" fill="none" stroke="{primary}" stroke-width="1.9" stroke-linecap="round" stroke-linejoin="round"/>
                """,
            UiIconKind.Flame =>
                $"""
                <path d="M12.3 3C15 6.4 18.2 9.2 18.2 13.5C18.2 17.1 15.4 20 12 20C8.6 20 5.8 17.1 5.8 13.5C5.8 10.6 7.7 8.2 9.5 6.8C9.6 8.8 10.6 9.5 11.4 9.5C11.2 7.1 11.5 5 12.3 3Z" fill="{accent}" opacity="0.44" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                """,
            UiIconKind.Target =>
                $"""
                <circle cx="12" cy="12" r="8.4" fill="{accent}" opacity="0.28" stroke="{primary}" stroke-width="1.8"/>
                <circle cx="12" cy="12" r="4.8" fill="none" stroke="{primary}" stroke-width="1.7"/>
                <circle cx="12" cy="12" r="2" fill="{primary}"/>
                """,
            UiIconKind.Cards =>
                $"""
                <rect x="4.5" y="6.5" width="12" height="13.5" rx="2.5" fill="{accent}" opacity="0.38" stroke="{primary}" stroke-width="1.8"/>
                <path d="M9 4H17.5C18.9 4 20 5.1 20 6.5V16" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linecap="round"/>
                """,
            UiIconKind.Compass =>
                $"""
                <circle cx="12" cy="12" r="8.4" fill="{accent}" opacity="0.30" stroke="{primary}" stroke-width="1.8"/>
                <polygon points="15.8,8.2 13.5,13.5 8.2,15.8 10.5,10.5" fill="{primary}"/>
                """,
            UiIconKind.Sparkles =>
                $"""
                <path d="M12 3L14 8.8L19.8 10.8L14 12.8L12 18.5L10 12.8L4.2 10.8L10 8.8Z" fill="{accent}" opacity="0.40" stroke="{primary}" stroke-width="1.7" stroke-linejoin="round"/>
                <circle cx="18.6" cy="17.8" r="1.6" fill="{primary}"/>
                """,
            UiIconKind.Camera =>
                $"""
                <rect x="3.5" y="6.5" width="17" height="12.5" rx="2.8" fill="{accent}" opacity="0.32" stroke="{primary}" stroke-width="1.8"/>
                <circle cx="12" cy="12.8" r="3.4" fill="none" stroke="{primary}" stroke-width="1.8"/>
                <path d="M8.5 6.5L10 4.5H14L15.5 6.5" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                """,
            UiIconKind.WaveChart =>
                $"""
                <rect x="3.5" y="4.5" width="17" height="15" rx="2.8" fill="{accent}" opacity="0.26" stroke="{primary}" stroke-width="1.7"/>
                <polyline points="6,14.5 9.5,10 12.8,13 17.5,7.8" fill="none" stroke="{primary}" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
                """,
            UiIconKind.Puzzle =>
                $"""
                <rect x="4.5" y="4.5" width="15" height="15" rx="3" fill="{accent}" opacity="0.32" stroke="{primary}" stroke-width="1.8"/>
                <line x1="12" y1="4.5" x2="12" y2="19.5" stroke="{primary}" stroke-width="1.5"/>
                <line x1="4.5" y1="12" x2="19.5" y2="12" stroke="{primary}" stroke-width="1.5"/>
                """,
            UiIconKind.BarChart =>
                $"""
                <rect x="4.5" y="12.5" width="3.8" height="7" rx="1.2" fill="{accent}" opacity="0.50" stroke="{primary}" stroke-width="1.6"/>
                <rect x="10.1" y="8.5" width="3.8" height="11" rx="1.2" fill="{accent}" opacity="0.72" stroke="{primary}" stroke-width="1.6"/>
                <rect x="15.8" y="4.5" width="3.8" height="15" rx="1.2" fill="{primary}"/>
                """,
            UiIconKind.Speaker =>
                $"""
                <polygon points="4.5,9.5 8.5,9.5 13,5.5 13,18.5 8.5,14.5 4.5,14.5" fill="{accent}" opacity="0.40" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                <path d="M16 9C17.5 10.5 17.5 13.5 16 15M18.5 6.8C21 9.5 21 14.5 18.5 17.2" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linecap="round"/>
                """,
            UiIconKind.Lightbulb =>
                $"""
                <path d="M8.5 14.5C7 13.3 6.2 11.7 6.2 9.8C6.2 6.5 8.8 4 12 4C15.2 4 17.8 6.5 17.8 9.8C17.8 11.7 17 13.3 15.5 14.5L14.8 16.8H9.2L8.5 14.5Z" fill="{accent}" opacity="0.40" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                <line x1="9.6" y1="19.8" x2="14.4" y2="19.8" stroke="{primary}" stroke-width="1.9" stroke-linecap="round"/>
                """,
            UiIconKind.Refresh =>
                $"""
                <path d="M18.5 11.5A6.5 6.5 0 1 1 16.5 6.8" fill="none" stroke="{primary}" stroke-width="2" stroke-linecap="round"/>
                <polyline points="16.5,3.5 16.8,7.4 12.8,7.4" fill="none" stroke="{primary}" stroke-width="2" stroke-linecap="round" stroke-linejoin="round"/>
                """,
            UiIconKind.Sprout =>
                $"""
                <path d="M12 19.5V10.5" stroke="{primary}" stroke-width="2" stroke-linecap="round"/>
                <path d="M12 12.5C7.3 12.5 5.2 9.4 5.2 5.8C9.2 5.8 12 8.2 12 12.5Z" fill="{accent}" opacity="0.46" stroke="{primary}" stroke-width="1.7" stroke-linejoin="round"/>
                <path d="M12 11C16.7 11 18.8 7.9 18.8 4.3C14.8 4.3 12 6.8 12 11Z" fill="{accent}" opacity="0.46" stroke="{primary}" stroke-width="1.7" stroke-linejoin="round"/>
                """,
            UiIconKind.Rocket =>
                $"""
                <path d="M14.5 4.2C17.4 4.2 19.8 6.6 19.8 9.5C19.8 13.2 14.2 17 10.5 17.5L6.5 13.5C7 9.8 10.8 4.2 14.5 4.2Z" fill="{accent}" opacity="0.42" stroke="{primary}" stroke-width="1.8" stroke-linejoin="round"/>
                <circle cx="14.5" cy="9.5" r="1.7" fill="{primary}"/>
                <path d="M6.5 16.5L4.2 19.8L7.5 17.5" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linecap="round" stroke-linejoin="round"/>
                """,
            UiIconKind.Mic =>
                $"""
                <rect x="9" y="4" width="6" height="10" rx="3" fill="{accent}" opacity="0.40" stroke="{primary}" stroke-width="1.8"/>
                <path d="M6 11.5A6 6 0 0 0 18 11.5M12 17.5V20.5M9.2 20.5H14.8" fill="none" stroke="{primary}" stroke-width="1.8" stroke-linecap="round"/>
                """,
            _ =>
                $"""
                <polyline points="5.5,12.5 10,17 18.5,7.5" fill="none" stroke="{primary}" stroke-width="2.2" stroke-linecap="round" stroke-linejoin="round"/>
                """
        };

        return $"""<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">{body}</svg>""";
    }
}