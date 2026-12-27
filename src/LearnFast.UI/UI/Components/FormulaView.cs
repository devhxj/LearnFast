using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Validation;
using StreamMark.AwAUI.Extensions;
using StreamMark.RaTeX;

namespace LearnFast.App.UI.Components;

/// <summary>与宿主校验共享 Arc 的有界公式缓存。以 em 排版，按当前视口宽度缩放绘制。</summary>
public static class FormulaView
{
    private const double FontSize = 20;
    private static MathLayout? Layout(string? latex)
    {
        // 老课包也必须在进入原生排版前应用内容块配额。
        if (string.IsNullOrWhiteSpace(latex) || latex.Length > CourseScaleLimits.Default.MaxBlockChars) return null;
        var formula = RaTeXMathRenderer.Shared.Layout(latex, true, out _);
        if (formula is not { Width: > 0 } || !double.IsFinite(formula.Width)) return null;
        var height = (float)((formula.Ascent + formula.Descent) * FontSize);
        return float.IsFinite(height) && height > 0 ? formula : null;
    }

    public static bool CanRender(string latex) => Layout(latex) is not null;

    /// <summary>旧课包中的不支持语法和缺原生库的平台仍显示可读公式文本。</summary>
    public static Node Build(string? latex, ThemePalette palette)
    {
        if (Layout(latex) is not { } formula)
            return new Text(UiPrimitives.FormatMathDisplay(latex)) { Style = $"font-size: 20px; color: {palette.Indigo};" };
        var brush = new SolidColorBrush(Color.Parse(palette.Indigo));
        return new DrawingSurface
        {
            AriaLabel = latex,
            Style = "width:100%; flex-shrink:0;",
            Height = (float)Math.Ceiling((formula.Ascent + formula.Descent) * FontSize + 8),
            PaintVersion = HashCode.Combine(latex, palette.Indigo),
            Draw = context =>
            {
                var box = context.ContentBox;
                if (box.Width <= 0) return;
                var em = Math.Min(FontSize, box.Width / formula.Width);
                var origin = new Point(box.X, box.Y + (float)((box.Height - (formula.Ascent + formula.Descent) * em) / 2));
                formula.Draw(context.DrawingContext, origin, em, brush);
            }
        };
    }
}
