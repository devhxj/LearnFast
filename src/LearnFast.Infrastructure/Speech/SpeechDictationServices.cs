using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Speech;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.Infrastructure.Speech;

/// <summary>音频采集设备可用性状态。</summary>
public enum AudioCaptureStatus
{
    Available,
    NoDevice,
    DeviceBusy,
    PermissionDenied,
    UnsupportedPlatform,
    Disabled
}

/// <summary>音频采集探针结果。</summary>
public sealed record AudioCaptureProbeResult(AudioCaptureStatus Status, int DeviceCount, string Message)
{
    public bool IsAvailable => Status == AudioCaptureStatus.Available;
    public string? Diagnostic => Status switch
    {
        AudioCaptureStatus.Available => null,
        AudioCaptureStatus.DeviceBusy => "mic_busy",
        AudioCaptureStatus.PermissionDenied => "mic_denied",
        AudioCaptureStatus.UnsupportedPlatform => "mic_unsupported",
        AudioCaptureStatus.Disabled => "asr_disabled",
        _ => "mic_missing"
    };
}

/// <summary>口述麦克风采集设备探针抽象。</summary>
public interface IAudioCaptureProbe
{
    AudioCaptureProbeResult Probe();
}

/// <summary>
/// Windows 音频输入设备探针（纯 P/Invoke <c>winmm.dll</c> <c>waveInGetNumDevs</c>，零新增包、NativeAOT 安全）。
/// </summary>
public sealed partial class WindowsAudioCaptureProbe : IAudioCaptureProbe
{
    public AudioCaptureProbeResult Probe()
    {
        if (!OperatingSystem.IsWindows())
        {
            return new AudioCaptureProbeResult(AudioCaptureStatus.UnsupportedPlatform, 0, "当前平台尚未接入本地麦克风采集。");
        }

        try
        {
            var count = GetWaveInDeviceCount();
            return count > 0
                ? new AudioCaptureProbeResult(AudioCaptureStatus.Available, count, $"检测到 {count} 个音频输入设备（16 kHz 单声道口述就绪）。")
                : new AudioCaptureProbeResult(AudioCaptureStatus.NoDevice, 0, "未检测到可用麦克风，请在系统设置中连接或启用输入设备后重试。");
        }
        catch (Exception ex)
        {
            return new AudioCaptureProbeResult(AudioCaptureStatus.DeviceBusy, 0, $"检测麦克风失败：{ex.Message}");
        }
    }

    [SupportedOSPlatform("windows")]
    private static int GetWaveInDeviceCount() => (int)waveInGetNumDevs();

    [SupportedOSPlatform("windows")]
    [LibraryImport("winmm.dll")]
    private static partial uint waveInGetNumDevs();
}

/// <summary>本地 <c>sherpa-onnx</c> 运行库与流式模型就绪度状态。</summary>
public sealed record SherpaModelReadiness(bool RuntimeLibraryPresent, string? StreamingDirectory,
    bool NeedsConfirmation, string? ConfirmationDirectory)
{
    public bool ModelFilesPresent => StreamingDirectory is not null && (!NeedsConfirmation || ConfirmationDirectory is not null);
    public bool IsReady => RuntimeLibraryPresent && ModelFilesPresent;
    public string? Diagnostic => !RuntimeLibraryPresent ? "missing_asr_runtime" :
        StreamingDirectory is null ? "missing_asr_model" : !ModelFilesPresent ? "missing_final_model" : null;
}

/// <summary>
/// 检查本地 <c>sherpa-onnx</c> 运行库与 Zipformer/SenseVoice 模型目录就绪度。
/// </summary>
/// <remarks>
/// M0 V5 探针已确认 <c>org.k2fsa.sherpa.onnx 2.0.4</c> 携带 <c>onnxruntime.dll 1.28.2</c>，与检索层 <c>1.32.0</c> 冲突；
/// 因此核心包默认不混装 <c>sherpa-onnx</c> 原生库。探测独立进程和模型文件后，由界面按诊断码显示提示。
/// </remarks>
public static class SherpaOnnxRuntimeProbe
{
    public static SherpaModelReadiness Probe(AsrConfigPayload config, string? dataDirectory = null)
    {
        var hasRuntime = LocalSpeechWorker.Installed;
        var streaming = LocalSpeechWorker.Locate(config.LocalModelDir, LocalSpeechWorker.Streaming, dataDirectory);
        var confirm = config.Language != "auto";
        var final = confirm ? LocalSpeechWorker.Locate(config.OfflineModelDir, LocalSpeechWorker.Offline, dataDirectory) : null;
        return new(hasRuntime, streaming, confirm, final);
    }
}

