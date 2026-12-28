using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>首次引导和设置页共用口述表单。试听、试录均为独立的用户动作，打开页面不启用设备。</summary>
public sealed partial class SpeechSettingsView : Component
{
    public required ThemePalette Palette { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public required SpeechEditor Draft { get; set; }
    public bool Busy { get; set; }
    public bool Testing { get; set; }
    public bool Processing { get; set; }
    public string? Feedback { get; set; }
    public Action? OnProbeDevice { get; init; }
    public Action<bool>? OnApply { get; init; }
    public Action? OnStop { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var draft = Draft;
        var mic = draft.Microphone;
        var local = draft.Mode == "local";
        var children = new List<Node>();
        UiSegmentItem Choice(string label, bool selected, Action change) => new(label, selected, () =>
        {
            if (Busy) return;
            change();
            Invalidate();
        });
        children.Add(UiPrimitives.SegmentedControl(p, layout,
            new[] { "disabled", "local", "online" }.Select(mode => Choice(AppStrings.Get("speech." + mode),
                mode == draft.Mode, () => draft.Choose(mode))).ToList()));

        if (draft.Mode == "online")
            children.Add(UiPrimitives.OnlineProvider(p, layout, draft,
                mic ? "speech.mic_consent" : "speech.tts_consent", Busy, () => Invalidate()));

        Node Field(string key, string value, Action<string> assign, string? placeholder = null) =>
            UiPrimitives.SettingField(p, key, value, assign, placeholder: placeholder, disabled: Busy);
        Node Note(string key) => new Text(AppStrings.Get(key)) { Style = $"font-size:13px; color:{p.MutedInk};" };

        if (local)
            children.Add(Field(mic ? "speech.zipformer" : "speech.kokoro", draft.Directory, s => draft.Directory = s,
                AppStrings.Get("settings.local_dir")));
        if (mic && draft.Mode != "disabled")
        {
            if (local)
            {
                children.Add(Field("speech.sense_voice", draft.OfflineDirectory, s => draft.OfflineDirectory = s,
                    AppStrings.Get("settings.local_dir")));
            }
            children.Add(UiPrimitives.SegmentedControl(p, layout, SpeechEditor.Languages.Select(value =>
                Choice(AppStrings.Get("speech." + value), draft.Language == value, () => draft.Language = value)).ToList()));
            if (local)
            {
                if (draft.Language == "auto")
                    children.Add(UiPrimitives.SegmentedControl(p, layout,
                    [
                        Choice(AppStrings.Get("speech.accuracy"), draft.ConfirmAutoDictation, () => draft.ConfirmAutoDictation = true),
                        Choice(AppStrings.Get("speech.speed_first"), !draft.ConfirmAutoDictation, () => draft.ConfirmAutoDictation = false)
                    ]));
                children.Add(Note(draft.Language == "auto" ? "speech.language_hint" : "speech.fixed_language_hint"));
            }
            children.Add(Note("speech.hotkey"));
            children.Add(UiPrimitives.SegmentedControl(p, layout, SpeechEditor.Hotkeys.Select(value =>
                Choice(value, draft.Hotkey == value, () => draft.Hotkey = value)).ToList()));
            children.Add(UiPrimitives.SegmentedControl(p, layout,
            [
                Choice(AppStrings.Get("speech.correction_on"), draft.Correction, () => draft.Correction = true),
                Choice(AppStrings.Get("speech.correction_off"), !draft.Correction, () => draft.Correction = false)
            ]));
            children.Add(Note("speech.format_hint"));
            children.Add(UiPrimitives.SegmentedControl(p, layout,
            [
                Choice(AppStrings.Get("speech.format_on"), draft.FormatProse, () => draft.FormatProse = true),
                Choice(AppStrings.Get("speech.format_off"), !draft.FormatProse, () => draft.FormatProse = false)
            ]));
        }
        if (!mic && draft.Mode != "disabled")
        {
            children.Add(UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : 2, 8,
            [
                Field("share.voice", draft.Voice, v => draft.Voice = v, local ? "0" : ""),
                Field("speech.speed", draft.Speed, v => draft.Speed = v)
            ]));
            children.Add(Note(local ? "speech.local_voice_hint" : "speech.remote_voice_hint"));
            children.Add(UiPrimitives.SegmentedControl(p, layout, new[] { 0.75, 1.0, 1.25, 1.5 }.Select(speed =>
            {
                var value = speed.ToString("0.##", System.Globalization.CultureInfo.CurrentCulture);
                return Choice(value + "×", draft.Speed == value, () => draft.Speed = value);
            }).ToList()));
        }

        var actions = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        var enabled = !Busy && (draft.Mode != "online" || draft.Consent);
        if (mic && OnProbeDevice is not null)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("onboarding.probe_mic"),
                UiButtonVariant.Secondary, OnProbeDevice, enabled: !Busy, compact: true));
        if (Testing)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(Processing ? "speech.cancel_asr" : "speech.stop"),
                UiButtonVariant.TintDanger, () => OnStop?.Invoke(), compact: true));
        else if (draft.Mode != "disabled")
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(mic ? "speech.record" : "speech.play"),
                UiButtonVariant.Secondary, () => OnApply?.Invoke(true), enabled: enabled, compact: true));
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("settings.save_model"),
            UiButtonVariant.Primary, () => OnApply?.Invoke(false), enabled: enabled, compact: true));
        children.Add(actions);
        if (Busy || Feedback is not null)
            children.Add(UiPrimitives.AlertBanner(p, Feedback ?? AppStrings.Get("settings.working"), UiTone.Info));
        return UiPrimitives.SectionCard(p, layout, AppStrings.Get(mic ? "settings.section.speech" : "share.tts_title"),
            AppStrings.Get(mic ? "speech.input_hint" : "speech.output_hint"), children: children.ToArray());
    }
}
