using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>影片、暂停与静态翻页共享同一整数帧时间线。减少动效时只显示逐幕导航和静态终帧。</summary>
public sealed partial class WatercolorFilmView : Component
{
    public required FilmPlayback Playback { get; init; }
    public PagePreviewPixels? Cover { get; init; }
    public required ThemePalette Palette { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public bool ReducedMotion { get; set; }
    public Action? OnInteraction { get; set; }

    protected override void OnMount()
    {
        base.OnMount();
        Playback.Changed += Invalidate;
    }

    protected override void OnUnmount()
    {
        Playback.Changed -= Invalidate;
        base.OnUnmount();
    }

    protected override Node Build()
    {
        var player = Playback;
        var p = Palette;
        var block = player.Block;
        var frame = player.Evaluate(ReducedMotion);
        if (block.Scenes is not { Count: > 0 } scenes)
            return new Text(block.Title ?? AppStrings.Format("study.unknown_block", block.Type)) { Style = $"color:{p.MutedInk};" };
        var scene = scenes[frame.SceneIndex];
        var pages = ReducedMotion || player.Pages;
        var root = new Div
        {
            Style = $"padding:12px; border-radius:16px; background-color:{p.SurfaceSubtleGlass}; border:1px solid {p.BorderSoft}; width:100%; box-sizing:border-box; display:flex; flex-direction:column; align-items:center; gap:12px;",
            Children =
            {
                new Text(block.Title ?? scene.Title) { Style = $"font-size:15px; font-weight:700; color:{p.Ink};" },
                UiPrimitives.Badge(p, AppStrings.Format("study.film_scene", frame.SceneIndex + 1, scenes.Count, scene.Title), UiTone.Info)
            }
        };
        var width = Layout.IsCompactPhone ? 250 : 300;
        var height = Layout.IsCompactPhone ? 184 : 218;
        if (WatercolorIllustrations.FilmFrameArt(p, block, frame, width, height) is { } art)
        {
            // 课包中的位图只作淡底，知识图形和逐帧变化始终由结构化场景绘制。
            root.Children.Add(Cover is not { } cover ? art : new Div
            {
                Style = $"position:relative; width:{width}px; height:{height}px; max-width:100%;",
                Children =
                {
                    new CourseArtworkView { Key = cover, Pixels = cover, Width = width, Height = height, Opacity = 0.09f },
                    new Div { Style = "position:absolute; left:0; top:0; width:100%;", Children = { art } }
                }
            });
        }
        root.Children.Add(new Text(scene.Caption) { Style = $"font-size:14px; color:{p.Ink}; text-align:center; line-height:1.5;" });
        if (!pages)
            root.Children.Add(new AwAUI.Controls.Slider
            {
                AriaLabel = AppStrings.Get("study.film_seek"), Minimum = 0, Maximum = Math.Max(1, player.TotalFrames - 1), SmallChange = 1, Value = frame.GlobalFrame,
                ValueChanged = value => { OnInteraction?.Invoke(); player.Seek((int)Math.Round(value)); }
            });

        var controls = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; justify-content:center; gap:8px; width:100%;" };
        void Button(string key, Action click, bool enabled = true, bool primary = false) =>
            controls.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(key),
                primary ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                () => { OnInteraction?.Invoke(); click(); }, enabled: enabled, compact: true));

        if (!ReducedMotion)
        {
            Button(player.Playing ? "study.film_pause" : "study.film_play", player.TogglePlayback, primary: true);
            if (!pages) Button("study.film_pages", () => player.ShowScene(player.Index));
        }
        Button("study.film_prev_scene", () => player.ShowScene(player.Index - 1), frame.SceneIndex > 0);
        Button("study.film_next_scene", () => player.ShowScene(player.Index + 1), frame.SceneIndex + 1 < scenes.Count);
        Button("study.film_reset", () => { if (pages) player.ShowScene(0); else player.Seek(0); });
        root.Children.Add(controls);
        return root;
    }
}
