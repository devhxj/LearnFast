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
