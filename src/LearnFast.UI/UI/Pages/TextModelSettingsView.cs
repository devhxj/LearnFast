using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>设置动作显式区分只读探测、保存和移除导师单独配置。</summary>
public enum TextModelAction { Test, ProbeTools, ReadLimits, Save, UsePrimary }

/// <summary>文本模型设置。协议选择始终由用户决定，预览只显示当前有效的草稿地址。</summary>
public sealed partial class TextModelSettingsView : Component
{
    public required ThemePalette Palette { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public required TextModelEditor Draft { get; set; }
    public bool Tutor { get; set; }
    public bool Shared { get; set; }
    public bool Busy { get; set; }
    public string? Feedback { get; set; }
    // 页面重绘会产生新的操作闭包。让 AwAUI 就地更新回调，只有编辑草稿的 Key 改变才替换输入框。
    public Action<bool>? OnSelectRole { get; set; }
    public Action<TextModelAction>? OnApply { get; set; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var draft = Draft;
        var nodes = new List<Node>();
        if (OnSelectRole is not null)
            nodes.Add(UiPrimitives.SegmentedControl(p, layout,
            [
                new(AppStrings.Get("settings.primary_model"), !Tutor, () => { if (!Busy) OnSelectRole(false); }),
                new(AppStrings.Get("nav.tutor"), Tutor, () => { if (!Busy) OnSelectRole(true); })
            ]));
        if (Tutor) nodes.Add(UiPrimitives.AlertBanner(p, AppStrings.Get(Shared ? "settings.tutor_shared" : "settings.tutor_override"), UiTone.Info));

        UiSegmentItem Protocol(string id, string label) => new(label, draft.Protocol == id, () =>
        {
            if (Busy) return;
            draft.ChangeProtocol(id);
            Invalidate();
        });
        nodes.Add(UiPrimitives.SegmentedControl(p, layout,
        [
            Protocol("chat_completions", "Chat Completions"), Protocol("responses", "Responses"),
            Protocol("anthropic_messages", "Anthropic Messages"), Protocol("google_interactions", "Google Interactions"),
            Protocol("google_generate_content", "Google generateContent")
        ]));
        Node Field(string label, string value, Action<string> update, bool secret = false) =>
            UiPrimitives.SettingField(p, label, value, update, secret, disabled: Busy);
        nodes.Add(Field("settings.endpoint", draft.Endpoint, s => { draft.ChangeEndpoint(s); Invalidate(); }));
        nodes.Add(UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : 2, 8,
        [
            Field("settings.provider", draft.Provider, s => draft.Provider = s),
            Field("settings.model_id", draft.Model, s => { draft.ChangeModel(s); Invalidate(); })
        ]));
        nodes.Add(Field("settings.secret", draft.NewKey, s =>
        {
            var refresh = draft.SupportsTools;
            draft.ChangeKey(s);
            if (refresh) Invalidate();
        }, true));
        nodes.Add(new Text($"{AppStrings.Get("settings.preview_url")} · {draft.Preview ?? "—"}")
            { Style = $"font-size:13px; color:{p.MutedInk}; overflow-wrap:anywhere;" });
        nodes.Add(UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : 2, 8,
        [
            Field("settings.context_tokens", draft.ContextTokens, s => draft.ContextTokens = s),
            Field("settings.output_tokens", draft.OutputTokens, s => draft.OutputTokens = s)
        ]));
        if (!Tutor)
            nodes.Add(UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : 3, 8,
            [
                Field("price.in", draft.InputRate, s => draft.InputRate = s),
                Field("price.out", draft.OutputRate, s => draft.OutputRate = s),
                Field("price.cached", draft.CachedRate, s => draft.CachedRate = s),
                Field("price.tokens", draft.RunTokens, s => draft.RunTokens = s),
                Field("price.run", draft.RunCost, s => draft.RunCost = s),
                Field("price.daily", draft.DailyCost, s => draft.DailyCost = s)
            ]));

        UiSegmentItem Tools(bool enabled) => new(AppStrings.Get(enabled ? "settings.tools_on" : "settings.tools_off"),
            draft.SupportsTools == enabled, () => { if (!Busy) { draft.SupportsTools = enabled; Invalidate(); } });
        nodes.Add(UiPrimitives.SegmentedControl(p, layout, [Tools(false), Tools(true)]));
        var actions = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        void Add(string key, TextModelAction action) => actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(key),
            action == TextModelAction.Save ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
            () => OnApply?.Invoke(action), enabled: !Busy, compact: true));
        Add("settings.test_connection", TextModelAction.Test);
        Add("settings.probe_tools", TextModelAction.ProbeTools);
        Add("settings.read_limits", TextModelAction.ReadLimits);
        Add("settings.save_model", TextModelAction.Save);
        if (Tutor && !Shared) Add("settings.use_primary", TextModelAction.UsePrimary);
        nodes.Add(actions);
        if (Busy || Feedback is not null)
            nodes.Add(UiPrimitives.AlertBanner(p, Busy ? AppStrings.Get("settings.working") : Feedback!, UiTone.Info));
        return UiPrimitives.SectionCard(p, layout, AppStrings.Get("settings.section.llm"),
            AppStrings.Get("settings.probe_notice"), children: nodes.ToArray());
    }
}
