using System.Collections.Frozen;
using System.Globalization;
using System.Text;

namespace LearnFast.Core.Diagrams;

/// <summary>暖纸 / 松墨语义调色板，使封闭绘图原语与具体十六进制色值解耦。</summary>
public sealed record WatercolorPalette(
    string Paper,
    string Card,
    string Ink,
    string MutedInk,
    string Cinnabar,
    string Indigo,
    string Moss,
    string Ochre)
{
    public static WatercolorPalette WarmPaper { get; } = new(
        "#F5EFE4", "#FCF8F0", "#2A2823", "#6B655A", "#B6472C", "#2E5E78", "#6C7C4A", "#C9962B");

    public static WatercolorPalette PineInk { get; } = new(
        "#1C1E1D", "#252826", "#E9E2D4", "#A39C8F", "#D4684A", "#6FA3BC", "#94A56C", "#D9AE55");

    public string Resolve(string token) => token switch
    {
        "paper" => Paper,
        "card" => Card,
        "ink" => Ink,
        "muted_ink" => MutedInk,
        "cinnabar" => Cinnabar,
        "indigo" => Indigo,
        "moss" => Moss,
        "ochre" => Ochre,
        _ => Ink
    };
}

/// <summary>封闭绘图原语规范预算上限。</summary>
public static class DiagramBudgets
{
    public const double CanvasMin = -50.0;
    public const double CanvasMax = 50.0;
    public const int MaxPrimitives = 120;
    public const int MaxTotalControlPoints = 2_000;
    public const int MaxSerializedBytes = 64 * 1024;
}

/// <summary>封闭绘图原语基类（默认坐标 <c>[-50, 50]</c>）。</summary>
public abstract record DiagramPrimitive
{
    public string? PartId { get; init; }
    /// <summary>同一曲线绕过极点后的各段需要不同的 SVG id，但点选、圈选和旁问都以整条曲线为单位。</summary>
    public string? SelectionGroup { get; init; }
    public string? SelectionId => SelectionGroup ?? PartId;
    public string? Label { get; init; }
    public string StrokeToken { get; init; } = "ink";
    public string? FillToken { get; init; }
    public double StrokeWidth { get; init; } = 1.5;
    public double Opacity { get; init; } = 1.0;
}

public sealed record LinePrimitive(double X1, double Y1, double X2, double Y2) : DiagramPrimitive;
public sealed record ArrowPrimitive(double X1, double Y1, double X2, double Y2) : DiagramPrimitive;
public sealed record RectPrimitive(double X, double Y, double Width, double Height, double Radius = 2.0) : DiagramPrimitive;
public sealed record CirclePrimitive(double Cx, double Cy, double R) : DiagramPrimitive;
public sealed record EllipsePrimitive(double Cx, double Cy, double Rx, double Ry) : DiagramPrimitive;
public sealed record PolylinePrimitive(IReadOnlyList<(double X, double Y)> Points) : DiagramPrimitive;
public sealed record PolygonPrimitive(IReadOnlyList<(double X, double Y)> Points) : DiagramPrimitive;
public sealed record AxisPrimitive(bool ShowGrid = true, int Step = 25) : DiagramPrimitive;

/// <summary>一张封闭原语示意图的数据规格。</summary>
public sealed record DiagramSpec(string Title, IReadOnlyList<DiagramPrimitive> Primitives);

/// <summary>封闭绘图原语校验结果。</summary>
public sealed record DiagramValidationResult(bool IsValid, IReadOnlyList<string> Errors);

/// <summary>
/// 封闭绘图原语校验器与确定性 SVG 序列化器：直接从闭合结构输出，绝不清洗任意 XML。
/// </summary>
public static class DiagramSerializer
{
    /// <summary>题图中性编号在 SVG 坐标系中的半径，供绘制和指针命中共用。</summary>
    public const double MarkerRadius = 5;
    private static readonly FrozenSet<string> AllowedTokens = new HashSet<string>(StringComparer.Ordinal)
    {
        "paper", "card", "ink", "muted_ink", "cinnabar", "indigo", "moss", "ochre"
    }.ToFrozenSet(StringComparer.Ordinal);

