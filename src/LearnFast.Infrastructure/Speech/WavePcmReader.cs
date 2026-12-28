using System.Buffers.Binary;
using System.Text;

namespace LearnFast.Infrastructure.Speech;

/// <summary>将未压缩的 16 位单声道、立体声 WAV 转为识别管道的 16 kHz PCM。只读 data 区，忽略附加标签。</summary>
public static class WavePcmReader
{
    public static Stream Open(Stream source)
    {
        var (frames, rate, channels) = ReadFormat(source);
        return new SampleStream(source, frames, rate, channels);
    }

    /// <summary>读取旁白时长后恢复流位置。非 PCM16 的供应商音频继续交给平台播放器，动画采用字符时长。</summary>
    public static double? DurationSeconds(Stream source)
    {
        if (!source.CanSeek || !source.CanRead) return null;
        var position = source.Position;
        try
        {
            source.Position = 0;
            var (frames, rate, _) = ReadFormat(source);
            return frames / (double)rate;
        }
        catch (Exception error) when (error is InvalidDataException or EndOfStreamException) { return null; }
        finally { source.Position = position; }
    }

    private static (long Frames, int Rate, int Channels) ReadFormat(Stream source)
    {
        using var reader = new BinaryReader(source, Encoding.ASCII, leaveOpen: true);
        if (reader.ReadUInt32() != 0x46464952) throw new InvalidDataException("RIFF");
        var end = reader.ReadUInt32() + 8L;
        if (reader.ReadUInt32() != 0x45564157 || end > source.Length) throw new InvalidDataException("WAVE");
        int channels = 0, rate = 0;
        while (source.Position <= end - 8)
        {
            var id = reader.ReadUInt32();
            var size = reader.ReadUInt32();
            var next = source.Position + size;
            if (next > end) throw new InvalidDataException("WAVE");
            if (id == 0x20746d66)
            {
                if (size < 16 || reader.ReadUInt16() != 1) throw new InvalidDataException("PCM16");
                channels = reader.ReadUInt16();
                rate = reader.ReadInt32();
                reader.ReadUInt32();
                if (channels is not (1 or 2) || rate is < 8000 or > 192000 || reader.ReadUInt16() != channels * 2 || reader.ReadUInt16() != 16)
                    throw new InvalidDataException("PCM16");
            }
            if (id == 0x61746164 && channels > 0 && size > 0 && size % (channels * 2) == 0)
                return (size / (2L * channels), rate, channels);
            source.Position = next + (size & 1);
        }
        throw new InvalidDataException("WAVE data");
    }

    // 累计整数相位避免长录音的时间戳漂移。输入流生命周期由调用方负责。
    private sealed class SampleStream(Stream source, long frames, int rate, int channels) : Stream
    {
        private readonly BinaryReader _reader = new(source, Encoding.ASCII, leaveOpen: true);
        private long _frame = -1;
        private long _phase;
        private short _value;
        private int _high = -1;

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
                var target = _phase / 16000;
                if (target >= frames) break;
                while (_frame < target)
                {
                    var sample = _reader.ReadInt16();
                    _value = channels == 2 ? (short)((sample + _reader.ReadInt16()) / 2) : sample;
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
