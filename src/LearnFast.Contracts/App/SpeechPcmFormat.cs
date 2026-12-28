namespace LearnFast.Contracts.App;

/// <summary>语音管道的 16 kHz 单声道小端 PCM16 格式。宿主和独立进程必须在相同的采样边界分块。</summary>
/// <remarks>语音进程只链接这份常量源码，避免引入主程序的推理库。时间戳使用原始采样数。</remarks>
public static class SpeechPcmFormat
{
    public const int SampleRate = 16_000;
    public const int BytesPerSecond = SampleRate * sizeof(short);
    public const int StreamingFrameSamples = SampleRate / 10;
    /// <summary>限制 SenseVoice 单次解码的内存，同时定义静音检测与解码共同的窗口。</summary>
    public const int TranscriptionBlockSeconds = 25;
    public const int TranscriptionBlockSamples = SampleRate * TranscriptionBlockSeconds;
}
