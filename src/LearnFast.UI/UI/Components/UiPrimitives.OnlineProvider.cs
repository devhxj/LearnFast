using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

public static partial class UiPrimitives
{
    /// <summary>检索、口述和朗读共用地址与授权控件，说明文字按实际发送的资料种类选择。</summary>
    public static Node OnlineProvider(ThemePalette p, AdaptiveLayoutProfile layout, ConsentedProviderEditor draft, string consentKey, bool busy, Action refresh)
    {
        var panel = new Div { Style = "display:flex; flex-direction:column; width:100%; min-width:0; gap:8px;" };
        void Update(Action<string> update, string text)
        {
            var before = draft.Consent;
            var key = draft.NewKey;
            update(text);
            // 普通输入不重绘整张表，避免中文预编辑丢失。撤销授权或清空旧密钥时同步对应控件。
            if (before != draft.Consent || key.Length != 0 && draft.NewKey.Length == 0) refresh();
        }
        panel.Children.Add(UiPrimitives.SettingField(p, "settings.endpoint", draft.Endpoint,
            v => Update(draft.ChangeEndpoint, v), placeholder: "https://", disabled: busy));
        panel.Children.Add(UiPrimitives.SettingField(p, "settings.model_id", draft.Model, v => Update(draft.ChangeModel, v), disabled: busy));
        panel.Children.Add(UiPrimitives.SettingField(p, "settings.secret", draft.NewKey, v => Update(draft.ChangeKey, v), true, disabled: busy));
        panel.Children.Add(new Text(AppStrings.Get(consentKey))
            { Style = $"font-size:13px; color:{p.MutedInk};" });
        panel.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(draft.Consent ? "share.consent_yes" : "share.consent_no"),
            draft.Consent ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary,
            () => { draft.ToggleConsent(); refresh(); }, enabled: !busy, compact: true));
        return panel;
    }
}
