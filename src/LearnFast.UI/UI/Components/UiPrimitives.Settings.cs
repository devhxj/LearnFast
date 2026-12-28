using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;

namespace LearnFast.App.UI.Components;

/// <summary>设置表单的持久标签与输入框。密钥输入框只展示本次新输入的字符掩码。</summary>
public static partial class UiPrimitives
{
    public static Node SettingField(ThemePalette p, string labelKey, string value, Action<string> update,
        bool secret = false, string? placeholder = null, bool disabled = false)
    {
        var caption = AppStrings.Get(labelKey);
        return new Div
        {
            Key = labelKey, Style = "display:flex; flex-direction:column; gap:4px; width:100%; min-width:0;",
            Children =
            {
                new Text(caption) { Style = $"font-size:13px; color:{p.MutedInk};" },
                new Input
                {
                    AriaLabel = caption, Placeholder = placeholder ?? "", Value = value, Disabled = disabled,
                    InputType = secret ? "password" : "text",
                    Style = $"height:40px; width:100%; padding:8px; border:1px solid {p.Border}; border-radius:8px; background-color:{p.Paper}; color:{p.Ink}; box-sizing:border-box;",
                    OnInput = ev => update(ev.Value ?? "")
                }
            }
        };
    }
}
