using System.Collections.Concurrent;
using System.Globalization;
using AwA.Arc;
using AwAUI.Svg;
using AwAUI.UI;
using LearnFast.App.UI.Styles;

namespace LearnFast.App.UI.Illustrations;

/// <summary>
/// 全屏诗意「中国现代水印木刻 × 水彩留白」活画卷背景组件：
/// 致敬水印木刻的空灵构图、留白意境与自然生命力，色彩特意调轻调柔，让学习者在思考与翻页之间宛如置身艺术长卷：
/// - 暖纸晴岚（WarmPaper）：顶部柔和天青水彩林梢与白日晕 + 水平流云与掠空飞鸟群 + 左右两侧纤秀白桦树枝轻摇构框
///   + 中部大片宣纸月白留白承托思考 + 底部淡烟湖心小岛、轻柔水草荷花与上浮蒲公英微光种子；
/// - 松墨月岚（PineInk）：深邃靛蓝冬夜微光天幕 + 左侧覆雪疏枝水墨剪影轻摆 + 右侧静谧书院钟楼与呼吸暖黄窗灯
///   + 夜空静静飘落的细雪星尘。
/// 全层由 AwA.Arc 合成器动效实时驱动（零布局重排），并严格守护右下角 (1000, 650) 明暗像素测试契约。
/// </summary>
public sealed class WatercolorAtmosphereBackdrop : Component
{
    private static readonly ConcurrentDictionary<string, SvgDocument> WashCache = new(StringComparer.Ordinal);

    public required ThemePalette Palette { get; init; }
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;

    public static void ClearCaches() => WashCache.Clear();

    protected override Node Build()
    {
        var p = Palette;
        return p.IsDark ? BuildWinterNightTowerCanvas(p) : BuildBirchLakeDaylightCanvas(p);
    }

