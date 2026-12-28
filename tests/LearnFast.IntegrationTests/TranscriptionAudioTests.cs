using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class TranscriptionAudioTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task RecordingChecksAllWindowsEvenAfterDetectingSpeechAndRetainsOffsets()
    {
        var block = SpeechPcmFormat.TranscriptionBlockSamples * sizeof(short);
        var recording = new byte[2 * block + 1024];
        recording[0] = recording[block] = recording[2 * block] = 1;
        var detector = new Detector();
        Assert.True(await TranscriptionAudio.PrepareRecordingAsync(recording, detector, Ct));
        Assert.Equal(3, detector.Calls);
        Assert.Equal(0, recording[0]);
        Assert.Equal(1, recording[block]);
        Assert.Equal(0, recording[2 * block]);
    }

    [Fact]
    public async Task RecordingSkipsZeroesAndOnlySuppressesNoiseWhenTheDetectorIsAvailable()
    {
        var detector = new Detector();
        var recording = new byte[4096];
        Assert.False(await TranscriptionAudio.PrepareRecordingAsync(recording, detector, Ct));
        Assert.Equal(0, detector.Calls);
        recording[0] = 1;
        Assert.True(await TranscriptionAudio.PrepareRecordingAsync(recording, new Detector { IsAvailable = false }, Ct));
        Assert.Equal(1, recording[0]);
        Assert.False(await TranscriptionAudio.PrepareRecordingAsync(recording, detector, Ct));
        Assert.Equal(1, detector.Calls);
        Assert.False(recording.AsSpan().ContainsAnyExcept((byte)0));
    }

    [Fact]
    public async Task FilteringKeepsSampleOffsetsAndDoesNotModifyTheOriginal()
    {
        var block = SpeechPcmFormat.TranscriptionBlockSamples * sizeof(short);
        var bytes = new byte[2 * block + 4096];
        bytes[0] = 16; // 第一段只有底噪，第二段全零，最后一段包含微弱语音。
        bytes[2 * block] = 1;
        bytes[^1] = 128;
        using var input = new MemoryStream(bytes, writable: false);
        using var output = new MemoryStream();
        var detector = new Detector();
        await TranscriptionAudio.CopyAsync(input, output, detector, Ct);
        Assert.Equal(2, detector.Calls);
        Assert.Equal(bytes.Length, output.Length);
        Assert.Equal(16, bytes[0]);
        var result = output.ToArray();
        Assert.False(result.AsSpan(0, 2 * block).ContainsAnyExcept((byte)0));
        Assert.Equal(bytes[(2 * block)..], result[(2 * block)..]);
        Assert.Equal(1 / 32768f, detector.FirstSample);
        Assert.Equal(-1f, detector.LastSample);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissingOrFaultyDetectorKeepsTheOriginalPcm(bool available)
    {
        var detector = new Detector { IsAvailable = available, Fail = true };
        byte[] bytes = [1, 0, 0, 0, 2, 0];
        using var input = new MemoryStream(bytes);
        using var output = new MemoryStream();
        await TranscriptionAudio.CopyAsync(input, output, detector, Ct);
        Assert.Equal(bytes, output.ToArray());
        Assert.Equal(available ? 1 : 0, detector.Calls);
    }

    [Fact]
    public async Task BrokenPcmAndCancellationDoNotBecomeSilence()
    {
        using var input = new MemoryStream([42]);
        using var output = new MemoryStream();
        var detector = new Detector();
        await Assert.ThrowsAsync<InvalidDataException>(() => TranscriptionAudio.CopyAsync(input, output, detector, Ct));
        input.Position = 0;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TranscriptionAudio.CopyAsync(input, output, detector, new CancellationToken(canceled: true)));
        Assert.Equal(0, detector.Calls);
        Assert.Equal(0, output.Length);
    }

    private sealed class Detector : IVoiceActivityDetector
    {
        public bool IsAvailable { get; init; } = true;
        public bool Fail { get; init; }
        public int Calls { get; private set; }
        public float FirstSample { get; private set; }
        public float LastSample { get; private set; }

        public IReadOnlyList<SpeechActivitySegment> DetectSegments(ReadOnlySpan<float> pcm16kMono, float speechThreshold,
            int minSpeechMs, int minSilenceMs, int speechPadMs)
        {
            Calls++;
            if (Fail) throw new InvalidDataException("Model unavailable");
            FirstSample = pcm16kMono[0];
            LastSample = pcm16kMono[^1];
            Assert.Equal(0, minSpeechMs);
            return Calls == 2 ? [new(0, 512, 0, .032, 1)] : [];
        }

        public float EvaluateFrame(ReadOnlySpan<float> pcm16kFrame512) => throw new NotSupportedException();
        public void ResetState() => throw new NotSupportedException();
        public float[] TrimSilence(ReadOnlySpan<float> pcm16kMono, float speechThreshold) => throw new NotSupportedException();
    }
}
