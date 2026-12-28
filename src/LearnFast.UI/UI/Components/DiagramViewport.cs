using AwAUI;
using AwAUI.UI;

namespace LearnFast.App.UI.Components;

/// <summary>课文圈选与标注题共用 SVG 的等比居中变换，留白不参与命中测试。</summary>
internal static class DiagramViewport
{
    public static Rect Fit(Rect box, Rect view)
    {
        var scale = Math.Min(box.Width / view.Width, box.Height / view.Height);
        var width = view.Width * scale;
        var height = view.Height * scale;
        return new Rect(box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }

    public static (double X, double Y)? Project(PointerEvent ev, Rect view)
    {
        if (ev.CurrentTarget is not { } target || view.Width <= 0 || view.Height <= 0) return null;
        var bounds = Fit(target.GetBoundingClientRect(), view);
        if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.Contains(ev.Position)) return null;
        return (view.X + (ev.Position.X - bounds.X) * view.Width / bounds.Width,
            view.Y + (ev.Position.Y - bounds.Y) * view.Height / bounds.Height);
    }
}
