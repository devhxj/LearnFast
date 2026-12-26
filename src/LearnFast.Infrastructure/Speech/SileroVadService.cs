using System.Buffers.Binary;
using LearnFast.Core.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace LearnFast.Infrastructure.Speech;

/// <summary>
/// 本地 Silero VAD（<c>silero_vad.onnx</c>，16 kHz 单声道 512 采样点帧）语音活动检测服务。
/// </summary>
/// <remarks>
/// 使用预分配固定张量缓冲（<c>x[1,512]</c>、<c>h[2,1,64]</c>、<c>c[2,1,64]</c>）与原地状态回写，
/// 避免流式检测中按帧分配堆数组；模型文件缺失时静默报告不可用，<see cref="TrimSilence"/> 原样保留音频不阻断业务。
/// </remarks>
public sealed class SileroVadService : IVoiceActivityDetector, IDisposable
{
    public const int SampleRateHz = 16_000;
    public const int FrameSamples = 512;
    private const int StateElements = 2 * 1 * 64;

    private readonly Func<string?> _modelPathProvider;
    private readonly Lock _sync = new();
    private readonly float[] _frameBuffer = new float[FrameSamples];
    private readonly float[] _hState = new float[StateElements];
    private readonly float[] _cState = new float[StateElements];
    private readonly DenseTensor<float> _frameTensor;
    private readonly DenseTensor<float> _hTensor;
    private readonly DenseTensor<float> _cTensor;
    private readonly NamedOnnxValue[] _reusableInputs;

    private string? _loadedModelPath;
    private InferenceSession? _session;

    public SileroVadService(string? modelPath)
        : this(() => modelPath)
    {
    }

    public SileroVadService(Func<string?> modelPathProvider)
    {
        ArgumentNullException.ThrowIfNull(modelPathProvider);
        _modelPathProvider = modelPathProvider;
        _frameTensor = new DenseTensor<float>(_frameBuffer.AsMemory(), [1, FrameSamples]);
        _hTensor = new DenseTensor<float>(_hState.AsMemory(), [2, 1, 64]);
        _cTensor = new DenseTensor<float>(_cState.AsMemory(), [2, 1, 64]);
        _reusableInputs =
        [
            NamedOnnxValue.CreateFromTensor("x", _frameTensor),
            NamedOnnxValue.CreateFromTensor("h", _hTensor),
            NamedOnnxValue.CreateFromTensor("c", _cTensor)
        ];
    }

    public bool IsAvailable
    {
        get
        {
            var path = _modelPathProvider();
            return !string.IsNullOrWhiteSpace(path) && File.Exists(path);
        }
    }

    public void ResetState()
    {
        lock (_sync)
        {
            Array.Clear(_hState);
            Array.Clear(_cState);
        }
    }

    public float EvaluateFrame(ReadOnlySpan<float> pcm16kFrame512)
    {
        var path = _modelPathProvider();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || pcm16kFrame512.IsEmpty)
        {
            return 0f;
        }

