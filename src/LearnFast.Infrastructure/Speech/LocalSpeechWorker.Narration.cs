using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using LearnFast.Contracts.App;

namespace LearnFast.Infrastructure.Speech;

public sealed partial class LocalSpeechWorker
{
    /// <summary>只在遇到第一段未缓存文字时启动 Kokoro，朗读结束或被取消时释放。不同朗读不共用管道。</summary>
    public ILocalNarrationSession OpenNarration() => new Narration(() => Locate(ttsDirectory(), Kokoro, dataDirectory));

    private sealed class Narration(Func<string?> locate) : ILocalNarrationSession
    {
        private Process? _process;
        private bool _disposed;

        public async Task<byte[]> SynthesizeWavAsync(string text, string voice, double speed, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            cancellationToken.ThrowIfCancellationRequested();
            var process = _process ??= Start(NarrationProtocol.Command,
                locate() ?? throw new TtsUnavailableException("missing_local_tts_model", "Kokoro"),
                speed.ToString(CultureInfo.InvariantCulture), voice);
            using var registration = cancellationToken.Register(() => Stop(process));
            try
            {
                var request = Convert.ToBase64String(Encoding.UTF8.GetBytes(text));
                await process.StandardInput.WriteLineAsync(request.AsMemory(), cancellationToken).ConfigureAwait(false);
                await process.StandardInput.FlushAsync(cancellationToken).ConfigureAwait(false);
                var output = process.StandardOutput.BaseStream;
                var header = new byte[8];
                await output.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
                var size = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
                if (!header.AsSpan(0, 4).SequenceEqual("RIFF"u8) || size <= Pcm16Mono.HeaderSize - header.Length ||
                    size > NarrationProtocol.MaxSegmentBytes - header.Length) throw new InvalidDataException("Kokoro RIFF");
                var wav = new byte[header.Length + size];
                header.CopyTo(wav, 0);
                await output.ReadExactlyAsync(wav.AsMemory(header.Length), cancellationToken).ConfigureAwait(false);
                using var input = new MemoryStream(wav, writable: false);
                if (WavePcmReader.DurationSeconds(input) is not > 0) throw new InvalidDataException("Kokoro WAVE");
                return wav;
            }
            catch (IOException) when (cancellationToken.IsCancellationRequested)
            {
                // 取消会关闭标准管道。将随之发生的 EOF 恢复为用户取消，不显示合成失败。
                throw new OperationCanceledException(cancellationToken);
            }
        }

        public void Dispose()
        {
            _disposed = true;
            if (_process is not { } process) return;
            _process = null;
            try { Stop(process); }
            finally { process.Dispose(); }
        }
    }
}
