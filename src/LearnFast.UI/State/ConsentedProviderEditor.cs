using LearnFast.App.UI.Localization;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.App.State;

/// <summary>有独立在线授权的模型卡片。授权绑定当前服务、凭据和模型，任何一项变化后均需重新同意。</summary>
public abstract class ConsentedProviderEditor
{
    private readonly string? _savedEndpoint;
    private readonly string? _savedKey;
    public string Mode { get; private set; }
    public string Endpoint { get; private set; }
    public string Model { get; private set; }
    public string NewKey { get; private set; } = "";
    public bool Consent { get; private set; }
    public string Directory { get; set; }

    protected ConsentedProviderEditor(string mode, string? directory, string? endpoint, string? key, string? model, bool consent)
    {
        _savedEndpoint = endpoint?.TrimEnd('/');
        _savedKey = key;
        Mode = mode;
        Directory = directory ?? "";
        Endpoint = _savedEndpoint ?? "";
        Model = model ?? "";
        Consent = mode == "online" && consent;
    }

    public virtual void Choose(string mode)
    {
        if (mode == Mode) return;
        if (mode is not ("online" or "disabled" or "local")) throw new ArgumentOutOfRangeException(nameof(mode));
        Mode = mode;
        Consent = false;
        NewKey = "";
    }

    public void ToggleConsent() => Consent = Mode == "online" && !Consent;
    public void ChangeEndpoint(string value)
    {
        if (Endpoint == value) return;
        Endpoint = value;
        Consent = false;
        NewKey = "";
    }
    public void ChangeModel(string value)
    {
        if (Model != value) Consent = false;
        Model = value;
    }
    public void ChangeKey(string value)
    {
        if (NewKey != value) Consent = false;
        NewKey = value;
    }

    protected (string Url, string Model, string Key) ReadOnline()
    {
        var url = Endpoint.Trim().TrimEnd('/');
        if (!LlmEndpoint.TryValidatePublicHttpsUri(url, out var uri) || uri is null || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || string.IsNullOrWhiteSpace(Model))
            throw new FormatException(AppStrings.Get("settings.invalid_provider"));
        var key = string.IsNullOrWhiteSpace(NewKey) && url == _savedEndpoint ? _savedKey : NewKey.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            throw new FormatException(AppStrings.Get(url == _savedEndpoint ? "settings.key_required" : "settings.replace_key"));
        if (!Consent) throw new FormatException(AppStrings.Get("settings.require_consent"));
        return (url, Model.Trim(), key);
    }

    protected string? ModelDirectory() => string.IsNullOrWhiteSpace(Directory) ? null : Directory.Trim();
}
