namespace LearnFast.App.UI.Styles;

/// <summary>
/// 中国现代水印木刻 × 诗意留白双主题语义色令牌：
/// - 暖纸晴岚（warm_paper）：致敬水印木刻晴空桦林与水天留白，以极柔和低饱和的天青微光、温润宣纸白、松针青黛与晨光暖金营造空灵沉思之境；
/// - 松墨月岚（pine_ink）：致敬雪夜钟楼与疏枝暖灯，以深邃靛蓝夜幕、月白霜枝与暖黄窗火营造静谧书院之境。
/// 全表面优先采用「轻透宣纸薄纱 + 细墨分割」取代厚重实心方块，让界面本身与全屏动态画卷浑然一体，同时保证全部语义文字 WCAG ≥ 4.5:1。
/// </summary>
public sealed record ThemePalette(
    string ModeId,
    string Paper,
    string Card,
    string Ink,
    string MutedInk,
    string Cinnabar,
    string Indigo,
    string Moss,
    string Ochre,
    string Border)
{
    public static ThemePalette WarmPaper { get; } = new(
        ModeId: "warm_paper",
        Paper: "#F5F2E9",
        Card: "#FCFBF6",
        Ink: "#1B262B",
        MutedInk: "#506168",
        Cinnabar: "#C04834",
        Indigo: "#1A607E",
        Moss: "#227564",
        Ochre: "#C9851A",
        Border: "#CED8D5");

    public static ThemePalette PineInk { get; } = new(
        ModeId: "pine_ink",
        Paper: "#121A26",
        Card: "#1A2433",
        Ink: "#EEF2F7",
        MutedInk: "#9EB0C4",
        Cinnabar: "#EB8373",
        Indigo: "#79BCE0",
        Moss: "#6AC9AA",
        Ochre: "#F4C662",
        Border: "#2D3C52");

    public bool IsDark => string.Equals(ModeId, "pine_ink", StringComparison.OrdinalIgnoreCase);

    /// <summary>凹槽/分段控件轨道实色基准。</summary>
    public string SurfaceSubtle => IsDark ? "#17202E" : "#E9EFEA";

    /// <summary>半透明轻透轨道底色（让底层水天画意自然透出）。</summary>
    public string SurfaceSubtleGlass => IsDark ? "rgba(20, 30, 44, 0.52)" : "rgba(232, 241, 239, 0.56)";

    /// <summary>欢迎区与插画区纯色基准（供对比度校验与回退）。</summary>
    public string HeroWash => IsDark ? "#182436" : "#F2F7F4";

    /// <summary>木刻插画与主视觉勾线墨色。</summary>
    public string WoodcutInk => IsDark ? "#E6ECF2" : "#1D2C33";

    /// <summary>实色分割线基准。</summary>
    public string Divider => IsDark ? "#28364A" : "#D6E0DC";

    /// <summary>水墨游丝级极浅分割线（用于无框留白排版）。</summary>
    public string DividerSoft => IsDark ? "rgba(164, 192, 224, 0.14)" : "rgba(38, 92, 108, 0.12)";

    /// <summary>柔和半透明外缘微线（仅作纸边光晕提示，绝不形成生硬方块框）。</summary>
    public string BorderSoft => IsDark ? "rgba(154, 188, 224, 0.18)" : "rgba(38, 98, 114, 0.14)";

    /// <summary>重点栏框与印章描边色。</summary>
    public string BorderStrong => IsDark ? "#445873" : "#9BB2B5";

    /// <summary>轻透宣纸薄纱面（用于学习卷面、列表与设置分区，柔和承托文字同时透出画卷韵味）。</summary>
    public string CardGlass => IsDark ? "rgba(22, 32, 46, 0.62)" : "rgba(253, 252, 247, 0.64)";

    /// <summary>更通透的薄雾轻纱（用于首页指标带、快捷索引与弱边界分区，几乎融于背景画）。</summary>
    public string VellumVeil => IsDark ? "rgba(20, 30, 45, 0.44)" : "rgba(252, 251, 246, 0.46)";

    /// <summary>专注阅读纸面（学习正文与复习诗笺略提不透明度，保障长时阅读舒适清晰）。</summary>
    public string ReadingPaper => IsDark ? "rgba(22, 32, 47, 0.76)" : "rgba(253, 252, 247, 0.78)";

    /// <summary>无底边硬线的浮空天幕顶栏渐变（让画卷天色直接贯通窗口最顶缘）。</summary>
    public string ChromeSkyFade => IsDark
        ? "linear-gradient(180deg, rgba(14, 22, 35, 0.74) 0%, rgba(14, 22, 35, 0.34) 72%, rgba(14, 22, 35, 0) 100%)"
        : "linear-gradient(180deg, rgba(244, 250, 249, 0.74) 0%, rgba(246, 249, 244, 0.36) 72%, rgba(245, 242, 233, 0) 100%)";

    /// <summary>移动端/平板侧轨与底栏半透明轻纱底色。</summary>
    public string ChromeGlass => IsDark ? "rgba(17, 25, 38, 0.74)" : "rgba(250, 250, 245, 0.72)";

    /// <summary>
    /// 全屏水印木刻天水留白底画：
    /// - 暖纸晴岚：顶部柔和天青水彩微光 → 中部大片温润宣纸月白留白（吸引沉思与无限遐想）→ 底部淡淡青蓝湖雾；
    /// - 松墨月岚：深邃靛青冬夜星空渐变，微透暖金远灯与月华晕染。
    /// 同步确保 (1000, 650) 采样点在暖纸下明净亮雅（R > 0.78, G > 0.78），在松墨下深沉静谧（R < 0.25, G < 0.25）。
    /// </summary>
    public string CanvasGradient => IsDark
        ? "radial-gradient(circle at 76% 74%, rgba(244, 198, 98, 0.14) 0%, rgba(244, 198, 98, 0) 36%), radial-gradient(circle at 22% 16%, rgba(62, 114, 162, 0.30) 0%, rgba(62, 114, 162, 0) 52%), linear-gradient(180deg, #0F1A2C 0%, #162438 36%, #142032 70%, #111A27 100%)"
        : "radial-gradient(circle at 22% 10%, rgba(92, 198, 206, 0.26) 0%, rgba(92, 198, 206, 0) 44%), radial-gradient(circle at 78% 12%, rgba(124, 196, 224, 0.24) 0%, rgba(124, 196, 224, 0) 46%), radial-gradient(circle at 46% 92%, rgba(78, 152, 184, 0.20) 0%, rgba(78, 152, 184, 0) 50%), linear-gradient(180deg, #DCF1F0 0%, #F2F6F1 17%, #FAF7EE 46%, #F5F2E7 78%, #EAEFE9 100%)";

    /// <summary>特色横幅/空状态的轻透水彩晕染底纹。</summary>
    public string HeroGradient => IsDark
        ? "linear-gradient(135deg, rgba(24, 38, 56, 0.66) 0%, rgba(22, 34, 48, 0.56) 55%, rgba(36, 34, 52, 0.62) 100%)"
        : "linear-gradient(135deg, rgba(232, 247, 246, 0.66) 0%, rgba(253, 251, 244, 0.68) 56%, rgba(246, 242, 228, 0.64) 100%)";

    /// <summary>复习诗笺闪卡的柔和月白/靛夜光晕渐变。</summary>
    public string FlashcardGradient => IsDark
        ? "linear-gradient(165deg, rgba(25, 37, 54, 0.80) 0%, rgba(18, 28, 42, 0.72) 100%)"
        : "linear-gradient(165deg, rgba(254, 253, 249, 0.84) 0%, rgba(244, 249, 246, 0.74) 100%)";

    /// <summary>极轻柔的雾面悬浮影（避免厚重黑影割裂画卷）。</summary>
    public string ShadowCard => IsDark
        ? "0 10px 30px rgba(4, 10, 20, 0.34), 0 1px 4px rgba(4, 10, 20, 0.18)"
        : "0 10px 30px rgba(32, 74, 88, 0.06), 0 1px 4px rgba(32, 74, 88, 0.03)";

    /// <summary>核心诗笺/焦点卡的静谧柔光影。</summary>
    public string ShadowHero => IsDark
        ? "0 14px 40px rgba(4, 10, 20, 0.42), 0 2px 8px rgba(4, 10, 20, 0.22)"
        : "0 14px 38px rgba(28, 72, 88, 0.08), 0 2px 8px rgba(28, 72, 88, 0.04)";

    /// <summary>移动端栏位轻投影。</summary>
    public string ShadowChrome => IsDark
        ? "0 4px 20px rgba(4, 10, 20, 0.26)"
        : "0 4px 18px rgba(30, 72, 86, 0.05)";

    /// <summary>天青主操作按钮柔和光晕。</summary>
    public string ShadowButtonPrimary => IsDark
        ? "0 4px 16px rgba(121, 188, 224, 0.24)"
        : "0 4px 16px rgba(26, 96, 126, 0.22)";

    /// <summary>松绿行动按钮柔和光晕。</summary>
    public string ShadowButtonSuccess => IsDark
        ? "0 4px 16px rgba(106, 201, 170, 0.24)"
        : "0 4px 16px rgba(34, 117, 100, 0.22)";

    /// <summary>实心强调按钮上的高对比文字色（全部 WCAG ≥ 4.5:1）。</summary>
    public string TextOnAccent => IsDark ? "#0F1722" : "#FDFCF8";

    /// <summary>暮紫点缀色（用于小导师与旁问）。</summary>
    public string Lavender => IsDark ? "#B7A0E6" : "#675096";

    /// <summary>高对比度语义文字色（全部通过浅染底 WCAG ≥ 4.5:1 自动校验）。</summary>
    public string OchreText => IsDark ? "#F7CC72" : "#875006";
    public string MossText => IsDark ? "#7AD6B8" : "#1A6354";
    public string CinnabarText => IsDark ? "#F39688" : "#A83222";
    public string LavenderText => IsDark ? "#C9B6F0" : "#513B7D";

    /// <summary>实心成功按钮底色（浅色深松青配白字 ≥ 6.6:1，深色明碧青配深靛字）。</summary>
    public string SuccessButtonBg => IsDark ? Moss : MossText;

    /// <summary>轻透水彩浅染底色（供图标滴珠、语义徽章与评分区复用）。</summary>
    public string IndigoTint => IsDark ? "#1A2E42" : "#E2F2F5";
    public string MossTint => IsDark ? "#17332D" : "#E1F3EE";
    public string OchreTint => IsDark ? "#332B1A" : "#FAF0D9";
    public string CinnabarTint => IsDark ? "#362022" : "#FAEAE6";
    public string LavenderTint => IsDark ? "#28223A" : "#EFEBF7";

    public static ThemePalette Resolve(string? mode) =>
        string.Equals(mode, "pine_ink", StringComparison.OrdinalIgnoreCase) ? PineInk : WarmPaper;

    /// <summary>WCAG 2.1 相对亮度对比度计算（供 G4 无头测试自动断言 ≥ 4.5:1）。</summary>
    public static double ContrastRatio(string foregroundHex, string backgroundHex)
    {
        var l1 = RelativeLuminance(foregroundHex);
        var l2 = RelativeLuminance(backgroundHex);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        var clean = hex.Trim().TrimStart('#');
        var r = SrgbToLinear(Convert.ToByte(clean[..2], 16) / 255.0);
        var g = SrgbToLinear(Convert.ToByte(clean[2..4], 16) / 255.0);
        var b = SrgbToLinear(Convert.ToByte(clean[4..6], 16) / 255.0);
        return 0.2126 * r + 0.7152 * g + 0.0722 * b;
    }

    private static double SrgbToLinear(double c) =>
        c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
}