using System.Globalization;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.App;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.State;

/// <summary>语音输入和朗读独立编辑。试录、试听只使用当前草稿，保存才改变全局路由。</summary>
public sealed class SpeechEditor : ConsentedProviderEditor
{
    public static IReadOnlyList<string> Hotkeys { get; } = Enumerable.Range(1, 12).Select(i => $"F{i}").ToArray();
    public static IReadOnlyList<string> Languages { get; } = ["auto", "zh", "en"];
    public bool Microphone { get; }
    public string Language { get; set; } = "auto";
    public string Hotkey { get; set; } = AsrConfigPayload.DefaultHotkey;
    public bool Correction { get; set; }
    public bool FormatProse { get; set; }
    public bool ConfirmAutoDictation { get; set; }
    public string OfflineDirectory { get; set; } = "";
    public string Speed { get; set; } = "1";
    public string Voice { get; set; } = "";
    private readonly AsrConfigPayload? _asr;
    private readonly EnhancerProviderCardPayload? _tts;

    public SpeechEditor(AsrConfigPayload input)
        : base(input.ProviderType, input.LocalModelDir, input.Endpoint, input.ApiKey, input.Model, input.OnlineConsent)
    {
        Microphone = true;
        _asr = input;
        Language = Languages.Contains(input.Language) ? input.Language : "auto";
        Hotkey = Hotkeys.Contains(input.Hotkey) ? input.Hotkey : AsrConfigPayload.DefaultHotkey;
        Correction = input.EnableGlossaryCorrection;
        FormatProse = input.FormatProse;
        ConfirmAutoDictation = input.ConfirmAutoDictation;
        OfflineDirectory = input.OfflineModelDir ?? "";
    }

    public SpeechEditor(EnhancerProviderCardPayload narration)
        : base(narration.Enabled ? narration.ProviderType : "disabled", narration.LocalModelDir, narration.Endpoint,
            narration.ApiKey, narration.Model, narration.OnlineConsent)
    {
        _tts = narration;
        Voice = narration.Voice ?? "";
        Speed = narration.Speed.ToString("0.##", CultureInfo.CurrentCulture);
    }

    public override void Choose(string mode)
    {
        if (!Microphone && mode != Mode && mode != "disabled")
            Voice = _tts?.ProviderType == mode ? _tts.Voice ?? "" : "";
        base.Choose(mode);
    }

    public AsrConfigPayload Input()
    {
        if (_asr is null || !Hotkeys.Contains(Hotkey) || !Languages.Contains(Language)) throw new InvalidOperationException();
        var config = _asr with
        {
            ProviderType = Mode, Language = Language, Hotkey = Hotkey, EnableGlossaryCorrection = Correction,
            FormatProse = FormatProse, ConfirmAutoDictation = ConfirmAutoDictation,
            LocalModelDir = ModelDirectory(), OfflineModelDir = string.IsNullOrWhiteSpace(OfflineDirectory) ? null : OfflineDirectory.Trim(),
            OnlineConsent = false
        };
        if (Mode != "online") return config;
        var remote = ReadOnline();
        return config with { Endpoint = remote.Url, ApiKey = remote.Key, Model = remote.Model, OnlineConsent = true };
    }

    public EnhancerProviderCardPayload Narration()
    {
        if (_tts is null) throw new InvalidOperationException();
        if (Mode == "disabled") return _tts with { Enabled = false, OnlineConsent = false };
        if (!double.TryParse(Speed, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var speed)
            || !double.IsFinite(speed) || speed is < TtsService.MinSpeed or > TtsService.MaxSpeed)
            throw new FormatException(AppStrings.Get("speech.invalid_speed"));
        var voice = Voice.Trim();
        var config = _tts with { Enabled = true, Speed = Math.Round(speed, 2), ProviderType = Mode, LocalModelDir = ModelDirectory() };
        if (Mode == "local")
        {
            if (voice is "" or "zh_default") voice = "0";
            if (!int.TryParse(voice, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new FormatException(AppStrings.Get("speech.local_voice_hint"));
            return config with { Voice = voice, OnlineConsent = false };
        }
        if (voice.Length == 0) throw new FormatException(AppStrings.Get("speech.remote_voice_hint"));
        var remote = ReadOnline();
        return config with { Voice = voice, Endpoint = remote.Url, ApiKey = remote.Key, Model = remote.Model, OnlineConsent = true };
    }
}
