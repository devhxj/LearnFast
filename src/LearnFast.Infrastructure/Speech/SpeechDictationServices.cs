using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json;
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
    UnsupportedPlatform
}

/// <summary>音频采集探针结果。</summary>
public sealed record AudioCaptureProbeResult(AudioCaptureStatus Status, int DeviceCount, string Message)
{
    public bool IsAvailable => Status == AudioCaptureStatus.Available;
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
public sealed record SherpaModelReadiness(bool RuntimeLibraryPresent, bool ModelFilesPresent, string Message)
{
    public bool IsReady => RuntimeLibraryPresent && ModelFilesPresent;
}

/// <summary>
/// 检查本地 <c>sherpa-onnx</c> 运行库与 Zipformer/SenseVoice 模型目录就绪度。
/// </summary>
/// <remarks>
/// M0 V5 探针已确认 <c>org.k2fsa.sherpa.onnx 2.0.4</c> 携带 <c>onnxruntime.dll 1.28.2</c>，与检索层 <c>1.32.0</c> 冲突；
/// 因此核心包默认不混装 <c>sherpa-onnx</c> 原生库，而是在运行时按独立目录或分包探测并给出明确中文降级提示。
/// </remarks>
public static class SherpaOnnxRuntimeProbe
{
    public static SherpaModelReadiness Probe(string? localModelDir)
    {
        var hasRuntime = LocalSpeechWorker.Installed;
        var hasModel = LocalSpeechWorker.Locate(localModelDir, LocalSpeechWorker.Streaming, null) is not null;

        if (!hasRuntime)
        {
            return new SherpaModelReadiness(false, hasModel, "尚未安装本地语音识别运行库（sherpa-onnx）；可继续使用键盘输入或在设置中配置在线转写。");
        }

        if (!hasModel)
        {
            return new SherpaModelReadiness(true, false, "未找到本地中英流式语音模型文件（tokens.txt 与 *.onnx），请在设置中下载或指定模型目录。");
        }

        return new SherpaModelReadiness(true, true, "本地 sherpa-onnx 流式语音模型已就绪。");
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
public sealed class HybridSpeechRecognizer : ISpeechRecognizer, IDisposable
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

        if (string.Equals(cfg.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            var model = LocalSpeechWorker.Locate(cfg.LocalModelDir, LocalSpeechWorker.Streaming, _dataDirectory);
            var readiness = SherpaOnnxRuntimeProbe.Probe(model);
            if (!readiness.IsReady || model is null)
                throw new SpeechUnavailableException(readiness.RuntimeLibraryPresent ? "missing_asr_model" : "missing_asr_runtime", readiness.Message);
            await foreach (var segment in LocalSpeechWorker.Recognize(pcm16kMonoStream, model, null, cancellationToken).ConfigureAwait(false))
                yield return segment;
            yield break;
        }

        throw new SpeechUnavailableException("online_stream_unsupported", "在线转写仅支持文件级上传（audio/transcriptions），请改用离线转写。");
    }

    public async Task<IReadOnlyList<SpeechTranscriptSegment>> TranscribeAsync(
        string mediaFilePath,
        string language = "auto",
        IReadOnlyList<string>? hotwords = null,
        CancellationToken cancellationToken = default)
    {
        var cfg = _fileConfig();
        if (string.Equals(cfg.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            var model = LocalSpeechWorker.Locate(cfg.LocalModelDir, LocalSpeechWorker.Offline, _dataDirectory);
            if (!LocalSpeechWorker.Installed || model is null)
                throw new SpeechUnavailableException(LocalSpeechWorker.Installed ? "missing_asr_model" : "missing_asr_runtime", "SenseVoice");
            await using var file = File.OpenRead(mediaFilePath);
            await using var pcm = WavePcmReader.Open(file);
            var result = new List<SpeechTranscriptSegment>();
            await foreach (var segment in LocalSpeechWorker.Recognize(pcm, model, language, cancellationToken).ConfigureAwait(false))
                result.Add(segment);
            return result;
        }

        if (!string.Equals(cfg.ProviderType, "online", StringComparison.OrdinalIgnoreCase)
            || !cfg.OnlineConsent
            || string.IsNullOrWhiteSpace(cfg.Endpoint)
            || string.IsNullOrWhiteSpace(cfg.ApiKey)
            || !LlmEndpoint.TryValidatePublicHttpsUri(cfg.Endpoint, out _))
        {
            throw new SpeechUnavailableException("online_asr_not_configured", "在线转写未配置或未勾选隐私同意。");
        }

        var url = LlmEndpoint.BuildEnhancerUri(cfg.Endpoint, EnhancerEndpointKind.AudioTranscription);
        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);

        using var form = new MultipartFormDataContent();
        await using var fileStream = File.OpenRead(mediaFilePath);
        form.Add(new StreamContent(fileStream), "file", Path.GetFileName(mediaFilePath));
        form.Add(new StringContent(cfg.Model ?? "whisper-1"), "model");
        if (!string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            form.Add(new StringContent(language), "language");
        }

        req.Content = form;
        using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        var body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var text = doc.RootElement.TryGetProperty("text", out var txt) ? txt.GetString() ?? string.Empty : string.Empty;
        return string.IsNullOrWhiteSpace(text) ? [] : [new SpeechTranscriptSegment(text, true)];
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
    private readonly IAudioCaptureProbe _probe;
    private readonly Func<AsrConfigPayload> _configProvider;
    private string? _lastOriginalText;

    public DictationController(IAudioCaptureProbe probe, Func<AsrConfigPayload> configProvider)
    {
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(configProvider);
        _probe = probe;
        _configProvider = configProvider;
    }

    public DictationState State { get; private set; } = DictationState.Idle;
    public string StatusMessage { get; private set; } = "按住 F9 说话";
    public string InterimText { get; private set; } = string.Empty;
    public string CommittedText { get; private set; } = string.Empty;
    public bool CanUndoCorrection => _lastOriginalText is not null;

    public AudioCaptureProbeResult RefreshAvailability()
    {
        var cfg = _configProvider();
        if (string.Equals(cfg.ProviderType, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            State = DictationState.Unavailable;
            StatusMessage = "语音输入已关闭（可在设置中开启）。";
            return new AudioCaptureProbeResult(AudioCaptureStatus.NoDevice, 0, StatusMessage);
        }

        var device = _probe.Probe();
        if (!device.IsAvailable)
        {
            State = DictationState.Unavailable;
            StatusMessage = device.Message;
            return device;
        }

        if (string.Equals(cfg.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            var readiness = SherpaOnnxRuntimeProbe.Probe(cfg.LocalModelDir);
            if (!readiness.IsReady)
            {
                State = DictationState.Unavailable;
                StatusMessage = readiness.Message;
                return device;
            }
        }

        State = DictationState.Idle;
        StatusMessage = $"按住 {cfg.Hotkey} 说话";
        return device;
    }

    public void OnInterimSegment(string text)
    {
        State = DictationState.Listening;
        InterimText = text ?? string.Empty;
    }

    public HotwordCorrectionResult CommitFinalSegment(string text, IReadOnlyList<GlossaryEntryPayload>? glossary = null)
    {
        InterimText = string.Empty;
        State = DictationState.Idle;
        var cfg = _configProvider();
        var corrected = cfg.EnableGlossaryCorrection
            ? GlossaryHotwordCorrector.ApplyGlossaryAliases(text, glossary)
            : new HotwordCorrectionResult(text, text, []);

        _lastOriginalText = corrected.WasModified ? corrected.OriginalText : null;
        CommittedText = corrected.CorrectedText;
        StatusMessage = corrected.WasModified
            ? $"已按术语表纠偏 {corrected.AppliedReplacements.Count} 处（可撤销）"
            : $"按住 {cfg.Hotkey} 说话";
        return corrected;
    }

    public string? UndoLastCorrection()
    {
        if (_lastOriginalText is null)
        {
            return null;
        }

        CommittedText = _lastOriginalText;
        _lastOriginalText = null;
        StatusMessage = "已撤销术语纠偏，恢复原识别文本。";
        return CommittedText;
    }
}