    public static DiagramValidationResult Validate(DiagramSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var errors = new List<string>();
        var partIds = new HashSet<string>(StringComparer.Ordinal);
        var totalPoints = 0;

        if (spec.Primitives.Count == 0)
        {
            errors.Add("绘图原语列表不能为空。");
        }

        if (spec.Primitives.Count > DiagramBudgets.MaxPrimitives)
        {
            errors.Add($"原语数量 {spec.Primitives.Count} 超过上限 {DiagramBudgets.MaxPrimitives}。");
        }

        for (var i = 0; i < spec.Primitives.Count; i++)
        {
            var p = spec.Primitives[i];
            if (!AllowedTokens.Contains(p.StrokeToken))
            {
                errors.Add($"原语[{i}] 描边颜色令牌非法: {p.StrokeToken}");
            }

            if (p.FillToken is not null && !AllowedTokens.Contains(p.FillToken))
            {
                errors.Add($"原语[{i}] 填充颜色令牌非法: {p.FillToken}");
            }

            if (p.Opacity is < 0 or > 1 || !double.IsFinite(p.Opacity))
            {
                errors.Add($"原语[{i}] 不透明度越界: {p.Opacity}");
            }

            if (!double.IsFinite(p.StrokeWidth) || p.StrokeWidth <= 0 || p.StrokeWidth > 20)
            {
                errors.Add($"原语[{i}] 描边宽度无效: {p.StrokeWidth}");
            }

            if (!string.IsNullOrEmpty(p.PartId) && !partIds.Add(p.PartId))
            {
                errors.Add($"原语[{i}] 存在重复 part_id: {p.PartId}");
            }

            switch (p)
            {
                case LinePrimitive l:
                    CheckCoords(l.X1, l.Y1, i, errors);
                    CheckCoords(l.X2, l.Y2, i, errors);
                    totalPoints += 2;
                    break;
                case ArrowPrimitive a:
                    CheckCoords(a.X1, a.Y1, i, errors);
                    CheckCoords(a.X2, a.Y2, i, errors);
                    totalPoints += 2;
                    break;
                case RectPrimitive r:
                    CheckCoords(r.X, r.Y, i, errors);
                    CheckCoords(r.X + r.Width, r.Y + r.Height, i, errors);
                    if (r.Width <= 0 || r.Height <= 0)
                    {
                        errors.Add($"原语[{i}] 矩形宽高必须为正数。");
                    }

                    if (!double.IsFinite(r.Radius) || r.Radius < 0)
                    {
                        errors.Add($"原语[{i}] 矩形圆角半径必须为非负有限数。");
                    }

                    totalPoints += 4;
                    break;
                case CirclePrimitive c:
                    CheckCoords(c.Cx - c.R, c.Cy - c.R, i, errors);
                    CheckCoords(c.Cx + c.R, c.Cy + c.R, i, errors);
                    if (c.R <= 0)
                    {
                        errors.Add($"原语[{i}] 圆半径必须为正数。");
                    }

                    totalPoints += 1;
                    break;
                case EllipsePrimitive e:
                    CheckCoords(e.Cx - e.Rx, e.Cy - e.Ry, i, errors);
                    CheckCoords(e.Cx + e.Rx, e.Cy + e.Ry, i, errors);
                    if (e.Rx <= 0 || e.Ry <= 0)
                    {
                        errors.Add($"原语[{i}] 椭圆半径必须为正数。");
                    }

                    totalPoints += 1;
                    break;
                case PolylinePrimitive pl:
                    if (pl.Points.Count < 2)
                    {
                        errors.Add($"原语[{i}] 折线至少需要 2 个点。");
                    }

                    foreach (var (x, y) in pl.Points)
                    {
                        CheckCoords(x, y, i, errors);
                    }

                    totalPoints += pl.Points.Count;
                    break;
                case PolygonPrimitive pg:
                    if (pg.Points.Count < 3)
                    {
                        errors.Add($"原语[{i}] 多边形至少需要 3 个点。");
                    }

                    foreach (var (x, y) in pg.Points)
                    {
                        CheckCoords(x, y, i, errors);
                    }

                    totalPoints += pg.Points.Count;
                    break;
                case AxisPrimitive ax:
                    if (ax.Step < 5)
                    {
                        errors.Add($"原语[{i}] 坐标轴步长不得小于 5（防止网格线元素超限）。");
                    }

                    totalPoints += 4;
                    break;
            }
        }

        if (totalPoints > DiagramBudgets.MaxTotalControlPoints)
        {
            errors.Add($"控制点总数 {totalPoints} 超过上限 {DiagramBudgets.MaxTotalControlPoints}。");
        }

        return new DiagramValidationResult(errors.Count == 0, errors);
    }

    /// <summary>仅对指定 part_id 应用已解析的动画状态，其他图元保持原位置。旋转围绕图形坐标原点。</summary>
    public static string RenderToSvg(DiagramSpec spec, WatercolorPalette palette,
        string? focus = null, Watercolor.FilmFrameState? frame = null, bool showMarkers = false)
    {
        var validation = Validate(spec);
        if (!validation.IsValid)
        {
            throw new InvalidOperationException($"封闭绘图原语校验失败：{string.Join("；", validation.Errors)}");
        }

        var sb = new StringBuilder(1024);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"-55 -55 110 110\">");
        sb.Append($"<rect x=\"-55\" y=\"-55\" width=\"110\" height=\"110\" rx=\"4\" fill=\"{palette.Card}\" />");

