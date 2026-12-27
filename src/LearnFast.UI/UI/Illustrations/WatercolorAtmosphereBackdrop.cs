using System.Collections.Concurrent;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using LearnFast.App.UI.Styles;

namespace LearnFast.App.UI.Illustrations;

/// <summary>
/// 全屏博物馆级「中国现代水印木刻 × 水彩留白」活画卷背景组件：
/// 以手工雕塑感曲线、层次水彩渗化与大片空灵留白营造引人沉思与无限遐想的艺术氛围：
/// - 暖纸晴岚（WarmPaper · 晴空桦林·湖心晨思）：清透天青水彩天幕与阴刻细密林梢 + 柔光木刻白日晕
///   + 雕塑感卷云与翩跹掠空的飞鸟群 + 极左/极右纤秀渐细白桦林梢与秋金叶簇 + 底部淡烟水波、黛墨孤岛、婀娜水草荷花与上浮蒲公英微光絮；
/// - 松墨月岚（PineInk · 雪夜钟楼·疏枝暖灯）：深靛水墨笔触夜幕 + 左侧苍劲渐细覆雪梅桦枝桠 + 右侧优雅穹顶钟楼与温暖呼吸的鹅黄钟面/书房窗火 + 漫飘细雪星尘。
/// 全层由 AwA.Arc 合成器动效实时驱动（零布局重排），并严格守护 (1000, 650) 明暗像素测试契约。
/// </summary>
public sealed partial class WatercolorAtmosphereBackdrop : Component
{
    private static readonly ConcurrentDictionary<string, SvgDocument> WashCache = new(StringComparer.Ordinal);

    public required ThemePalette Palette { get; init; }
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;

    public static void ClearCaches() => WashCache.Clear();

    protected override Node Build()
    {
        var p = Palette;
        return p.IsDark ? BuildWinterNightTowerCanvas() : BuildBirchLakeDaylightCanvas();
    }

