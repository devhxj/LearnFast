namespace LearnFast.App.UI.Styles;

/// <summary>
/// 水彩风课程双主题语义色令牌（严格对齐 03 文档「暖纸」浅色与「松墨」深色表）。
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
        Paper: "#F5EFE4",
        Card: "#FCF8F0",
        Ink: "#2A2823",
        MutedInk: "#6B655A",
        Cinnabar: "#B6472C",
        Indigo: "#2E5E78",
        Moss: "#6C7C4A",
        Ochre: "#C9962B",
        Border: "#E3DACB");

    public static ThemePalette PineInk { get; } = new(
        ModeId: "pine_ink",
        Paper: "#1C1E1D",
        Card: "#252826",
        Ink: "#E9E2D4",
        MutedInk: "#A39C8F",
        Cinnabar: "#D4684A",
        Indigo: "#6FA3BC",
        Moss: "#94A56C",
        Ochre: "#D9AE55",
        Border: "#3A3F3C");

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
