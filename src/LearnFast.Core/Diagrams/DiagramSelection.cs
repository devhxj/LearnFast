namespace LearnFast.Core.Diagrams;

/// <summary>将画布坐标下的点击或圈选解析为当前图形的命名部件。返回该规格内的选区编号，忽略无名装饰。</summary>
public static class DiagramSelection
{
    /// <summary>单击选择最近的笔画，距离相同优先上层图元。闭合圈选还包括中心落在圈内的部件。</summary>
    public static IReadOnlyList<string> Select(DiagramSpec spec, IReadOnlyList<(double X, double Y)> stroke, double tolerance)
    {
        if (stroke.Count == 0 || !double.IsFinite(tolerance) || tolerance < 0) return [];
        var named = spec.Primitives.Where(p => !string.IsNullOrWhiteSpace(p.SelectionId)).Reverse().ToArray();
        var selected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var point in stroke)
        {
            DiagramPrimitive? best = null;
            var nearest = double.PositiveInfinity;
            foreach (var part in named)
            {
                var distance = Distance(part, point);
                if (distance <= tolerance + part.StrokeWidth / 2 && distance < nearest)
                    (best, nearest) = (part, distance);
            }
            if (best is not null) selected.Add(best.SelectionId!);
        }
        if (stroke.Count >= 4 && Length(stroke[0].X - stroke[^1].X, stroke[0].Y - stroke[^1].Y) <= tolerance * 3)
            foreach (var part in named)
                if (Center(part) is { } point && Inside(stroke, point)) selected.Add(part.SelectionId!);
        return spec.Primitives.Where(p => p.SelectionId is { } id && selected.Contains(id)).Select(p => p.SelectionId!).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>圈选与题面锚点共用中心。坐标轴属于背景，没有单独的标注点。</summary>
    public static (double X, double Y)? Center(DiagramPrimitive part) => part switch
    {
        CirclePrimitive c => (c.Cx, c.Cy),
        EllipsePrimitive e => (e.Cx, e.Cy),
        RectPrimitive r => (r.X + r.Width / 2, r.Y + r.Height / 2),
        LinePrimitive l => ((l.X1 + l.X2) / 2, (l.Y1 + l.Y2) / 2),
        ArrowPrimitive a => ((a.X1 + a.X2) / 2, (a.Y1 + a.Y2) / 2),
        PolygonPrimitive p => (p.Points.Average(v => v.X), p.Points.Average(v => v.Y)),
        PolylinePrimitive p => p.Points[p.Points.Count / 2],
        _ => null
    };

    private static bool Inside(IReadOnlyList<(double X, double Y)> path, (double X, double Y) point)
    {
        var inside = false;
        var previous = path[^1];
        foreach (var next in path)
        {
            if ((next.Y > point.Y) != (previous.Y > point.Y)
                && point.X < (previous.X - next.X) * (point.Y - next.Y) / (previous.Y - next.Y) + next.X) inside = !inside;
            previous = next;
        }
        return inside;
    }

    private static double Length(double x, double y) => Math.Sqrt(x * x + y * y);

    private static double Distance(DiagramPrimitive part, (double X, double Y) point)
    {
        var (x, y) = point;
        return part switch
        {
            AxisPrimitive => Math.Min(Math.Abs(x), Math.Abs(y)),
            LinePrimitive l => Segment(l.X1, l.Y1, l.X2, l.Y2),
            ArrowPrimitive a => Segment(a.X1, a.Y1, a.X2, a.Y2),
            CirclePrimitive c => Math.Abs(Length(x - c.Cx, y - c.Cy) - c.R),
            EllipsePrimitive e => Math.Abs(Length((x - e.Cx) / e.Rx, (y - e.Cy) / e.Ry) - 1) * Math.Min(e.Rx, e.Ry),
            RectPrimitive r => Path([(r.X, r.Y), (r.X + r.Width, r.Y), (r.X + r.Width, r.Y + r.Height), (r.X, r.Y + r.Height)], true),
            PolylinePrimitive l => Path(l.Points, false),
            PolygonPrimitive p => Path(p.Points, true),
            _ => double.PositiveInfinity
        };

        double Segment(double x1, double y1, double x2, double y2)
        {
            var dx = x2 - x1;
            var dy = y2 - y1;
            var square = dx * dx + dy * dy;
            var t = square == 0 ? 0 : Math.Clamp(((x - x1) * dx + (y - y1) * dy) / square, 0, 1);
            return Length(x - x1 - t * dx, y - y1 - t * dy);
        }

        double Path(IReadOnlyList<(double X, double Y)> points, bool closed)
        {
            var distance = double.PositiveInfinity;
            for (var i = closed ? 0 : 1; i < points.Count; ++i)
            {
                var from = points[i == 0 ? points.Count - 1 : i - 1];
                distance = Math.Min(distance, Segment(from.X, from.Y, points[i].X, points[i].Y));
            }
            return distance;
        }
    }
}