/// <summary>语音识别不可用异常（携带结构化原因码，供 UI 状态角标展示）。</summary>
public sealed class SpeechUnavailableException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// 按 <c>provider_type</c>（<c>local</c> / <c>online</c> / <c>disabled</c>）分派的混合语音识别器。
/// </summary>
public sealed partial class HybridSpeechRecognizer : ISpeechRecognizer, IDisposable
{
    private readonly Func<AsrConfigPayload> _configProvider;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    private readonly string? _dataDirectory;

    private readonly Func<AsrConfigPayload> _fileConfig;

    public HybridSpeechRecognizer(Func<AsrConfigPayload> configProvider, HttpClient? httpClient = null,
        string? dataDirectory = null, Func<AsrConfigPayload>? fileConfig = null)
    {
        ArgumentNullException.ThrowIfNull(configProvider);
        _configProvider = configProvider;
        _fileConfig = fileConfig ?? configProvider;
        _dataDirectory = dataDirectory;
        if (httpClient is null)
        {
            _http = SafeHttpClientFactory.CreatePublicHttpsClient();
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = false;
        }
    }

    public async IAsyncEnumerable<SpeechTranscriptSegment> StreamAsync(
        Stream pcm16kMonoStream,
        string language = "auto",
        IReadOnlyList<string>? hotwords = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var cfg = _configProvider();
        if (string.Equals(cfg.ProviderType, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            throw new SpeechUnavailableException("asr_disabled", "语音输入已在设置中关闭。");
        }

        language = ResolveLanguage(language, cfg);
        if (cfg.ProviderType == "online")
        {
            await foreach (var segment in RecognizeMicrophoneOnlineAsync(cfg, pcm16kMonoStream, language, cancellationToken).ConfigureAwait(false))
                yield return segment;
            yield break;
        }
        if (cfg.ProviderType != "local") throw new SpeechUnavailableException("asr_disabled", "ASR");

        // Zipformer 提供双语实时预览，固定语言时由支持语言参数的 SenseVoice 在松键后确定最终文本。
        var profile = SherpaOnnxRuntimeProbe.Probe(cfg with { Language = language }, _dataDirectory);
        if (profile.Diagnostic is { } code) throw new SpeechUnavailableException(code, code);
        var model = profile.StreamingDirectory!;
        var finalModel = profile.ConfirmationDirectory;
        using var recording = finalModel is null ? null : new MemoryStream();
        var preview = "";
        await foreach (var segment in LocalSpeechWorker.Recognize(pcm16kMonoStream, model, null, cancellationToken, recording).ConfigureAwait(false))
        {
            if (recording is null) yield return segment;
            else
            {
                var combined = (preview + " " + segment.Text).Trim();
                if (segment.IsFinal) preview = combined;
                yield return segment with { Text = combined, IsFinal = false };
            }
        }
        if (recording is null || recording.Length == 0) yield break;
        recording.Position = 0;
        await foreach (var segment in LocalSpeechWorker.Recognize(recording, finalModel!, language, cancellationToken).ConfigureAwait(false))
            yield return segment;
    }

    public async Task<IReadOnlyList<SpeechTranscriptSegment>> TranscribeAsync(
        string mediaFilePath,
        string language = "auto",
        IReadOnlyList<string>? hotwords = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = _fileConfig();
        language = ResolveLanguage(language, cfg);
        if (string.Equals(cfg.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            var model = LocalSpeechWorker.Locate(cfg.OfflineModelDir ?? cfg.LocalModelDir, LocalSpeechWorker.Offline, _dataDirectory);
            if (!LocalSpeechWorker.Installed || model is null)
                throw new SpeechUnavailableException(LocalSpeechWorker.Installed ? "missing_final_model" : "missing_asr_runtime", "SenseVoice");
            return await LocalSpeechWorker.RecognizeFileAsync(mediaFilePath, model, language, cancellationToken).ConfigureAwait(false);
        }

        EnsureOnlineReady(cfg);
        await using var fileStream = File.OpenRead(mediaFilePath);
        return await UploadAsync(cfg, fileStream, "audio" + Path.GetExtension(mediaFilePath), language, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}

/// <summary>口述状态机枚举。</summary>
public enum DictationState
{
    Idle,
    Listening,
    Processing,
    Unavailable,
    Error
}

/// <summary>
/// 输入框口述状态机控制器：协调设备探测、流式中间/最终结果、术语热词纠偏与一键撤销。
/// </summary>
public sealed class DictationController
{
    public const int MaxRecordingSeconds = 60;
    private readonly IAudioCaptureProbe _probe;
    private readonly string? _dataDirectory;
    private readonly Func<AsrConfigPayload> _configProvider;
    private string? _lastOriginalText;

    public DictationController(IAudioCaptureProbe probe, Func<AsrConfigPayload> configProvider, string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(configProvider);
        _probe = probe;
        _dataDirectory = dataDirectory;
        _configProvider = configProvider;
    }

    public DictationState State { get; private set; } = DictationState.Idle;
    public string? Diagnostic { get; private set; }
    public int CorrectionCount { get; private set; }
    public string Hotkey => _configProvider().Hotkey;
    public string InterimText { get; private set; } = string.Empty;
    public string CommittedText { get; private set; } = string.Empty;
    public bool CanUndoCorrection => _lastOriginalText is not null;

    /// <summary>首次引导只探测采集入口，不打开麦克风，不受尚未保存的口述设置和模型安装状态影响。</summary>
    public AudioCaptureProbeResult ProbeDevice() => _probe.Probe();

    public AudioCaptureProbeResult RefreshAvailability()
    {
        var cfg = _configProvider();
        var device = cfg.ProviderType is "online" or "local" ? ProbeDevice()
            : new AudioCaptureProbeResult(AudioCaptureStatus.Disabled, 0, "asr_disabled");
        Diagnostic = device.Diagnostic ?? (cfg.ProviderType switch
        {
            "online" when !HybridSpeechRecognizer.OnlineReady(cfg) => "online_asr_not_configured",
            "local" => SherpaOnnxRuntimeProbe.Probe(cfg, _dataDirectory).Diagnostic,
            _ => null
        });
        State = Diagnostic is null ? DictationState.Idle : DictationState.Unavailable;
        CorrectionCount = 0;
        return device;
    }

    public void OnInterimSegment(string text)
    {
        State = DictationState.Listening;
        InterimText = text ?? string.Empty;
    }

    /// <summary>录音被取消或目标控件已切换。中间结果不进入已提交文本和撤销历史。</summary>
    public void DiscardInterim()
    {
        InterimText = string.Empty;
        if (State == DictationState.Listening) State = DictationState.Idle;
    }

    public HotwordCorrectionResult CommitFinalSegment(string text, IReadOnlyList<GlossaryEntryPayload>? glossary = null,
        DictationPurpose purpose = DictationPurpose.Verbatim)
    {
        InterimText = string.Empty;
        State = DictationState.Idle;
        var cfg = _configProvider();
        var corrected = cfg.EnableGlossaryCorrection
            ? GlossaryHotwordCorrector.ApplyGlossaryAliases(text, glossary)
            : new HotwordCorrectionResult(text, text, []);

        if (cfg.FormatProse)
            corrected = corrected with { CorrectedText = DictationFormatter.Format(corrected.CorrectedText, purpose) };
        RememberCorrection(corrected);
        return corrected;
    }

    /// <summary>只有口述目标接受本次修改后才替换撤销状态。一次撤销恢复整段原始识别文本。</summary>
    public void RememberCorrection(HotwordCorrectionResult corrected)
    {
        _lastOriginalText = corrected.WasModified ? corrected.OriginalText : null;
        CommittedText = corrected.CorrectedText;
        CorrectionCount = corrected.AppliedReplacements.Count;
        Diagnostic = corrected.WasModified && CorrectionCount == 0 ? "mic_formatted" : null;
    }

    public string? UndoLastCorrection()
    {
        if (_lastOriginalText is null)
        {
            return null;
        }

        CommittedText = _lastOriginalText;
        _lastOriginalText = null;
        CorrectionCount = 0;
        Diagnostic = "mic_restored";
        return CommittedText;
    }
}