        foreach (var p in spec.Primitives)
        {
            var animated = frame is not null && focus is not null && p.PartId == focus;
            if (animated)
            {
                sb.Append($"<g transform=\"translate(0 {Fmt(frame!.OffsetY)}) scale({Fmt(frame.Scale)}) rotate({Fmt(frame.RotationDeg)})\" opacity=\"{Fmt(0.3 + frame.RevealProgress * 0.7)}\">");
            }
            var stroke = palette.Resolve(p.StrokeToken);
            var fill = p.FillToken is null ? "none" : palette.Resolve(p.FillToken);
            var opacityAttr = p.Opacity < 0.999 ? $" opacity=\"{Fmt(p.Opacity)}\"" : string.Empty;
            var idAttr = !string.IsNullOrEmpty(p.PartId) ? $" id=\"{EscapeAttr(p.PartId)}\"" : string.Empty;
            var sw = Fmt(p.StrokeWidth * (animated ? 1 + frame!.GlowIntensity : 1));

            switch (p)
            {
                case AxisPrimitive ax:
                    sb.Append("<g").Append(idAttr).Append(opacityAttr).Append('>');
                    if (ax.ShowGrid)
                    {
                        for (var v = -50; v <= 50; v += ax.Step)
                        {
                            sb.Append($"<line x1=\"{v}\" y1=\"-50\" x2=\"{v}\" y2=\"50\" stroke=\"{palette.MutedInk}\" stroke-width=\"0.3\" opacity=\"0.35\" />");
                            sb.Append($"<line x1=\"-50\" y1=\"{v}\" x2=\"50\" y2=\"{v}\" stroke=\"{palette.MutedInk}\" stroke-width=\"0.3\" opacity=\"0.35\" />");
                        }
                    }

                    sb.Append($"<line x1=\"-50\" y1=\"0\" x2=\"50\" y2=\"0\" stroke=\"{stroke}\" stroke-width=\"{sw}\" />");
                    sb.Append($"<line x1=\"0\" y1=\"50\" x2=\"0\" y2=\"-50\" stroke=\"{stroke}\" stroke-width=\"{sw}\" />");
                    sb.Append("</g>");
                    break;
                case LinePrimitive l:
                    sb.Append($"<line{idAttr} x1=\"{Fmt(l.X1)}\" y1=\"{Fmt(l.Y1)}\" x2=\"{Fmt(l.X2)}\" y2=\"{Fmt(l.Y2)}\" stroke=\"{stroke}\" stroke-width=\"{sw}\" stroke-linecap=\"round\"{opacityAttr} />");
                    break;
                case ArrowPrimitive a:
                    AppendArrow(sb, a, stroke, sw, idAttr, opacityAttr);
                    break;
                case RectPrimitive r:
                    sb.Append($"<rect{idAttr} x=\"{Fmt(r.X)}\" y=\"{Fmt(r.Y)}\" width=\"{Fmt(r.Width)}\" height=\"{Fmt(r.Height)}\" rx=\"{Fmt(r.Radius)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{sw}\"{opacityAttr} />");
                    break;
                case CirclePrimitive c:
                    sb.Append($"<circle{idAttr} cx=\"{Fmt(c.Cx)}\" cy=\"{Fmt(c.Cy)}\" r=\"{Fmt(c.R)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{sw}\"{opacityAttr} />");
                    break;
                case EllipsePrimitive e:
                    sb.Append($"<ellipse{idAttr} cx=\"{Fmt(e.Cx)}\" cy=\"{Fmt(e.Cy)}\" rx=\"{Fmt(e.Rx)}\" ry=\"{Fmt(e.Ry)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{sw}\"{opacityAttr} />");
                    break;
                case PolylinePrimitive pl:
                    sb.Append($"<polyline{idAttr} points=\"{FormatPoints(pl.Points)}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"{sw}\" stroke-linecap=\"round\" stroke-linejoin=\"round\"{opacityAttr} />");
                    break;
                case PolygonPrimitive pg:
                    sb.Append($"<polygon{idAttr} points=\"{FormatPoints(pg.Points)}\" fill=\"{fill}\" stroke=\"{stroke}\" stroke-width=\"{sw}\" stroke-linejoin=\"round\"{opacityAttr} />");
                    break;
            }
            if (animated) sb.Append("</g>");
        }