    /// <summary>暖纸晴岚：水印木刻「晴空桦林 · 湖心晨思」6 层活画卷。</summary>
    private Node BuildBirchLakeDaylightCanvas()
    {
        var skyCrownDoc = GetOrParse("art_day_sky_v4", BuildDaySkyCrownSvg);
        var cloudsBirdsDoc = GetOrParse("art_day_birds_v4", BuildDayCloudsAndBirdsSvg);
        var leftBirchesDoc = GetOrParse("art_day_birch_l_v4", BuildLeftBirchGroveSvg);
        var rightBirchesDoc = GetOrParse("art_day_birch_r_v4", BuildRightBirchGroveSvg);
        var lakeIslandDoc = GetOrParse("art_day_lake_v4", BuildLakeIslandBotanicalSvg);
        var sporesDoc = GetOrParse("art_day_spores_v4", BuildFloatingSeedsLightSvg);

        var backdrop = new Div
        {
            Style = "position: absolute; top: 0; left: 0; right: 0; bottom: 0; pointer-events: none; overflow: hidden; z-index: 0;"
        };

        // 1. 顶部水天青碧色带、柔和点染白日与阴刻林梢剪影
        if (skyCrownDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 0; left: 0; width: 100%; height: 220px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.AmbientBreathe,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(skyCrownDoc) { Width = 1440, Height = 220 }
                    }
                }
            });
        }

        // 2. 晴空雕塑感流云与翩跹掠空的自由鸟群
        if (cloudsBirdsDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 34px; left: 6%; width: 88%; height: 240px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.BirdGlide,
                        AmplitudePx = 18f,
                        PeriodSeconds = 16.5,
                        PhaseOffset = 0.4,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(cloudsBirdsDoc) { Width = 1180, Height = 240 }
                    }
                }
            });
        }

        // 3. 左侧自然收束的修长白桦林梢与暖金秋叶（贴近左缘，保留居中阅读区极致通透）
        if (leftBirchesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 18px; left: -14px; width: 186px; height: 780px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.TreeSway,
                        AmplitudePx = 4.2f,
                        PeriodSeconds = 9.4,
                        PhaseOffset = 0.0,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(leftBirchesDoc) { Width = 186, Height = 780 }
                    }
                }
            });
        }

        // 4. 右侧遥相呼应的纤秀双桦（收束极右缘，绝不遮挡内容且远离 1000,650 采样区）
        if (rightBirchesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 28px; right: -12px; width: 156px; height: 700px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.TreeSway,
                        AmplitudePx = 3.6f,
                        PeriodSeconds = 10.8,
                        PhaseOffset = 2.0,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(rightBirchesDoc) { Width = 156, Height = 700 }
                    }
                }
            });
        }

        // 5. 底部淡蓝水烟、黛墨湖心孤岛、婀娜水草与柔和荷莲（右侧羽化淡入留白）
        if (lakeIslandDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; left: 0; bottom: -4px; width: 1200px; height: 290px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.CloudDrift,
                        AmplitudePx = 4.5f,
                        PeriodSeconds = 16.0,
                        PhaseOffset = 1.4,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(lakeIslandDoc) { Width = 1200, Height = 290 }
                    }
                }
            });
        }

        // 6. 岛畔轻盈升腾的白色蒲公英光絮群（星火般激发遐想）
        if (sporesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; left: 16%; bottom: 44px; width: 680px; height: 290px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.SporeRise,
                        AmplitudePx = 7.5f,
                        PeriodSeconds = 7.6,
                        PhaseOffset = 0.8,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(sporesDoc) { Width = 680, Height = 290 }
                    }
                }
            });
        }

        return backdrop;
    }

    /// <summary>松墨月岚：「雪夜书院钟楼 · 疏枝暖灯」5 层活画卷。</summary>
    private Node BuildWinterNightTowerCanvas()
    {
        var nightSkyDoc = GetOrParse("art_night_sky_v4", BuildNightSkyWashSvg);
        var snowBranchDoc = GetOrParse("art_night_branch_v4", BuildSnowyBranchLeftSvg);
        var clockTowerDoc = GetOrParse("art_night_tower_v4", BuildClockTowerSilhouetteSvg);
        var towerGlowDoc = GetOrParse("art_night_glow_v4", BuildClockTowerLanternGlowSvg);
        var snowMotesDoc = GetOrParse("art_night_snow_v4", BuildNightSnowfallSvg);

        var backdrop = new Div
        {
            Style = "position: absolute; top: 0; left: 0; right: 0; bottom: 0; pointer-events: none; overflow: hidden; z-index: 0;"
        };

        // 1. 深靛水墨横扫夜云与朦胧月华
        if (nightSkyDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 0; left: 0; width: 100%; height: 340px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.CloudDrift,
                        AmplitudePx = 8f,
                        PeriodSeconds = 18.0,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(nightSkyDoc) { Width = 1440, Height = 340 }
                    }
                }
            });
        }

        // 2. 左侧苍劲多叉覆雪古枝水墨剪影
        if (snowBranchDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 10px; left: -12px; width: 340px; height: 540px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.TreeSway,
                        AmplitudePx = 3.6f,
                        PeriodSeconds = 11.4,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(snowBranchDoc) { Width = 340, Height = 540 }
                    }
                }
            });
        }

        // 3. 右侧优雅穹顶学府钟楼与雪檐（钟面立于开阔夜空高度，在所有页面皆清晰可赏）
        if (clockTowerDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; right: 8px; bottom: -4px; width: 380px; height: 640px; pointer-events: none;",
                Children = { new Svg(clockTowerDoc) { Width = 380, Height = 640 } }
            });
        }

        // 4. 钟楼金色表盘与书院温暖窗火（AwA.Arc 呼吸微光）
        if (towerGlowDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; right: 8px; bottom: -4px; width: 380px; height: 640px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.AmbientBreathe,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(towerGlowDoc) { Width = 380, Height = 640 }
                    }
                }
            });
        }

        // 5. 夜空漫舞的细雪与遥远星辰
        if (snowMotesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 20px; left: 6%; width: 88%; height: 700px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.SporeRise,
                        AmplitudePx = 6f,
                        PeriodSeconds = 9.2,
                        PhaseOffset = 1.1,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(snowMotesDoc) { Width = 1180, Height = 700 }
                    }
                }
            });
        }

        return backdrop;
    }

    private static SvgDocument? GetOrParse(string key, Func<string> factory)
    {
        if (WashCache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (!SvgDocument.TryParse(factory(), out var doc, out _) || doc is null)
        {
            return null;
        }

        WashCache[key] = doc;
        return doc;
    }

    /// <summary>
    /// 暖纸顶部：水印木刻青碧天幕 + 柔和散点白日晕 + 舒展不对称阴刻细密林梢与远岸微黄小坡（告别机械鱼骨直线）。
    /// </summary>
    private static string BuildDaySkyCrownSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1440 220">
          <defs>
            <linearGradient id="skyBand4" x1="0%" y1="0%" x2="0%" y2="100%">
              <stop offset="0%" stop-color="#48BBC2" stop-opacity="0.30"/>
              <stop offset="46%" stop-color="#69C7CE" stop-opacity="0.16"/>
              <stop offset="76%" stop-color="#BCE3E0" stop-opacity="0.06"/>
              <stop offset="100%" stop-color="#FAF7EE" stop-opacity="0"/>
            </linearGradient>
            <radialGradient id="whiteSun4" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#FFFFFF" stop-opacity="0.96"/>
              <stop offset="42%" stop-color="#FFFDF5" stop-opacity="0.58"/>
              <stop offset="76%" stop-color="#E7F6F5" stop-opacity="0.18"/>
              <stop offset="100%" stop-color="#FFFDF5" stop-opacity="0"/>
            </radialGradient>
            <linearGradient id="farBank4" x1="0%" y1="0%" x2="100%" y2="0%">
              <stop offset="0%" stop-color="#C9DD78" stop-opacity="0.34"/>
              <stop offset="55%" stop-color="#76C2B0" stop-opacity="0.24"/>
              <stop offset="100%" stop-color="#76C2B0" stop-opacity="0"/>
            </linearGradient>
          </defs>
          <rect x="0" y="0" width="1440" height="205" fill="url(#skyBand4)"/>
          <circle cx="276" cy="54" r="52" fill="url(#whiteSun4)"/>
          <circle cx="276" cy="54" r="15" fill="#FFFFFF" opacity="0.68"/>
          <g fill="#FFFFFF" opacity="0.54">
            <circle cx="248" cy="40" r="2"/><circle cx="302" cy="36" r="1.8"/><circle cx="308" cy="64" r="2.2"/>
            <circle cx="254" cy="74" r="1.6"/><circle cx="288" cy="28" r="1.5"/>
          </g>
          <path d="M24 134 Q78 100 138 118 Q182 94 236 124 Q276 116 318 134 Z" fill="url(#farBank4)"/>
          <path d="M326 134 Q358 112 396 124 Q426 114 456 134 Z" fill="#FFFFFF" opacity="0.26"/>
          <g stroke="#FFFFFF" stroke-linecap="round" fill="none" opacity="0.46">
            <path d="M566 132 Q568 78 562 24 M564 42 Q546 36 534 26 M565 48 Q584 40 594 30 M565 66 Q542 60 526 52 M565 72 Q588 64 602 54 M566 94 Q544 90 530 82 M566 98 Q586 92 598 84 M566 116 Q548 112 538 106" stroke-width="1.4"/>
            <path d="M642 132 Q646 66 638 8 M640 28 Q616 22 602 12 M642 32 Q668 24 684 14 M642 52 Q612 46 596 36 M643 58 Q672 50 688 40 M644 82 Q614 76 598 68 M644 86 Q674 80 688 70 M644 108 Q618 104 606 96 M644 112 Q670 106 682 98" stroke-width="1.6"/>
            <path d="M718 132 Q714 82 722 28 M720 48 Q702 42 692 34 M720 54 Q738 46 748 36 M718 76 Q698 70 688 62 M718 82 Q738 74 750 66 M718 104 Q702 98 692 92" stroke-width="1.3"/>
            <path d="M1088 130 Q1094 74 1082 18 M1085 40 Q1060 28 1046 14 M1086 48 Q1112 34 1126 18 M1088 74 Q1058 62 1042 46 M1088 78 Q1118 64 1134 48 M1088 104 Q1064 94 1052 82 M1088 108 Q1114 96 1126 84" stroke-width="1.5"/>
            <path d="M1176 130 Q1170 84 1182 32 M1178 56 Q1156 44 1144 32 M1178 62 Q1200 48 1212 36 M1176 88 Q1154 76 1142 66 M1176 92 Q1198 80 1210 68" stroke-width="1.3"/>
          </g>
          <g fill="#FFFFFF" opacity="0.34">
            <circle cx="1044" cy="24" r="9"/><circle cx="1056" cy="18" r="6"/><circle cx="1126" cy="28" r="7"/>
            <circle cx="534" cy="24" r="5"/><circle cx="684" cy="18" r="6"/>
          </g>
          <path d="M0 134 Q310 130 680 133 Q1060 136 1440 132" fill="none" stroke="#5FB6BC" stroke-width="1" opacity="0.22"/>
          <path d="M112 152 Q168 148 228 152 M248 164 Q292 162 340 165 M940 156 Q1016 152 1088 156" fill="none" stroke="#62B4BC" stroke-width="1.8" stroke-linecap="round" opacity="0.16"/>
        </svg>
        """;

    /// <summary>
    /// 暖纸中上空：手工雕塑感卷云（致敬图二水平层次云带）与 16 只大小错落、舒展掠空的飞鸟群。
    /// </summary>
    private static string BuildDayCloudsAndBirdsSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1180 240">
          <g fill="#FFFFFF" opacity="0.68">
            <path d="M642 84 C642 74 654 68 666 71 C672 60 692 58 702 68 C714 66 726 72 726 84 Z"/>
            <path d="M770 108 C770 98 784 92 798 96 C806 82 830 80 844 92 C858 88 874 96 876 108 Z"/>
            <path d="M518 134 C518 126 530 121 544 124 C554 114 574 114 584 123 C596 121 610 126 610 134 Z"/>
            <path d="M896 140 C896 133 908 128 920 131 C928 122 946 122 954 131 C964 129 976 134 976 140 Z"/>
            <path d="M236 114 C236 107 248 102 260 105 C268 96 286 96 294 105 C304 103 314 108 314 114 Z"/>
            <path d="M366 150 C366 144 378 140 390 143 C398 135 416 135 424 143 C434 141 444 145 444 150 Z"/>
          </g>
          <g fill="#214E62" opacity="0.34">
            <path d="M342 96 Q349 87 356 94 Q363 86 371 93 Q363 91 356 97 Q349 92 342 96 Z"/>
            <path d="M378 86 Q384 78 390 84 Q396 77 403 83 Q396 82 390 87 Q384 82 378 86 Z"/>
            <path d="M412 106 Q419 98 426 104 Q433 97 441 103 Q433 101 426 107 Q419 102 412 106 Z"/>
            <path d="M454 92 Q462 82 470 90 Q478 81 487 89 Q478 87 470 94 Q462 88 454 92 Z"/>
            <path d="M498 112 Q504 104 510 110 Q516 103 523 109 Q516 107 510 113 Q504 108 498 112 Z"/>
            <path d="M534 96 Q540 89 546 94 Q552 88 559 93 Q552 92 546 97 Q540 92 534 96 Z"/>
            <path d="M578 82 Q584 75 590 80 Q596 74 603 79 Q596 78 590 83 Q584 78 578 82 Z"/>
            <path d="M626 68 Q632 61 638 66 Q644 60 651 65 Q644 64 638 69 Q632 64 626 68 Z"/>
            <path d="M726 78 Q732 71 738 76 Q744 70 751 75 Q744 74 738 79 Q732 74 726 78 Z"/>
            <path d="M846 56 Q854 46 862 54 Q870 45 879 53 Q870 51 862 58 Q854 52 846 56 Z"/>
            <path d="M894 74 Q901 66 908 72 Q915 65 923 71 Q915 69 908 75 Q901 70 894 74 Z"/>
            <path d="M944 60 Q950 53 956 58 Q962 52 969 57 Q962 56 956 61 Q950 56 944 60 Z"/>
            <path d="M982 88 Q989 80 996 86 Q1003 79 1011 85 Q1003 83 996 89 Q989 84 982 88 Z"/>
          </g>
        </svg>
        """;

    /// <summary>
    /// 暖纸左侧：渐细雕塑感修长白桦树群（真实上细下粗弧度、斑驳木刻树皮刻痕、纤细枝桠、错落柳叶形秋金点叶与底部朱红花丛）。
    /// </summary>
    private static string BuildLeftBirchGroveSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 186 780">
          <g opacity="0.30">
            <path d="M30 778 C36 580 34 390 28 210 C26 126 32 66 36 20 L40 20 C38 68 34 128 36 212 C44 390 46 580 42 778 Z" fill="#FAF8F0" stroke="#1E3A46" stroke-width="1.3"/>
            <path d="M74 778 C70 560 80 350 86 170 C88 106 84 52 82 10 L86 10 C89 54 94 106 92 172 C88 352 82 560 85 778 Z" fill="#FAF8F0" stroke="#1E3A46" stroke-width="1.3"/>
            <path d="M116 778 C120 600 112 420 118 250 C120 176 124 116 128 64 L131 64 C128 118 125 178 124 252 C120 422 128 600 125 778 Z" fill="#FAF8F0" stroke="#244858" stroke-width="1.1"/>
            <g stroke="#1E3A46" stroke-linecap="round" fill="none">
              <path d="M31 180 L38 179 M32 254 L39 253 M35 344 L42 343 M38 456 L45 454 M36 568 L44 567" stroke-width="1.5"/>
              <path d="M84 138 L91 137 M85 228 L91 227 M81 334 L88 333 M77 460 L84 459 M75 586 L83 585" stroke-width="1.4"/>
              <path d="M119 294 L124 293 M117 418 L123 417 M120 536 L126 535" stroke-width="1.2"/>
              <path d="M32 146 Q14 118 8 82 M35 104 Q56 78 66 44 M86 128 Q62 96 54 58 M88 86 Q116 62 126 28 M120 218 Q98 186 92 152 M122 174 Q148 144 158 112 M124 134 Q108 106 106 76" stroke-width="1.2"/>
            </g>
          </g>
          <g fill="#D7A73B" opacity="0.38">
            <path d="M16 92 Q24 84 28 92 Q22 98 16 92 Z"/><path d="M28 68 Q38 60 42 70 Q34 76 28 68 Z"/>
            <path d="M44 46 Q56 40 58 50 Q50 56 44 46 Z"/><path d="M62 72 Q72 64 76 74 Q68 80 62 72 Z"/>
            <path d="M74 36 Q86 28 90 38 Q80 44 74 36 Z"/><path d="M96 54 Q108 46 112 56 Q102 62 96 54 Z"/>
            <path d="M114 32 Q126 24 130 34 Q120 40 114 32 Z"/><path d="M132 76 Q144 68 148 78 Q138 84 132 76 Z"/>
            <path d="M148 112 Q160 104 164 114 Q154 120 148 112 Z"/><path d="M104 128 Q116 120 120 130 Q110 136 104 128 Z"/>
            <path d="M52 116 Q62 108 66 118 Q58 124 52 116 Z"/><path d="M22 132 Q32 124 36 134 Q28 140 22 132 Z"/>
          </g>
          <g fill="#458F79" opacity="0.20">
            <path d="M12 114 Q28 98 48 112 Q30 124 12 114 Z"/>
            <path d="M76 76 Q98 60 118 76 Q98 88 76 76 Z"/>
            <path d="M118 128 Q138 112 158 126 Q138 138 118 128 Z"/>
            <path d="M44 232 Q66 218 86 232 Q64 244 44 232 Z"/>
          </g>
          <g fill="#C6553A" opacity="0.22">
            <path d="M6 742 Q22 708 42 732 Q58 704 80 738 Q98 720 118 748 Q134 736 150 762 L6 778 Z"/>
          </g>
        </svg>
        """;

    /// <summary>暖纸右侧：极右缘两株纤秀渐细孤桦与飘叶剪影。</summary>
    private static string BuildRightBirchGroveSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 156 700">
          <g opacity="0.26">
            <path d="M106 698 C102 510 110 320 116 156 C118 98 114 48 112 16 L115 16 C118 50 122 98 120 158 C116 322 112 510 114 698 Z" fill="#FAF8F0" stroke="#1E3A46" stroke-width="1.2"/>
            <path d="M134 698 C138 520 132 340 136 184 C138 130 142 84 144 48 L146 48 C144 86 142 130 140 186 C138 342 144 520 141 698 Z" fill="#FAF8F0" stroke="#244858" stroke-width="1.1"/>
            <path d="M114 176 Q88 144 80 108 M116 122 Q138 96 146 66 M136 216 Q112 188 104 156" fill="none" stroke="#1E3A46" stroke-width="1.1" stroke-linecap="round"/>
          </g>
          <g fill="#D7A73B" opacity="0.34">
            <path d="M84 96 Q96 88 100 98 Q90 104 84 96 Z"/><path d="M104 52 Q116 44 120 54 Q110 60 104 52 Z"/>
            <path d="M122 80 Q134 72 138 82 Q128 88 122 80 Z"/><path d="M138 64 Q148 56 152 66 Q144 72 138 64 Z"/>
            <path d="M98 142 Q110 134 114 144 Q104 150 98 142 Z"/>
          </g>
          <g fill="#458F79" opacity="0.16">
            <path d="M96 112 Q116 96 136 110 Q116 122 96 112 Z"/>
            <path d="M118 152 Q136 138 152 150 Q134 162 118 152 Z"/>
          </g>
        </svg>
        """;

    /// <summary>
    /// 暖纸底部：致敬图一的水印木刻「淡蓝湖雾 · 黛墨湖心孤岛 · 婀娜水草荷莲 · 水纹柔笔」，极富东方画韵与沉思静气。
    /// </summary>
    private static string BuildLakeIslandBotanicalSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 290">
          <defs>
            <linearGradient id="lakeWash4" x1="0%" y1="0%" x2="90%" y2="24%">
              <stop offset="0%" stop-color="#3E89B2" stop-opacity="0.22"/>
              <stop offset="48%" stop-color="#58A1C2" stop-opacity="0.15"/>
              <stop offset="82%" stop-color="#8EC6D2" stop-opacity="0.05"/>
              <stop offset="100%" stop-color="#F5F2E9" stop-opacity="0"/>
            </linearGradient>
            <linearGradient id="islandInk4" x1="0%" y1="0%" x2="0%" y2="100%">
              <stop offset="0%" stop-color="#142932" stop-opacity="0.34"/>
              <stop offset="68%" stop-color="#1B3945" stop-opacity="0.24"/>
              <stop offset="100%" stop-color="#3D7C96" stop-opacity="0"/>
            </linearGradient>
            <radialGradient id="islandAura4" cx="50%" cy="60%" r="52%">
              <stop offset="0%" stop-color="#44BCB4" stop-opacity="0.24"/>
              <stop offset="100%" stop-color="#44BCB4" stop-opacity="0"/>
            </radialGradient>
          </defs>
          <path d="M0 120 Q230 86 500 112 Q800 136 1100 182 L1100 290 L0 290 Z" fill="url(#lakeWash4)"/>
          <ellipse cx="486" cy="182" rx="200" ry="82" fill="url(#islandAura4)"/>
          <path d="M312 228 Q350 180 388 164 Q418 152 436 118 Q450 96 468 108 Q488 122 522 138 Q562 156 594 184 Q624 210 644 228 Z" fill="url(#islandInk4)"/>
          <g stroke="#24576B" fill="none" stroke-linecap="round" opacity="0.24">
            <path d="M342 236 Q408 232 468 236" stroke-width="1.4"/>
            <path d="M490 244 Q550 241 612 244" stroke-width="1.2"/>
            <path d="M388 254 Q456 250 532 254" stroke-width="1.2"/>
            <path d="M120 202 Q178 198 232 202" stroke-width="1.1"/>
            <path d="M670 218 Q736 214 796 218" stroke-width="1.1"/>
            <path d="M236 226 Q282 223 326 226" stroke-width="1"/>
          </g>
          <g stroke="#1D5556" fill="none" stroke-linecap="round" opacity="0.30">
            <path d="M182 286 Q172 228 190 174 Q194 160 176 154 M190 174 Q206 160 218 172" stroke-width="1.7"/>
            <path d="M206 286 Q216 234 204 188 Q200 172 216 164" stroke-width="1.4"/>
            <path d="M236 286 Q248 230 264 184 M254 218 Q272 204 282 194" stroke-width="1.4"/>
            <path d="M674 286 Q682 214 710 158 Q726 142 744 162 M710 158 Q690 144 676 160" stroke-width="1.7"/>
            <path d="M736 286 Q752 226 774 176 M758 214 Q778 200 792 192" stroke-width="1.4"/>
            <path d="M788 286 Q806 238 828 200" stroke-width="1.3"/>
          </g>
          <g opacity="0.32">
            <circle cx="138" cy="216" r="10" fill="#CE8782"/><circle cx="138" cy="216" r="3.6" fill="#E6B85C"/>
            <circle cx="164" cy="202" r="8.5" fill="#CE8782"/><circle cx="164" cy="202" r="3" fill="#E6B85C"/>
            <path d="M352 266 Q364 240 378 266 Q364 278 352 266 Z" fill="#D8AE48"/>
            <path d="M378 266 Q392 236 408 266 Q392 280 378 266 Z" fill="#3D9482"/>
            <path d="M408 268 Q420 242 436 268 Q420 280 408 268 Z" fill="#D8AE48"/>
            <path d="M388 258 Q392 246 398 258 Z" fill="#F8E7B2"/>
            <path d="M746 246 Q754 212 768 232 Q760 254 746 246 Z" fill="#469682"/>
            <path d="M776 254 Q786 222 798 242 Q788 262 776 254 Z" fill="#D5A644"/>
          </g>
          <g fill="#FFFFFF" opacity="0.66">
            <path d="M466 154 Q470 144 474 154 Q470 160 466 154 Z"/>
            <path d="M480 146 Q484 136 488 146 Q484 152 480 146 Z"/>
            <path d="M494 156 Q498 146 502 156 Q498 162 494 156 Z"/>
            <path d="M454 166 Q458 156 462 166 Q458 172 454 166 Z"/>
            <path d="M506 168 Q510 158 514 168 Q510 174 506 168 Z"/>
            <path d="M474 170 Q478 160 482 170 Q478 176 474 170 Z"/>
          </g>
        </svg>
        """;

    /// <summary>暖纸湖岛上空飘散的 24 枚微光蒲公英草籽与金色流萤点。</summary>
    private static string BuildFloatingSeedsLightSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 680 290">
          <g fill="#FFFFFF" opacity="0.76">
            <path d="M286 164 Q290 154 294 164 Q290 170 286 164 Z"/>
            <path d="M304 148 Q308 138 312 148 Q308 154 304 148 Z"/>
            <path d="M320 134 Q324 124 328 134 Q324 140 320 134 Z"/>
            <path d="M336 150 Q340 140 344 150 Q340 156 336 150 Z"/>
            <path d="M348 122 Q352 112 356 122 Q352 128 348 122 Z"/>
            <path d="M366 138 Q370 128 374 138 Q370 144 366 138 Z"/>
            <path d="M312 108 Q316 98 320 108 Q316 114 312 108 Z"/>
            <path d="M332 94 Q336 84 340 94 Q336 100 332 94 Z"/>
            <path d="M356 84 Q360 74 364 84 Q360 90 356 84 Z"/>
            <path d="M380 108 Q384 98 388 108 Q384 114 380 108 Z"/>
            <path d="M294 124 Q298 115 302 124 Q298 129 294 124 Z"/>
            <path d="M344 106 Q348 97 352 106 Q348 111 344 106 Z"/>
            <circle cx="242" cy="176" r="2.8"/><circle cx="212" cy="144" r="2.2"/>
            <circle cx="424" cy="134" r="2.6"/><circle cx="468" cy="156" r="2.1"/>
          </g>
          <g fill="#E0AE46" opacity="0.44">
            <circle cx="272" cy="124" r="2.5"/><circle cx="394" cy="96" r="2.6"/>
            <circle cx="446" cy="116" r="2.1"/><circle cx="186" cy="168" r="2.3"/>
          </g>
        </svg>
        """;

    /// <summary>松墨冬夜顶部：水墨横扫笔触的深靛夜云与朦胧月晕。</summary>
    private static string BuildNightSkyWashSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1440 340">
          <defs>
            <radialGradient id="moonMist4" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#8BC4EA" stop-opacity="0.22"/>
              <stop offset="58%" stop-color="#4A7EA8" stop-opacity="0.08"/>
              <stop offset="100%" stop-color="#121A26" stop-opacity="0"/>
            </radialGradient>
            <linearGradient id="nightStreak4" x1="0%" y1="0%" x2="100%" y2="0%">
              <stop offset="0%" stop-color="#5E8EB8" stop-opacity="0"/>
              <stop offset="48%" stop-color="#7EB0DC" stop-opacity="0.16"/>
              <stop offset="100%" stop-color="#5E8EB8" stop-opacity="0"/>
            </linearGradient>
          </defs>
          <circle cx="330" cy="94" r="146" fill="url(#moonMist4)"/>
          <ellipse cx="780" cy="108" rx="360" ry="30" fill="url(#nightStreak4)"/>
          <ellipse cx="1060" cy="168" rx="290" ry="22" fill="url(#nightStreak4)"/>
          <ellipse cx="470" cy="190" rx="270" ry="20" fill="url(#nightStreak4)"/>
        </svg>
        """;

    /// <summary>松墨冬夜左侧：苍劲渐细多叉覆雪冬枝水墨剪影（粗干生细梢，雪线轻覆枝顶）。</summary>
    private static string BuildSnowyBranchLeftSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 340 540">
          <g fill="none" stroke-linecap="round" stroke-linejoin="round" opacity="0.52">
            <path d="M-8 424 Q82 396 144 300 Q196 218 242 122" stroke="#070E19" stroke-width="9.5"/>
            <path d="M144 300 Q188 264 252 246 Q284 236 312 214" stroke="#070E19" stroke-width="5"/>
            <path d="M118 330 Q106 248 122 170 Q130 118 112 56" stroke="#070E19" stroke-width="4.8"/>
            <path d="M122 170 Q152 134 176 92" stroke="#070E19" stroke-width="2.6"/>
            <path d="M196 218 Q242 184 288 164" stroke="#070E19" stroke-width="3.2"/>
            <path d="M62 390 Q46 300 72 210 Q84 162 60 98" stroke="#070E19" stroke-width="5.2"/>
            <path d="M72 210 Q40 176 22 132" stroke="#070E19" stroke-width="2.6"/>
            <path d="M84 374 Q142 350 210 344 Q248 340 282 318" stroke="#070E19" stroke-width="4.6"/>
          </g>
          <g fill="none" stroke="#DCEBF8" stroke-linecap="round" stroke-linejoin="round" opacity="0.40">
            <path d="M-6 419 Q80 392 141 296 Q193 214 240 118" stroke-width="2.6"/>
            <path d="M145 297 Q188 261 251 243 Q283 233 310 211" stroke-width="1.7"/>
            <path d="M116 328 Q104 246 120 168 Q128 116 110 54" stroke-width="1.7"/>
            <path d="M123 168 Q152 132 174 90" stroke-width="1.2"/>
            <path d="M197 215 Q242 181 286 161" stroke-width="1.3"/>
            <path d="M60 386 Q44 298 70 208 Q82 160 58 96" stroke-width="1.8"/>
            <path d="M86 371 Q142 347 209 341 Q247 337 280 315" stroke-width="1.6"/>
          </g>
        </svg>
        """;

    /// <summary>松墨冬夜右侧：致敬图三的优雅穹顶钟楼与叠层雪檐（钟顶立于开阔夜空高度）。</summary>
    private static string BuildClockTowerSilhouetteSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 380 640">
          <g fill="#0A1320" opacity="0.58">
            <line x1="234" y1="22" x2="234" y2="58" stroke="#0A1320" stroke-width="2.4"/>
            <path d="M234 52 C216 74 202 88 198 114 L270 114 C266 88 252 74 234 52 Z"/>
            <rect x="192" y="114" width="84" height="10" rx="3"/>
            <path d="M198 124 L270 124 L274 334 L194 334 Z"/>
            <path d="M98 370 L234 316 L368 370 L368 640 L98 640 Z"/>
            <path d="M126 356 Q162 332 198 356 L198 640 L126 640 Z"/>
            <path d="M276 348 Q318 324 364 354 L364 640 L276 640 Z"/>
          </g>
          <g fill="#C8E1F4" opacity="0.24">
            <path d="M204 94 Q234 74 264 94 Q234 86 204 94 Z"/>
            <path d="M190 116 L278 116 L274 121 L194 121 Z"/>
            <path d="M98 370 L234 318 L368 370 L352 377 L234 330 L114 377 Z"/>
            <path d="M278 348 Q318 328 360 352 Q318 342 278 348 Z"/>
          </g>
        </svg>
        """;

    /// <summary>松墨冬夜右侧光层：高悬夜空的温暖金色钟面、书房连排暖窗与门前雪地灯晕（AwA.Arc 呼吸微光）。</summary>
    private static string BuildClockTowerLanternGlowSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 380 640">
          <defs>
            <radialGradient id="clockHalo4" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#F9D476" stop-opacity="0.58"/>
              <stop offset="52%" stop-color="#E6A942" stop-opacity="0.18"/>
              <stop offset="100%" stop-color="#E6A942" stop-opacity="0"/>
            </radialGradient>
            <radialGradient id="doorGlow4" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#F8D26E" stop-opacity="0.38"/>
              <stop offset="65%" stop-color="#E8A93E" stop-opacity="0.09"/>
              <stop offset="100%" stop-color="#E8A93E" stop-opacity="0"/>
            </radialGradient>
          </defs>
          <circle cx="234" cy="174" r="52" fill="url(#clockHalo4)"/>
          <circle cx="234" cy="174" r="15" fill="#F9D87E" opacity="0.80"/>
          <line x1="234" y1="174" x2="234" y2="164" stroke="#142032" stroke-width="2" stroke-linecap="round"/>
          <line x1="234" y1="174" x2="242" y2="177" stroke="#142032" stroke-width="1.8" stroke-linecap="round"/>
          <g fill="#F7D172" opacity="0.66">
            <rect x="148" y="424" width="8" height="17" rx="3"/>
            <rect x="174" y="424" width="8" height="17" rx="3"/>
            <rect x="266" y="424" width="8" height="17" rx="3"/>
            <rect x="294" y="424" width="8" height="17" rx="3"/>
            <rect x="322" y="424" width="8" height="17" rx="3"/>
            <rect x="148" y="482" width="8" height="19" rx="3"/>
            <rect x="266" y="482" width="8" height="19" rx="3"/>
            <rect x="322" y="482" width="8" height="19" rx="3"/>
          </g>
          <ellipse cx="234" cy="564" rx="84" ry="38" fill="url(#doorGlow4)"/>
        </svg>
        """;

    /// <summary>松墨冬夜漫天细雪与星芒。</summary>
    private static string BuildNightSnowfallSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1180 700">
          <g fill="#E4F1FA" opacity="0.48">
            <circle cx="140" cy="84" r="2.2"/><circle cx="288" cy="142" r="1.8"/><circle cx="442" cy="68" r="2.4"/>
            <circle cx="614" cy="122" r="1.6"/><circle cx="776" cy="78" r="2.2"/><circle cx="942" cy="134" r="1.9"/>
            <circle cx="1064" cy="86" r="2.1"/><circle cx="192" cy="276" r="1.8"/><circle cx="516" cy="242" r="2"/>
            <circle cx="848" cy="264" r="1.8"/><circle cx="1012" cy="238" r="2.2"/><circle cx="364" cy="412" r="1.7"/>
            <circle cx="696" cy="396" r="2"/><circle cx="144" cy="514" r="2.1"/><circle cx="548" cy="546" r="1.8"/>
          </g>
          <g fill="#F4CC72" opacity="0.46">
            <path d="M512 92 L514.5 98 L520.5 100.5 L514.5 103 L512 109 L509.5 103 L503.5 100.5 L509.5 98 Z"/>
            <path d="M892 106 L894 111 L899 113 L894 115 L892 120 L890 115 L885 113 L890 111 Z"/>
          </g>
        </svg>
        """;
}