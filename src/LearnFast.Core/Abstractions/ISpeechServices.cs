namespace LearnFast.Core.Abstractions;

/// <summary>流式口述识别增量结果。</summary>
public sealed record SpeechTranscriptSegment(string Text, bool IsFinal, double StartSeconds = 0, double EndSeconds = 0);

/// <summary>
/// 语音识别抽象，一期接入本地 <c>sherpa-onnx</c> 流式口述，二期复用同一接口接入录音录像离线转写。
/// </summary>
public interface ISpeechRecognizer
{
    IAsyncEnumerable<SpeechTranscriptSegment> StreamAsync(
        Stream pcm16kMonoStream,
        string language = "auto",
        IReadOnlyList<string>? hotwords = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SpeechTranscriptSegment>> TranscribeAsync(
        string mediaFilePath,
        string language = "auto",
        IReadOnlyList<string>? hotwords = null,
        CancellationToken cancellationToken = default);
}

/// <summary>语音活动检测（VAD）识别出的有效人声区间（16 kHz 单声道采样索引与秒数）。</summary>
public sealed record SpeechActivitySegment(
    int StartSample,
    int EndSample,
    double StartSeconds,
    double EndSeconds,
    float PeakProbability);

/// <summary>
/// 本地静音检测（VAD）抽象：在 16 kHz 单声道 PCM 上输出逐帧人声概率、语音区间与去静音裁剪结果。
/// </summary>
public interface IVoiceActivityDetector
{
    bool IsAvailable { get; }

    /// <summary>对单个 512 采样点（32 ms @ 16 kHz）音频帧计算人声概率（模型不可用时返回 0）。</summary>
    float EvaluateFrame(ReadOnlySpan<float> pcm16kFrame512);

    /// <summary>重置流式 LSTM 隐藏状态（开始新一段口述或新音频前调用）。</summary>
    void ResetState();

    /// <summary>扫描整段 16 kHz 单声道 PCM 并返回合并后的语音活动区间。</summary>
    IReadOnlyList<SpeechActivitySegment> DetectSegments(
        ReadOnlySpan<float> pcm16kMono,
        float speechThreshold = 0.5f,
        int minSpeechMs = 160,
        int minSilenceMs = 250,
        int speechPadMs = 64);

    /// <summary>裁剪首尾与长静音片段；若模型不可用则原样返回输入拷贝，确保不阻断口述主路径。</summary>
    float[] TrimSilence(ReadOnlySpan<float> pcm16kMono, float speechThreshold = 0.5f);
}

/// <summary>
/// 语音合成抽象，二期按 <c>provider_type</c> 在本地与在线引擎间分派，并缓存至 <c>tts-cache/</c>。
/// </summary>
public interface ITtsService
{
    Task<Stream> SynthesizeAsync(
        string text,
        string voice,
        double speed = 1.0,
        CancellationToken cancellationToken = default);
}