    /// <summary>
    /// 暖纸晴岚：水印木刻「晴空桦林 · 湖心晨思」构图（6 层有机透叠，中部留出大片通透宣纸天空供正文沉思阅读）。
    /// </summary>
    private Node BuildBirchLakeDaylightCanvas(ThemePalette p)
    {
        var skyCrownDoc = GetOrParse("art_day_sky_v3", BuildDaySkyCrownSvg);
        var cloudsBirdsDoc = GetOrParse("art_day_birds_v3", BuildDayCloudsAndBirdsSvg);
        var leftBirchesDoc = GetOrParse("art_day_birch_l_v3", BuildLeftBirchGroveSvg);
        var rightBirchesDoc = GetOrParse("art_day_birch_r_v3", BuildRightBirchGroveSvg);
        var lakeIslandDoc = GetOrParse("art_day_lake_v3", BuildLakeIslandBotanicalSvg);
        var sporesDoc = GetOrParse("art_day_spores_v3", BuildFloatingSeedsLightSvg);

        var backdrop = new Div
        {
            Style = "position: absolute; top: 0; left: 0; right: 0; bottom: 0; pointer-events: none; overflow: hidden; z-index: 0;"
        };

        // 1. 顶部水天青绿木刻林梢与柔光白日晕（致敬水印木刻天际线，贯通窗口最顶缘）
        if (skyCrownDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 0; left: 0; width: 100%; height: 210px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.AmbientBreathe,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(skyCrownDoc) { Width = 1440, Height = 210 }
                    }
                }
            });
        }

        // 2. 上中空水平木刻白云与掠空飞鸟群（轻盈滑翔，带来无限遐想与空间感）
        if (cloudsBirdsDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 38px; left: 8%; width: 84%; height: 230px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.BirdGlide,
                        AmplitudePx = 18f,
                        PeriodSeconds = 16.0,
                        PhaseOffset = 0.4,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(cloudsBirdsDoc) { Width = 1120, Height = 230 }
                    }
                }
            });
        }

        // 3. 左侧修长白桦树群与秋金点叶（自然画框，微风轻摆）
        if (leftBirchesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 24px; left: -12px; width: 220px; height: 760px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.TreeSway,
                        AmplitudePx = 4.5f,
                        PeriodSeconds = 9.2,
                        PhaseOffset = 0.0,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(leftBirchesDoc) { Width = 220, Height = 760 }
                    }
                }
            });
        }

        // 4. 右侧遥相呼应的孤直双桦与远梢（位于极右边缘，轻盈构框不遮正文且避开 1000,650 采样区）
        if (rightBirchesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 40px; right: -10px; width: 170px; height: 680px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.TreeSway,
                        AmplitudePx = 3.8f,
                        PeriodSeconds = 10.6,
                        PhaseOffset = 2.1,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(rightBirchesDoc) { Width = 170, Height = 680 }
                    }
                }
            });
        }

        // 5. 底部淡烟湖水、黛墨湖心小岛与柔美水草荷花（色彩极度柔和克制，右侧渐隐于月白留白）
        if (lakeIslandDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; left: 0; bottom: -6px; width: 1180px; height: 280px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.CloudDrift,
                        AmplitudePx = 5f,
                        PeriodSeconds = 15.0,
                        PhaseOffset = 1.4,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(lakeIslandDoc) { Width = 1180, Height = 280 }
                    }
                }
            });
        }

        // 6. 湖心岛上空轻盈升腾的白色蒲公英光絮与水彩草籽（微幅浮动，赋予画卷灵气）
        if (sporesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; left: 16%; bottom: 48px; width: 680px; height: 280px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.SporeRise,
                        AmplitudePx = 7f,
                        PeriodSeconds = 7.4,
                        PhaseOffset = 0.7,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(sporesDoc) { Width = 680, Height = 280 }
                    }
                }
            });
        }

        return backdrop;
    }

    /// <summary>
    /// 松墨月岚：致敬「雪夜书院钟楼 · 疏枝暖灯」木刻意境（静谧靛青夜幕 + 覆雪疏枝 + 呼吸暖灯钟楼 + 漫飘细雪星尘）。
    /// </summary>
    private Node BuildWinterNightTowerCanvas(ThemePalette p)
    {
        var nightSkyDoc = GetOrParse("art_night_sky_v3", BuildNightSkyWashSvg);
        var snowBranchDoc = GetOrParse("art_night_branch_v3", BuildSnowyBranchLeftSvg);
        var clockTowerDoc = GetOrParse("art_night_tower_v3", BuildClockTowerSilhouetteSvg);
        var towerGlowDoc = GetOrParse("art_night_glow_v3", BuildClockTowerLanternGlowSvg);
        var snowMotesDoc = GetOrParse("art_night_snow_v3", BuildNightSnowfallSvg);

        var backdrop = new Div
        {
            Style = "position: absolute; top: 0; left: 0; right: 0; bottom: 0; pointer-events: none; overflow: hidden; z-index: 0;"
        };

        // 1. 夜幕水墨笔触与月华云气
        if (nightSkyDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 0; left: 0; width: 100%; height: 320px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.CloudDrift,
                        AmplitudePx = 8f,
                        PeriodSeconds = 18.0,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(nightSkyDoc) { Width = 1440, Height = 320 }
                    }
                }
            });
        }

        // 2. 左侧蜿蜒伸展的覆雪冬枝水墨剪影（微风轻晃）
        if (snowBranchDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 18px; left: -14px; width: 320px; height: 520px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.TreeSway,
                        AmplitudePx = 4f,
                        PeriodSeconds = 11.0,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(snowBranchDoc) { Width = 320, Height = 520 }
                    }
                }
            });
        }

        // 3. 右侧静谧学府钟楼剪影与雪顶屋檐
        if (clockTowerDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; right: 24px; bottom: -6px; width: 380px; height: 520px; pointer-events: none;",
                Children = { new Svg(clockTowerDoc) { Width = 380, Height = 520 } }
            });
        }

        // 4. 钟楼表盘与书房窗口温暖呼吸的鹅黄灯光（独立层使用 ArcAmbientEffect.Breathe 呼吸摇曳！）
        if (towerGlowDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; right: 24px; bottom: -6px; width: 380px; height: 520px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.AmbientBreathe,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(towerGlowDoc) { Width = 380, Height = 520 }
                    }
                }
            });
        }

        // 5. 全景静静飘舞的细雪与遥远星点
        if (snowMotesDoc is not null)
        {
            backdrop.Children.Add(new Div
            {
                Style = "position: absolute; top: 20px; left: 6%; width: 88%; height: 680px; pointer-events: none;",
                Children =
                {
                    new ArcLivingFloat
                    {
                        MotionLevel = MotionLevel,
                        Mode = LivingFloatMode.SporeRise,
                        AmplitudePx = 6f,
                        PeriodSeconds = 9.0,
                        PhaseOffset = 1.1,
                        Style = "width: 100%; height: 100%;",
                        Child = new Svg(snowMotesDoc) { Width = 1180, Height = 680 }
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
    /// 暖纸顶部：水印木刻青碧水天色带 + 阴刻白线林梢（冷杉与桦梢）+ 柔光漫射白日晕，向下平滑消融进月白留白。
    /// </summary>
    private static string BuildDaySkyCrownSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1440 210">
          <defs>
            <linearGradient id="skyBand" x1="0%" y1="0%" x2="0%" y2="100%">
              <stop offset="0%" stop-color="#4EBEC4" stop-opacity="0.28"/>
              <stop offset="48%" stop-color="#6AC8CF" stop-opacity="0.16"/>
              <stop offset="78%" stop-color="#B9E3E0" stop-opacity="0.06"/>
              <stop offset="100%" stop-color="#FAF7EE" stop-opacity="0"/>
            </linearGradient>
            <radialGradient id="whiteSun" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#FFFFFF" stop-opacity="0.92"/>
              <stop offset="48%" stop-color="#FFFDF4" stop-opacity="0.54"/>
              <stop offset="100%" stop-color="#FFFDF4" stop-opacity="0"/>
            </radialGradient>
            <linearGradient id="farIsle" x1="0%" y1="0%" x2="100%" y2="0%">
              <stop offset="0%" stop-color="#C8DC7A" stop-opacity="0.34"/>
              <stop offset="60%" stop-color="#76C2AF" stop-opacity="0.24"/>
              <stop offset="100%" stop-color="#76C2AF" stop-opacity="0"/>
            </linearGradient>
          </defs>
          <rect x="0" y="0" width="1440" height="196" fill="url(#skyBand)"/>
          <circle cx="290" cy="52" r="46" fill="url(#whiteSun)"/>
          <circle cx="290" cy="52" r="16" fill="#FFFFFF" opacity="0.62"/>
          <path d="M40 128 Q98 92 162 118 Q210 100 264 128 Z" fill="url(#farIsle)"/>
          <g stroke="#FFFFFF" stroke-linecap="round" fill="none" opacity="0.58">
            <path d="M560 126 L560 18 M560 36 L538 22 M560 38 L582 24 M560 56 L534 42 M560 58 L586 44 M560 78 L530 64 M560 80 L590 66 M560 102 L536 90 M560 102 L584 90" stroke-width="1.5"/>
            <path d="M645 126 L645 8 M645 26 L618 12 M645 28 L672 14 M645 48 L612 32 M645 50 L678 34 M645 72 L608 56 M645 74 L682 58 M645 96 L614 82 M645 98 L676 84" stroke-width="1.7"/>
            <path d="M726 126 L726 24 M726 42 L706 30 M726 44 L746 32 M726 64 L702 52 M726 66 L750 54 M726 88 L704 76 M726 90 L748 78" stroke-width="1.4"/>
            <path d="M1110 124 L1110 16 M1110 38 L1084 20 M1110 42 L1136 22 M1110 66 L1076 48 M1110 68 L1144 50 M1110 92 L1082 78 M1110 94 L1138 80" stroke-width="1.5"/>
            <path d="M1196 124 L1196 28 M1196 50 L1174 36 M1196 52 L1218 38 M1196 76 L1170 62 M1196 78 L1222 64" stroke-width="1.3"/>
          </g>
          <path d="M0 128 Q260 124 540 127 Q920 130 1440 126" fill="none" stroke="#5FB6BC" stroke-width="1" opacity="0.22"/>
        </svg>
        """;

    /// <summary>
    /// 暖纸中上空：水平木刻云片与自左向右翩跹飞翔的自由鸟群（极具朝气与遐想空间）。
    /// </summary>
    private static string BuildDayCloudsAndBirdsSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1120 230">
          <g fill="#FFFFFF" opacity="0.62">
            <rect x="610" y="72" width="108" height="15" rx="7.5"/>
            <rect x="646" y="61" width="54" height="12" rx="6"/>
            <rect x="748" y="96" width="136" height="14" rx="7"/>
            <rect x="790" y="84" width="66" height="13" rx="6.5"/>
            <rect x="520" y="122" width="128" height="12" rx="6"/>
            <rect x="860" y="130" width="96" height="11" rx="5.5"/>
            <rect x="190" y="106" width="92" height="10" rx="5"/>
            <rect x="330" y="138" width="112" height="11" rx="5.5"/>
          </g>
          <g fill="none" stroke="#245368" stroke-linecap="round" stroke-linejoin="round" opacity="0.34">
            <path d="M350 96 Q356 89 362 95 Q368 88 375 94" stroke-width="1.7"/>
            <path d="M388 86 Q394 80 400 85 Q406 79 412 84" stroke-width="1.5"/>
            <path d="M418 106 Q424 99 430 105 Q436 99 443 104" stroke-width="1.6"/>
            <path d="M456 94 Q463 86 470 93 Q477 85 485 92" stroke-width="1.8"/>
            <path d="M498 112 Q504 106 510 111 Q516 105 523 110" stroke-width="1.5"/>
            <path d="M532 98 Q538 92 544 97 Q550 91 556 96" stroke-width="1.4"/>
            <path d="M622 68 Q628 62 634 67 Q640 61 646 66" stroke-width="1.5"/>
            <path d="M712 82 Q718 76 724 81 Q730 75 736 80" stroke-width="1.4"/>
            <path d="M842 54 Q849 47 856 53 Q863 46 870 52" stroke-width="1.7"/>
            <path d="M886 72 Q892 66 898 71 Q904 65 910 70" stroke-width="1.5"/>
            <path d="M936 62 Q941 57 946 61 Q951 56 957 60" stroke-width="1.3"/>
            <path d="M966 88 Q972 82 978 87 Q984 81 990 86" stroke-width="1.4"/>
          </g>
        </svg>
        """;

    /// <summary>
    /// 暖纸左侧：致敬北大荒套色木刻的高挑修长白桦树群，浅墨勾勒斑驳白树干、柔金树梢点叶与底部朱红灌木微影。
    /// </summary>
    private static string BuildLeftBirchGroveSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 220 760">
          <g opacity="0.28">
            <path d="M42 756 Q46 540 38 330 Q34 170 46 28" fill="none" stroke="#1E3A46" stroke-width="7" stroke-linecap="round"/>
            <path d="M42 756 Q46 540 38 330 Q34 170 46 28" fill="none" stroke="#FAF8F0" stroke-width="4.2" stroke-linecap="round"/>
            <path d="M90 756 Q82 520 96 300 Q104 150 92 14" fill="none" stroke="#1E3A46" stroke-width="6.2" stroke-linecap="round"/>
            <path d="M90 756 Q82 520 96 300 Q104 150 92 14" fill="none" stroke="#FAF8F0" stroke-width="3.6" stroke-linecap="round"/>
            <path d="M142 756 Q146 560 134 360 Q128 210 144 64" fill="none" stroke="#244858" stroke-width="4.8" stroke-linecap="round"/>
            <path d="M142 756 Q146 560 134 360 Q128 210 144 64" fill="none" stroke="#FAF8F0" stroke-width="2.6" stroke-linecap="round"/>
            <g stroke="#1E3A46" stroke-width="1.4" stroke-linecap="round">
              <line x1="36" y1="210" x2="42" y2="210"/><line x1="39" y1="274" x2="44" y2="274"/><line x1="38" y1="362" x2="43" y2="362"/>
              <line x1="41" y1="468" x2="47" y2="468"/><line x1="42" y1="580" x2="47" y2="580"/>
              <line x1="93" y1="168" x2="99" y2="168"/><line x1="95" y1="262" x2="100" y2="262"/><line x1="88" y1="392" x2="94" y2="392"/>
              <line x1="84" y1="510" x2="90" y2="510"/><line x1="86" y1="620" x2="92" y2="620"/>
              <path d="M40 160 Q18 134 10 102 M42 122 Q68 96 76 62 M94 146 Q68 118 60 82 M96 108 Q126 84 134 48 M136 226 Q112 198 106 168 M138 184 Q166 156 174 126" fill="none"/>
            </g>
          </g>
          <g fill="#DDB048" opacity="0.34">
            <circle cx="24" cy="96" r="6"/><circle cx="38" cy="74" r="5"/><circle cx="52" cy="52" r="7"/>
            <circle cx="66" cy="78" r="5"/><circle cx="78" cy="48" r="6"/><circle cx="96" cy="36" r="7"/>
            <circle cx="114" cy="64" r="6"/><circle cx="128" cy="42" r="5"/><circle cx="148" cy="84" r="6"/>
            <circle cx="164" cy="116" r="5"/><circle cx="124" cy="138" r="4.5"/><circle cx="64" cy="128" r="5"/>
            <circle cx="28" cy="144" r="4.5"/><circle cx="106" cy="98" r="5.5"/><circle cx="152" cy="150" r="4.5"/>
          </g>
          <g fill="#4E967E" opacity="0.20">
            <ellipse cx="32" cy="116" rx="14" ry="8"/><ellipse cx="104" cy="76" rx="18" ry="10"/>
            <ellipse cx="146" cy="124" rx="16" ry="9"/><ellipse cx="64" cy="240" rx="22" ry="12"/>
          </g>
          <g fill="#C9583C" opacity="0.22">
            <circle cx="26" cy="712" r="14"/><circle cx="54" cy="722" r="18"/><circle cx="88" cy="730" r="15"/>
            <circle cx="118" cy="738" r="12"/><circle cx="148" cy="742" r="10"/>
          </g>
        </svg>
        """;

    /// <summary>
    /// 暖纸右侧：两株遥相呼应的孤直细白桦与飘叶剪影，为开阔天空收束诗意右缘。
    /// </summary>
    private static string BuildRightBirchGroveSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 170 680">
          <g opacity="0.24">
            <path d="M114 676 Q108 460 118 250 Q122 126 112 22" fill="none" stroke="#1E3A46" stroke-width="5.2" stroke-linecap="round"/>
            <path d="M114 676 Q108 460 118 250 Q122 126 112 22" fill="none" stroke="#FAF8F0" stroke-width="2.8" stroke-linecap="round"/>
            <path d="M144 676 Q148 490 140 280 Q138 158 148 64" fill="none" stroke="#244858" stroke-width="4.2" stroke-linecap="round"/>
            <path d="M144 676 Q148 490 140 280 Q138 158 148 64" fill="none" stroke="#FAF8F0" stroke-width="2.2" stroke-linecap="round"/>
            <path d="M116 186 Q88 156 80 122 M118 134 Q142 108 150 78 M142 228 Q116 202 108 172" fill="none" stroke="#1E3A46" stroke-width="1.3" stroke-linecap="round"/>
          </g>
          <g fill="#DDB048" opacity="0.30">
            <circle cx="96" cy="96" r="5.5"/><circle cx="112" cy="54" r="6.5"/><circle cx="128" cy="82" r="5"/>
            <circle cx="144" cy="68" r="6"/><circle cx="84" cy="128" r="4.5"/><circle cx="122" cy="144" r="5"/>
            <circle cx="152" cy="116" r="4.5"/>
          </g>
          <g fill="#4E967E" opacity="0.16">
            <ellipse cx="116" cy="108" rx="18" ry="10"/><ellipse cx="142" cy="148" rx="14" ry="8"/>
          </g>
        </svg>
        """;

    /// <summary>
    /// 暖纸底部：致敬图一的水印木刻「淡蓝湖烟 · 黛色湖心小岛 · 水草莲影」——极度通透柔和，右侧自然淡出透明。
    /// </summary>
    private static string BuildLakeIslandBotanicalSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1180 280">
          <defs>
            <linearGradient id="lakeWash" x1="0%" y1="0%" x2="92%" y2="20%">
              <stop offset="0%" stop-color="#3F89B0" stop-opacity="0.20"/>
              <stop offset="52%" stop-color="#5BA2C2" stop-opacity="0.14"/>
              <stop offset="86%" stop-color="#8BC4D2" stop-opacity="0.04"/>
              <stop offset="100%" stop-color="#F5F2E9" stop-opacity="0"/>
            </linearGradient>
            <linearGradient id="islandInk" x1="0%" y1="0%" x2="0%" y2="100%">
              <stop offset="0%" stop-color="#152B34" stop-opacity="0.28"/>
              <stop offset="72%" stop-color="#1E3B46" stop-opacity="0.20"/>
              <stop offset="100%" stop-color="#3C7994" stop-opacity="0"/>
            </linearGradient>
            <radialGradient id="islandAura" cx="50%" cy="62%" r="52%">
              <stop offset="0%" stop-color="#48B8B0" stop-opacity="0.22"/>
              <stop offset="100%" stop-color="#48B8B0" stop-opacity="0"/>
            </radialGradient>
          </defs>
          <path d="M0 116 Q240 82 500 108 Q790 132 1080 176 L1080 280 L0 280 Z" fill="url(#lakeWash)"/>
          <ellipse cx="476" cy="174" rx="185" ry="76" fill="url(#islandAura)"/>
          <path d="M320 218 Q366 154 416 146 Q442 102 466 108 Q498 124 544 150 Q584 182 624 218 Z" fill="url(#islandInk)"/>
          <g stroke="#24576B" fill="none" stroke-linecap="round" opacity="0.22">
            <line x1="364" y1="228" x2="438" y2="228" stroke-width="1.3"/>
            <line x1="468" y1="236" x2="554" y2="236" stroke-width="1.2"/>
            <line x1="398" y1="246" x2="496" y2="246" stroke-width="1.1"/>
            <line x1="160" y1="210" x2="224" y2="210" stroke-width="1.1"/>
            <line x1="654" y1="222" x2="726" y2="222" stroke-width="1.1"/>
          </g>
          <g stroke="#205958" fill="none" stroke-linecap="round" opacity="0.28">
            <path d="M188 274 Q182 214 198 164 M198 164 Q186 152 174 160 M198 164 Q212 152 220 164" stroke-width="1.8"/>
            <path d="M224 274 Q228 220 218 176 M246 274 Q256 226 266 186" stroke-width="1.5"/>
            <path d="M684 274 Q692 204 716 152 M716 152 Q736 140 748 158 M716 152 Q698 138 688 152" stroke-width="1.7"/>
            <path d="M746 274 Q760 220 776 178 M792 274 Q808 232 824 196" stroke-width="1.4"/>
          </g>
          <g opacity="0.28">
            <ellipse cx="148" cy="214" rx="11" ry="11" fill="#D28E88"/>
            <circle cx="148" cy="214" r="4" fill="#E6B85C"/>
            <ellipse cx="176" cy="202" rx="9" ry="9" fill="#D28E88"/>
            <circle cx="176" cy="202" r="3.5" fill="#E6B85C"/>
            <path d="M362 256 Q374 234 388 256 Q374 268 362 256 Z" fill="#D9B24C"/>
            <path d="M388 256 Q400 232 414 256 Q400 268 388 256 Z" fill="#469682"/>
            <path d="M416 258 Q428 236 442 258 Q428 270 416 258 Z" fill="#D9B24C"/>
            <ellipse cx="758" cy="222" rx="8" ry="18" fill="#529B86"/>
            <ellipse cx="786" cy="232" rx="7" ry="16" fill="#D8AA4A"/>
          </g>
          <g fill="#FFFFFF" opacity="0.62">
            <ellipse cx="472" cy="144" rx="2.4" ry="6"/><ellipse cx="484" cy="138" rx="2.2" ry="5.5"/>
            <ellipse cx="496" cy="148" rx="2.3" ry="5.8"/><ellipse cx="462" cy="156" rx="2.1" ry="5"/>
            <ellipse cx="508" cy="158" rx="2" ry="5.2"/>
          </g>
        </svg>
        """;

    /// <summary>
    /// 暖纸飘浮微光草籽与蒲公英絮（致敬图一岛畔跃动的白色花絮点群，缓缓上浮微光）。
    /// </summary>
    private static string BuildFloatingSeedsLightSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 680 280">
          <g fill="#FFFFFF" opacity="0.72">
            <ellipse cx="292" cy="152" rx="2.5" ry="6.2"/><ellipse cx="308" cy="138" rx="2.2" ry="5.4"/>
            <ellipse cx="322" cy="126" rx="2.4" ry="5.8"/><ellipse cx="338" cy="142" rx="2" ry="5"/>
            <ellipse cx="348" cy="116" rx="2.3" ry="5.5"/><ellipse cx="364" cy="132" rx="2.1" ry="5.2"/>
            <ellipse cx="316" cy="102" rx="2" ry="4.8"/><ellipse cx="334" cy="92" rx="2.2" ry="5"/>
            <ellipse cx="356" cy="84" rx="1.9" ry="4.4"/><ellipse cx="378" cy="106" rx="2.1" ry="4.8"/>
            <circle cx="242" cy="166" r="3"/><circle cx="212" cy="138" r="2.2"/>
            <circle cx="424" cy="128" r="2.8"/><circle cx="468" cy="148" r="2.2"/>
          </g>
          <g fill="#E2B24E" opacity="0.40">
            <circle cx="272" cy="118" r="2.6"/><circle cx="392" cy="96" r="2.8"/>
            <circle cx="446" cy="112" r="2.2"/><circle cx="186" cy="164" r="2.4"/>
          </g>
        </svg>
        """;

    /// <summary>松墨冬夜顶部：水墨横扫笔触的深靛夜云与朦胧月晕。</summary>
    private static string BuildNightSkyWashSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1440 320">
          <defs>
            <radialGradient id="moonMist" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#8EC4E8" stop-opacity="0.22"/>
              <stop offset="60%" stop-color="#4A7EA8" stop-opacity="0.08"/>
              <stop offset="100%" stop-color="#121A26" stop-opacity="0"/>
            </radialGradient>
            <linearGradient id="nightCloud" x1="0%" y1="0%" x2="100%" y2="0%">
              <stop offset="0%" stop-color="#5E8EB8" stop-opacity="0"/>
              <stop offset="45%" stop-color="#76A8D4" stop-opacity="0.16"/>
              <stop offset="100%" stop-color="#5E8EB8" stop-opacity="0"/>
            </linearGradient>
          </defs>
          <circle cx="340" cy="92" r="140" fill="url(#moonMist)"/>
          <ellipse cx="780" cy="112" rx="340" ry="34" fill="url(#nightCloud)"/>
          <ellipse cx="1060" cy="168" rx="280" ry="26" fill="url(#nightCloud)"/>
          <ellipse cx="460" cy="186" rx="260" ry="24" fill="url(#nightCloud)"/>
        </svg>
        """;

    /// <summary>松墨冬夜左侧：致敬图三的覆雪水墨枯枝剪影（黑枝顶白雪，舒展清劲）。</summary>
    private static string BuildSnowyBranchLeftSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 520">
          <g fill="none" stroke-linecap="round" stroke-linejoin="round" opacity="0.48">
            <path d="M-6 410 Q86 382 146 290 Q198 212 246 116" stroke="#08101C" stroke-width="11"/>
            <path d="M84 360 Q144 334 218 326 Q256 322 292 298" stroke="#08101C" stroke-width="6.5"/>
            <path d="M124 316 Q116 238 128 164 Q134 114 118 54" stroke="#08101C" stroke-width="5.5"/>
            <path d="M168 248 Q216 218 272 198" stroke="#08101C" stroke-width="4.5"/>
            <path d="M56 378 Q42 290 66 202 Q78 156 54 98" stroke="#08101C" stroke-width="6"/>
          </g>
          <g fill="none" stroke="#DCEBF7" stroke-linecap="round" stroke-linejoin="round" opacity="0.34">
            <path d="M-4 405 Q84 378 143 286 Q195 208 244 112" stroke-width="3.2"/>
            <path d="M86 356 Q144 331 218 323 Q255 319 290 295" stroke-width="2.2"/>
            <path d="M122 314 Q114 236 126 162 Q132 112 116 52" stroke-width="2"/>
            <path d="M169 245 Q216 215 270 195" stroke-width="1.8"/>
            <path d="M54 374 Q40 288 64 200 Q76 154 52 96" stroke-width="2.1"/>
          </g>
        </svg>
        """;

    /// <summary>松墨冬夜右侧：静谧书院钟楼与覆雪屋檐剪影（低对比融入夜幕，不喧宾夺主）。</summary>
    private static string BuildClockTowerSilhouetteSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 380 520">
          <g fill="#0A1320" opacity="0.56">
            <path d="M188 32 L196 58 L212 72 L222 104 L224 274 L154 274 L156 104 L166 72 L182 58 Z"/>
            <path d="M62 298 L190 256 L336 298 L336 520 L62 520 Z"/>
            <path d="M266 266 Q304 246 346 274 L346 520 L256 520 Z"/>
          </g>
          <g fill="#C6DFF2" opacity="0.22">
            <path d="M170 72 Q188 58 208 72 Q188 76 170 72 Z"/>
            <path d="M64 298 L190 258 L334 298 L320 304 L190 268 L78 304 Z"/>
            <path d="M268 266 Q304 250 342 272 Q304 264 268 266 Z"/>
          </g>
        </svg>
        """;

    /// <summary>松墨冬夜右侧独立光层：钟楼金色表盘、温暖书房窗灯与门前灯晕（经 AwA.Arc 柔和呼吸闪烁）。</summary>
    private static string BuildClockTowerLanternGlowSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 380 520">
          <defs>
            <radialGradient id="clockHalo" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#F8CF6E" stop-opacity="0.52"/>
              <stop offset="55%" stop-color="#E6A942" stop-opacity="0.16"/>
              <stop offset="100%" stop-color="#E6A942" stop-opacity="0"/>
            </radialGradient>
            <radialGradient id="doorGlow" cx="50%" cy="50%" r="50%">
              <stop offset="0%" stop-color="#F7CE68" stop-opacity="0.34"/>
              <stop offset="65%" stop-color="#E8A93E" stop-opacity="0.08"/>
              <stop offset="100%" stop-color="#E8A93E" stop-opacity="0"/>
            </radialGradient>
          </defs>
          <circle cx="188" cy="144" r="46" fill="url(#clockHalo)"/>
          <circle cx="188" cy="144" r="14" fill="#F8D477" opacity="0.72"/>
          <line x1="188" y1="144" x2="188" y2="135" stroke="#162234" stroke-width="2" stroke-linecap="round"/>
          <line x1="188" y1="144" x2="195" y2="147" stroke="#162234" stroke-width="1.8" stroke-linecap="round"/>
          <g fill="#F6CE6E" opacity="0.62">
            <rect x="116" y="346" width="8" height="16" rx="2"/>
            <rect x="142" y="346" width="8" height="16" rx="2"/>
            <rect x="232" y="346" width="8" height="16" rx="2"/>
            <rect x="262" y="346" width="8" height="16" rx="2"/>
            <rect x="294" y="346" width="8" height="16" rx="2"/>
            <rect x="116" y="400" width="8" height="18" rx="2"/>
            <rect x="232" y="400" width="8" height="18" rx="2"/>
            <rect x="294" y="400" width="8" height="18" rx="2"/>
          </g>
          <ellipse cx="188" cy="462" rx="74" ry="34" fill="url(#doorGlow)"/>
        </svg>
        """;

    /// <summary>松墨冬夜漫天细雪与星光点点。</summary>
    private static string BuildNightSnowfallSvg() =>
        """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1180 680">
          <g fill="#E4F1FA" opacity="0.46">
            <circle cx="140" cy="84" r="2.2"/><circle cx="288" cy="142" r="1.8"/><circle cx="442" cy="68" r="2.4"/>
            <circle cx="614" cy="122" r="1.6"/><circle cx="776" cy="78" r="2.2"/><circle cx="942" cy="134" r="1.9"/>
            <circle cx="1064" cy="86" r="2.1"/><circle cx="192" cy="276" r="1.8"/><circle cx="516" cy="242" r="2"/>
            <circle cx="848" cy="264" r="1.8"/><circle cx="1012" cy="238" r="2.2"/><circle cx="364" cy="412" r="1.7"/>
            <circle cx="696" cy="396" r="2"/><circle cx="144" cy="514" r="2.1"/><circle cx="548" cy="546" r="1.8"/>
          </g>
          <g fill="#F4CC72" opacity="0.42">
            <path d="M512 92 L514.5 98 L520.5 100.5 L514.5 103 L512 109 L509.5 103 L503.5 100.5 L509.5 98 Z"/>
            <path d="M892 106 L894 111 L899 113 L894 115 L892 120 L890 115 L885 113 L890 111 Z"/>
          </g>
        </svg>
        """;
}