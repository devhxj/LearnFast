using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>课程库和进度页共用的二次确认。由父级用运行版本做 Key，换任务或切换阶段时撤销旧确认。</summary>
internal sealed partial class EndGenerationAction : Component
{
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public required Action Confirm { get; set; }
    public bool Enabled { get; set; } = true;
    private readonly State<bool> _asking = new(false);

    protected override Node Build()
    {
        Node Button(string key, UiButtonVariant variant, Action action) =>
            UiPrimitives.Button(Palette, Layout, AppStrings.Get(key), variant, action, compact: true, enabled: Enabled);
        if (!_asking.Value)
            return Button("cook.end", UiButtonVariant.Secondary, () => _asking.Value = true);

        return new Div
        {
            Style = "display:flex; flex-direction:column; align-items:flex-start; gap:8px; max-width:100%; min-width:0;",
            Children =
            {
                new Text(AppStrings.Get("cook.end_hint")) { Style = $"color:{Palette.Cinnabar}; font-size:13px; white-space:normal;" },
                new Div
                {
                    Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;",
                    Children =
                    {
                        Button("cook.keep", UiButtonVariant.Secondary, () => _asking.Value = false),
                        Button("cook.end_confirm", UiButtonVariant.TintDanger, () =>
                        {
                            _asking.Value = false;
                            Confirm();
                        })
                    }
                }
            }
        };
    }
}
