using System.Text;

namespace LearnFast.Infrastructure.Speech;

/// <summary>将单声道或立体声 WAV（PCM16、IEEE Float32）转换为识别管道的 16 kHz 单声道 PCM16。</summary>
public static class WavePcmReader
{
    // RIFF fmt 块中的编码标签。位数只能用来校验对应的采样格式，不能单凭 32 位推断浮点编码。
    private enum WaveEncoding : ushort { Pcm = 1, IeeeFloat = 3 }

    /// <summary>读取文件头，返回只消费 data 区的流。源流由调用方关闭，非法浮点样本在读取时报告。</summary>
    public static Stream Open(Stream source)
    {
        var (frames, rate, channels, encoding) = ReadFormat(source);
        return new SampleStream(source, frames, rate, channels, encoding);
    }

    /// <summary>读取旁白时长后恢复流位置。无法解析的供应商音频交给平台播放器，动画采用字符时长。</summary>
    public static double? DurationSeconds(Stream source)
    {
        if (!source.CanSeek || !source.CanRead) return null;
        var position = source.Position;
        try
        {
            source.Position = 0;
            var (frames, rate, _, _) = ReadFormat(source);
            return frames / (double)rate;
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { return null; }
        finally { source.Position = position; }
    }

    private static (long Frames, int Rate, int Channels, WaveEncoding Encoding) ReadFormat(Stream source)
    {
        using var reader = new BinaryReader(source, Encoding.ASCII, leaveOpen: true);
        if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("RIFF");
        var end = reader.ReadUInt32() + 8L;
        if (reader.ReadUInt32() != 0x45564157 || end > source.Length) throw new InvalidDataException("WAVE");
        int channels = 0, rate = 0, frameBytes = 0;
        WaveEncoding encoding = default;
        while (source.Position <= end - 8)
        {
            var id = reader.ReadUInt32();
            var size = reader.ReadUInt32();
            var next = source.Position + size;
            if (next > end) throw new InvalidDataException("WAVE");
            if (id == 0x20746d66)
            {
                if (size < 16) throw new InvalidDataException("WAVE fmt");
                encoding = (WaveEncoding)reader.ReadUInt16();
                var sampleBytes = encoding switch
                {
                    WaveEncoding.Pcm => sizeof(short),
                    WaveEncoding.IeeeFloat => sizeof(float),
                    _ => throw new InvalidDataException("WAVE encoding")
                };
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                reader.ReadUInt32();
                frameBytes = channels * sampleBytes;
                if (channels is not (1 or 2) || rate is < 8000 or > 192000 ||
                    reader.ReadUInt16() != frameBytes || reader.ReadUInt16() != sampleBytes * 8)
                    throw new InvalidDataException("WAVE fmt");
            }
            if (id == 0x61746164 && frameBytes > 0 && size > 0 && size % frameBytes == 0)
                return (size / frameBytes, rate, channels, encoding);
            source.Position = next + (size & 1);
        }
        throw new InvalidDataException("WAVE data");
    }

    // 累计整数相位避免长录音的时间戳漂移。输入流生命周期由调用方负责。
    private sealed class SampleStream(Stream source, long frames, int rate, int channels, WaveEncoding encoding) : Stream
    {
        private readonly BinaryReader _reader = new(source, Encoding.ASCII, leaveOpen: true);
        private long _frame = -1;
        private long _phase;
        private short _value;
        private int _high = -1;

        private short ReadMono()
        {
            if (encoding == WaveEncoding.Pcm)
            {
                var sample = _reader.ReadInt16();
                return channels == 2 ? (short)((sample + _reader.ReadInt16()) / 2) : sample;
            }

            // 浮点录音允许短时超出满幅，先混音再限幅，避免左右声道抵消时丢失信息。
            // double 累加允许两个有限 float 相加。非有限值不能进入后续语音推理。
            double mono = _reader.ReadSingle();
            if (channels == 2) mono = (mono + _reader.ReadSingle()) * 0.5;
            if (!double.IsFinite(mono)) throw new InvalidDataException("WAVE sample");
            return (short)Math.Clamp(Math.Round(mono * 32768), short.MinValue, short.MaxValue);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var dest = buffer.AsSpan(offset, count);
            var used = 0;
            while (used < dest.Length)
            {
                if (_high >= 0)
                {
                    dest[used++] = (byte)_high;
                    _high = -1;
                    continue;
                }
                var target = _phase / Pcm16Mono.SampleRate;
                if (target >= frames) break;
                while (_frame < target)
                {
                    _value = ReadMono();
                    _frame++;
                }
                _phase += rate;
                dest[used++] = (byte)_value;
                _high = (ushort)_value >> 8;
            }
            return used;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