        // 仅练习图启用。编号最后绘制，避免被后续填充盖住，点击位置取同一部件中心。
        if (showMarkers)
        {
            foreach (var p in spec.Primitives)
            {
                if (p.PartId is not { Length: > 0 } marker || DiagramSelection.Center(p) is not { } center) continue;
                var color = palette.Resolve(p.StrokeToken);
                sb.Append($"<circle cx=\"{Fmt(center.X)}\" cy=\"{Fmt(center.Y)}\" r=\"{Fmt(MarkerRadius)}\" fill=\"{palette.Card}\" stroke=\"{color}\" stroke-width=\"0.6\" />");
                sb.Append($"<text x=\"{Fmt(center.X)}\" y=\"{Fmt(center.Y + 1.4)}\" font-size=\"4\" text-anchor=\"middle\" fill=\"{palette.Ink}\">{EscapeAttr(marker)}</text>");
            }
        }
        sb.Append("</svg>");
        var svg = sb.ToString();
        if (Encoding.UTF8.GetByteCount(svg) > DiagramBudgets.MaxSerializedBytes)
        {
            throw new InvalidOperationException($"序列化 SVG 超过 {DiagramBudgets.MaxSerializedBytes} 字节预算。");
        }

        return svg;
    }

    /// <summary>将用户圈画的部件编号列表翻译成供纯文本基线模型理解的文字描述。</summary>
    public static string DescribeSelectedParts(DiagramSpec spec, IEnumerable<string> selectedPartIds)
    {
        var lookup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in spec.Primitives)
        {
            if (!string.IsNullOrEmpty(p.SelectionId))
            {
                lookup.TryAdd(p.SelectionId, p.Label ?? p.SelectionId);
            }
        }

        var descriptions = new List<string>();
        foreach (var id in selectedPartIds.Distinct(StringComparer.Ordinal))
        {
            if (lookup.TryGetValue(id, out var label))
            {
                descriptions.Add($"{label} ({id})");
            }
        }

        return descriptions.Count == 0
            ? $"图形「{spec.Title}」中未选中命名部件。"
            : $"用户在图形「{spec.Title}」中标注了部件：{string.Join("、", descriptions)}。";
    }

    private static void AppendArrow(
        StringBuilder sb, ArrowPrimitive a, string stroke, string sw, string idAttr, string opacityAttr)
    {
        var angle = Math.Atan2(a.Y2 - a.Y1, a.X2 - a.X1);
        const double headLen = 5.0;
        const double spread = Math.PI / 6.0;
        var lx = a.X2 - headLen * Math.Cos(angle - spread);
        var ly = a.Y2 - headLen * Math.Sin(angle - spread);
        var rx = a.X2 - headLen * Math.Cos(angle + spread);
        var ry = a.Y2 - headLen * Math.Sin(angle + spread);

        sb.Append("<g").Append(idAttr).Append(opacityAttr).Append('>');
        sb.Append($"<line x1=\"{Fmt(a.X1)}\" y1=\"{Fmt(a.Y1)}\" x2=\"{Fmt(a.X2)}\" y2=\"{Fmt(a.Y2)}\" stroke=\"{stroke}\" stroke-width=\"{sw}\" stroke-linecap=\"round\" />");
        sb.Append($"<polyline points=\"{Fmt(lx)},{Fmt(ly)} {Fmt(a.X2)},{Fmt(a.Y2)} {Fmt(rx)},{Fmt(ry)}\" fill=\"none\" stroke=\"{stroke}\" stroke-width=\"{sw}\" stroke-linecap=\"round\" stroke-linejoin=\"round\" />");
        sb.Append("</g>");
    }

    private static void CheckCoords(double x, double y, int index, List<string> errors)
    {
        if (double.IsNaN(x) || double.IsNaN(y) || double.IsInfinity(x) || double.IsInfinity(y))
        {
            errors.Add($"原语[{index}] 含非有限坐标。");
            return;
        }

        if (x < DiagramBudgets.CanvasMin || x > DiagramBudgets.CanvasMax
            || y < DiagramBudgets.CanvasMin || y > DiagramBudgets.CanvasMax)
        {
            errors.Add($"原语[{index}] 坐标 ({Fmt(x)}, {Fmt(y)}) 超出 [-50, 50] 画布范围。");
        }
    }

    private static string FormatPoints(IReadOnlyList<(double X, double Y)> pts) =>
        string.Join(' ', pts.Select(pt => $"{Fmt(pt.X)},{Fmt(pt.Y)}"));

    private static string Fmt(double value) => value.ToString("0.##", CultureInfo.InvariantCulture);

    private static string EscapeAttr(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal)
             .Replace("\"", "&quot;", StringComparison.Ordinal)
             .Replace("<", "&lt;", StringComparison.Ordinal)
             .Replace(">", "&gt;", StringComparison.Ordinal);
}
