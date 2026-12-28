using System.Numerics;
using System.Runtime.CompilerServices;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Svg;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Validation;
using LearnFast.Core.Watercolor;

namespace LearnFast.App.UI.Illustrations;

public static partial class WatercolorIllustrations
{
    // 块属于打开的课程。关闭课程后不让全局缓存继续持有原文或图形，单块的绘制命令也受双重预算限制。
    private static readonly ConditionalWeakTable<ContentBlockPayload, FilmCache> FilmCaches = new();
    private static void ClearFilmCache() => FilmCaches.Clear();

    private readonly record struct FilmKey(string Palette, int Width, int Height, int Scene, double Reveal,
        double Offset, double Scale, double Angle, double Glow);

    private sealed class FilmCache
    {
        private const int ByteBudget = 2 * 1024 * 1024;
        private const int MaxFrames = WatercolorFilmClock.Fps * (int)WatercolorFilmClock.MaxSceneSeconds;
        private readonly Dictionary<FilmKey, DisplayList> _frames = [];
        private readonly Queue<FilmKey> _order = [];
        private int _bytes;

        public DisplayList? Get(FilmKey key, ContentBlockPayload block, ThemePalette palette, FilmFrameState frame)
        {
            lock (_frames)
            {
                if (_frames.TryGetValue(key, out var cached)) return cached;
                var drawing = RecordFilm(block, palette, frame, key.Width, key.Height);
                if (drawing is null || drawing.CommandBytes.Length > ByteBudget) return drawing;
                while (_frames.Count >= MaxFrames || _bytes + drawing.CommandBytes.Length > ByteBudget)
                {
                    var old = _order.Dequeue();
                    _bytes -= _frames[old].CommandBytes.Length;
                    _frames.Remove(old);
                }
                _frames.Add(key, drawing);
                _order.Enqueue(key);
                _bytes += drawing.CommandBytes.Length;
                return drawing;
            }
        }
    }

    /// <summary>只缓存与几何、着色有关的参数，静止帧不用重复解析 SVG。缓存命中时仅合成绘制命令。</summary>
    public static DrawingSurface? FilmFrameArt(ThemePalette p, ContentBlockPayload block, FilmFrameState frame,
        int widthPx = 280, int heightPx = 204)
    {
        if (block.Scenes is not { Count: > 0 } scenes || (uint)frame.SceneIndex >= scenes.Count || widthPx <= 0 || heightPx <= 0) return null;
        var key = new FilmKey(p.ModeId, widthPx, heightPx, frame.SceneIndex, frame.RevealProgress, frame.OffsetY,
            frame.Scale, frame.RotationDeg, frame.GlowIntensity);
        var drawing = FilmCaches.GetValue(block, static _ => new()).Get(key, block, p, frame);
        if (drawing is null) return null;
        return new DrawingSurface
        {
            AriaLabel = scenes[frame.SceneIndex].Caption,
            Width = widthPx, Height = heightPx, Style = "max-width:100%; flex-shrink:0;",
            PaintVersion = RuntimeHelpers.GetHashCode(drawing),
            Draw = context =>
            {
                var box = context.ContentBox;
                if (box.Width <= 0 || box.Height <= 0) return;
                var scale = Math.Min(box.Width / widthPx, box.Height / heightPx);
                var dc = context.DrawingContext;
                dc.Save();
                dc.Translate(box.X + (box.Width - widthPx * scale) / 2, box.Y + (box.Height - heightPx * scale) / 2);
                dc.Transform(Matrix3x2.CreateScale(scale));
                dc.DrawDisplayList(drawing);
                dc.Restore();
            }
        };
    }

    private static DisplayList? RecordFilm(ContentBlockPayload block, ThemePalette p, FilmFrameState frame, int width, int height)
    {
        var scenes = block.Scenes!;
        var scene = scenes[frame.SceneIndex];
        if (LessonContent.ResolveDiagram(block) is { } spec && spec.Primitives.Any(part => part.PartId == scene.Focus))
        {
            // 数学坐标旋转与 SVG 的 y 轴方向相反。
            var markup = DiagramSerializer.RenderToSvg(spec, BuiltinWatercolorObjects.ToCorePalette(p.ModeId),
                scene.Focus, frame with { RotationDeg = -frame.RotationDeg });
            return SvgDocument.TryParse(markup, out var doc, out _) && doc is not null
                ? doc.ToDisplayList(new Rect(0, 0, width, height), new SvgRenderOptions()) : null;
        }
        if (!LessonContent.IsUnitCircle(block)) return null;
        var angle = scene.Action == LearnFastDomainConstants.FilmActions.Spin ? frame.RotationDeg
            : scenes.Take(frame.SceneIndex).LastOrDefault(s => s.Action == LearnFastDomainConstants.FilmActions.Spin)?.RotationDegrees ?? 0;
        var scale = (float)(frame.Scale * (1 + 0.04 * frame.GlowIntensity));
        var bounds = new Rect(width * (1 - scale) / 2, height * (1 - scale) / 2 + (float)frame.OffsetY, width * scale, height * scale);
        return UnitCircleDocument(p, angle)?.ToDisplayList(bounds, new SvgRenderOptions());
    }
}
