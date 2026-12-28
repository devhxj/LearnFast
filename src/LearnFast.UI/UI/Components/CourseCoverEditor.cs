using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>大纲中的可选封面。仅用户填写的描述可用于生成，预览不会自动替换已有选择。</summary>
public sealed partial class CourseCoverEditor : Component
{
    public required CourseCoverDraft Draft { get; init; }
    public required ThemePalette Palette { get; init; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public int Revision { get; set; }
    public Action<CourseCoverDraft>? OnGenerate { get; set; }
    public Action? OnEdit { get; set; }

    private void Change(Action edit)
    {
        edit();
        OnEdit?.Invoke();
        Invalidate();
    }

    protected override Node Build()
    {
        var p = Palette;
        var items = new List<Node>();
        var actions = new Div { Style = "display:flex; flex-direction:row; align-items:center; flex-wrap:wrap; gap:8px;" };
        void Button(string key, UiButtonVariant variant, Action click, bool enabled = true) =>
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(key), variant, click, compact: true, enabled: enabled));

        if (OnGenerate is { } generate)
        {
            var label = AppStrings.Get("share.image_prompt");
            items.Add(new Input
            {
                Key = "description", AriaLabel = label, Placeholder = label, Value = Draft.Description, Disabled = Draft.Generating,
                Style = $"width:100%; min-width:0; padding:9px 12px; box-sizing:border-box; border:1px solid {p.Border}; border-radius:8px; color:{p.Ink}; background-color:{p.Paper};",
                OnInput = ev =>
                {
                    var empty = string.IsNullOrWhiteSpace(Draft.Description);
                    Draft.Description = ev.Value ?? "";
                    if (empty != string.IsNullOrWhiteSpace(Draft.Description)) Invalidate();
                }
            });
            if (Draft.Generating)
                Button("cover.cancel", UiButtonVariant.Secondary, () => Change(Draft.Cancel));
            else
                Button("cover.generate", UiButtonVariant.TintInfo, () => generate(Draft), !string.IsNullOrWhiteSpace(Draft.Description));
        }
        if ((Draft.Preview ?? Draft.Selected) is { } image)
        {
            var preview = Draft.Preview is not null;
            items.Add(new Div
            {
                Style = "display:flex; flex-direction:row; align-items:center; gap:12px;",
                Children =
                {
                    CourseArtworkView.Cover(p, image.Preview, Layout.IsCompactPhone ? 90 : 120),
                    UiPrimitives.Badge(p, AppStrings.Get(preview ? "cover.preview" : "cover.selected"), preview ? UiTone.Info : UiTone.Success)
                }
            });
            if (preview) Button("cover.apply", UiButtonVariant.Success, () => Change(Draft.SelectPreview));
            Button("cover.builtin", UiButtonVariant.Secondary, () => Change(Draft.UseBuiltin));
        }
        if (Draft.Failed) items.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("cover.failed"), UiTone.Warning));
        items.Add(actions);
        return UiPrimitives.SectionCard(p, Layout, AppStrings.Get("cover.title"), AppStrings.Get("cover.hint"), children: items.ToArray());
    }
}