        lock (_sync)
        {
            EnsureLoadedLocked(path);
            return EvaluateFrameLocked(pcm16kFrame512);
        }
    }

    public IReadOnlyList<SpeechActivitySegment> DetectSegments(
        ReadOnlySpan<float> pcm16kMono,
        float speechThreshold = 0.5f,
        int minSpeechMs = 160,
        int minSilenceMs = 250,
        int speechPadMs = 64)
    {
        var path = _modelPathProvider();
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || pcm16kMono.IsEmpty)
        {
            return [];
        }

        var threshold = Math.Clamp(speechThreshold, 0.05f, 0.98f);
        var exitThreshold = Math.Max(0.02f, threshold - 0.15f);
        var minSpeechSamples = Math.Max(FrameSamples, minSpeechMs * SampleRateHz / 1000);
        var minSilenceSamples = Math.Max(FrameSamples, minSilenceMs * SampleRateHz / 1000);
        var padSamples = Math.Max(0, speechPadMs * SampleRateHz / 1000);

        var segments = new List<SpeechActivitySegment>();

        lock (_sync)
        {
            EnsureLoadedLocked(path);
            Array.Clear(_hState);
            Array.Clear(_cState);

            var inSpeech = false;
            var speechStart = 0;
            var silenceStart = -1;
            var peakProb = 0f;

            for (var offset = 0; offset < pcm16kMono.Length; offset += FrameSamples)
            {
                var len = Math.Min(FrameSamples, pcm16kMono.Length - offset);
                var prob = EvaluateFrameLocked(pcm16kMono.Slice(offset, len));

                if (prob >= threshold)
                {
                    if (!inSpeech)
                    {
                        inSpeech = true;
                        speechStart = offset;
                        peakProb = prob;
                    }
                    else if (prob > peakProb)
                    {
                        peakProb = prob;
                    }

                    silenceStart = -1;
                }
                else if (inSpeech)
                {
                    if (prob > peakProb)
                    {
                        peakProb = prob;
                    }

                    if (prob < exitThreshold)
                    {
                        if (silenceStart < 0)
                        {
                            silenceStart = offset;
                        }
                        else if (offset + len - silenceStart >= minSilenceSamples)
                        {
                            TryAddSegment(segments, speechStart, silenceStart, peakProb, pcm16kMono.Length, minSpeechSamples, padSamples);
                            inSpeech = false;
                            silenceStart = -1;
                            peakProb = 0f;
                        }
                    }
                    else
                    {
                        silenceStart = -1;
                    }
                }
            }

            if (inSpeech)
            {
                var endSample = silenceStart >= 0 ? silenceStart : pcm16kMono.Length;
                TryAddSegment(segments, speechStart, endSample, peakProb, pcm16kMono.Length, minSpeechSamples, padSamples);
            }
        }

        return segments;
    }

    /// <summary>直接从 16-bit 小端 PCM 字节流检测语音区间（适配麦克风与 WAV 原始缓冲）。</summary>
    public IReadOnlyList<SpeechActivitySegment> DetectSegmentsFromPcm16(
        ReadOnlySpan<byte> pcm16LeBytes,
        float speechThreshold = 0.5f,
        int minSpeechMs = 160,
        int minSilenceMs = 250,
        int speechPadMs = 64)
    {
        var sampleCount = pcm16LeBytes.Length / 2;
        if (sampleCount == 0 || !IsAvailable)
        {
            return [];
        }

        var floats = new float[sampleCount];
        const float scale = 1.0f / 32768.0f;
        for (var i = 0; i < sampleCount; i++)
        {
            floats[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm16LeBytes.Slice(i * 2, 2)) * scale;
        }

        return DetectSegments(floats, speechThreshold, minSpeechMs, minSilenceMs, speechPadMs);
    }

    public float[] TrimSilence(ReadOnlySpan<float> pcm16kMono, float speechThreshold = 0.5f)
    {
        if (pcm16kMono.IsEmpty)
        {
            return [];
        }

        if (!IsAvailable)
        {
            return pcm16kMono.ToArray();
        }

        var segments = DetectSegments(pcm16kMono, speechThreshold);
        if (segments.Count == 0)
        {
            return [];
        }

        var totalSamples = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            totalSamples += segments[i].EndSample - segments[i].StartSample;
        }

        var trimmed = new float[totalSamples];
        var cursor = 0;
        for (var i = 0; i < segments.Count; i++)
        {
            var seg = segments[i];
            var len = seg.EndSample - seg.StartSample;
            pcm16kMono.Slice(seg.StartSample, len).CopyTo(trimmed.AsSpan(cursor, len));
            cursor += len;
        }

        return trimmed;
    }

    /// <summary>释放 ONNX 会话以响应低内存回调，下次检测时按需重建。</summary>
    public void ReleaseSession()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
            _loadedModelPath = null;
            Array.Clear(_hState);
            Array.Clear(_cState);
        }
    }

    public void Dispose() => ReleaseSession();

    private float EvaluateFrameLocked(ReadOnlySpan<float> frame)
    {
        if (frame.Length >= FrameSamples)
        {
            frame[..FrameSamples].CopyTo(_frameBuffer);
        }
        else
        {
            Array.Clear(_frameBuffer);
            frame.CopyTo(_frameBuffer);
        }

        using var results = _session!.Run(_reusableInputs);
        var prob = 0f;
        for (var i = 0; i < results.Count; i++)
        {
            var item = results[i];
            if (string.Equals(item.Name, "prob", StringComparison.Ordinal))
            {
                prob = item.AsTensor<float>()[0, 0];
            }
            else if (string.Equals(item.Name, "new_h", StringComparison.Ordinal))
            {
                CopyTensorTo(item.AsTensor<float>(), _hState);
            }
            else if (string.Equals(item.Name, "new_c", StringComparison.Ordinal))
            {
                CopyTensorTo(item.AsTensor<float>(), _cState);
            }
        }

        return prob;
    }

    private static void CopyTensorTo(Tensor<float> tensor, float[] destination)
    {
        if (tensor is DenseTensor<float> dense && dense.Buffer.Length == destination.Length)
        {
            dense.Buffer.Span.CopyTo(destination);
            return;
        }

        var idx = 0;
        foreach (var v in tensor)
        {
            if (idx >= destination.Length) break;
            destination[idx++] = v;
        }
    }

    private static void TryAddSegment(
        List<SpeechActivitySegment> segments,
        int rawStart,
        int rawEnd,
        float peakProb,
        int totalLength,
        int minSpeechSamples,
        int padSamples)
    {
        if (rawEnd - rawStart < minSpeechSamples)
        {
            return;
        }

        var start = Math.Max(0, rawStart - padSamples);
        var end = Math.Min(totalLength, rawEnd + padSamples);

        // 若加垫片后与前一段重叠，直接合并，避免裁剪音频时重复采样。
        if (segments.Count > 0 && start <= segments[^1].EndSample)
        {
            var prev = segments[^1];
            var mergedEnd = Math.Max(prev.EndSample, end);
            segments[^1] = new SpeechActivitySegment(
                prev.StartSample,
                mergedEnd,
                (double)prev.StartSample / SampleRateHz,
                (double)mergedEnd / SampleRateHz,
                Math.Max(prev.PeakProbability, peakProb));
            return;
        }

        segments.Add(new SpeechActivitySegment(
            start,
            end,
            (double)start / SampleRateHz,
            (double)end / SampleRateHz,
            peakProb));
    }

    private void EnsureLoadedLocked(string modelPath)
    {
        if (_session is not null && string.Equals(_loadedModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _session?.Dispose();
        _session = null;
        _loadedModelPath = null;

        using var sessionOptions = new SessionOptions();
        sessionOptions.IntraOpNumThreads = 1;
        sessionOptions.InterOpNumThreads = 1;

        _session = new InferenceSession(modelPath, sessionOptions);
        _loadedModelPath = modelPath;
        Array.Clear(_hState);
        Array.Clear(_cState);
    }
}
