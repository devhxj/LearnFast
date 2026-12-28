using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>两项检索增强各自编辑、测试、授权和保存。索引重建只使用已持久化的配置。</summary>
public sealed partial class RetrievalSettingsView : Component
{
    public required ThemePalette Palette { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public required RetrievalEditor Embedding { get; set; }
    public required RetrievalEditor Rerank { get; set; }
    public string? CourseTitle { get; set; }
    public bool Busy { get; set; }
    public string? Feedback { get; set; }
    public Action<RetrievalEditor, bool>? OnApply { get; init; }
    public Action? OnRebuild { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var sections = new List<Node> { Editor(Embedding), Editor(Rerank) };
        if (CourseTitle is { } title)
            sections.Add(UiPrimitives.AlignedRow(p, Layout, AppStrings.Format("settings.rebuild_title", title),
                AppStrings.Get("settings.rebuild_hint"), UiPrimitives.Button(p, Layout, AppStrings.Get("settings.rebuild"),
                    UiButtonVariant.Secondary, () => OnRebuild?.Invoke(), enabled: !Busy, compact: true)));
        if (Busy || Feedback is not null)
            sections.Add(UiPrimitives.AlertBanner(p, Busy ? AppStrings.Get("settings.working") : Feedback!, UiTone.Info));
        return UiPrimitives.SectionCard(p, Layout, AppStrings.Get("settings.section.retrieval"),
            AppStrings.Get("main.retrieval_baseline_note"), children: sections.ToArray());
    }

    private Node Editor(RetrievalEditor draft)
    {
        var p = Palette;
        var vector = draft == Embedding;
        var panel = new Div
        {
            Key = draft, Style = "display:flex; flex-direction:column; width:100%; min-width:0; gap:10px;",
            Children =
            {
                new Text(AppStrings.Get(vector ? "settings.vector" : "settings.rerank")) { Style = $"font-weight:600; color:{p.Ink};" }
            }
        };
        UiSegmentItem Option(string id, string key) => new(AppStrings.Get(key), draft.Mode == id,
            () => { if (Busy) return; draft.Choose(id); Invalidate(); });
        panel.Children.Add(UiPrimitives.SegmentedControl(p, Layout,
        [
            Option("disabled", vector ? "settings.retrieval.mode_fts" : "settings.retrieval.rerank_off"),
            Option("local", vector ? "settings.retrieval.mode_local_bge" : "settings.retrieval.rerank_local"),
            Option("online", vector ? "settings.vector_remote" : "settings.rerank_remote")
        ]));
        if (draft.Mode == "local")
            panel.Children.Add(UiPrimitives.SettingField(p, "settings.local_dir", draft.Directory, v => draft.Directory = v, disabled: Busy));
        if (draft.Mode == "online")
        {
            panel.Children.Add(UiPrimitives.OnlineProvider(p, Layout, draft,
                vector ? "settings.vector_consent" : "settings.rerank_consent", Busy, () => Invalidate()));
        }
        if (!vector && draft.Mode != "disabled")
            panel.Children.Add(UiPrimitives.EqualGrid(Layout.IsCompactPhone ? 1 : 3, 8,
            [
                UiPrimitives.SettingField(p, "settings.candidates", draft.Candidates, v => draft.Candidates = v, disabled: Busy),
                UiPrimitives.SettingField(p, "settings.top_k", draft.TopK, v => draft.TopK = v, disabled: Busy),
                UiPrimitives.SettingField(p, "settings.timeout", draft.Timeout, v => draft.Timeout = v, disabled: Busy)
            ]));
        var actions = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        var enabled = !Busy && (draft.Mode != "online" || draft.Consent);
        if (draft.Mode != "disabled")
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("settings.test_model"), UiButtonVariant.Secondary,
                () => OnApply?.Invoke(draft, true), enabled: enabled, compact: true));
        actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("settings.save_model"), UiButtonVariant.Primary,
            () => OnApply?.Invoke(draft, false), enabled: enabled, compact: true));
        panel.Children.Add(actions);
        return panel;
    }
}
