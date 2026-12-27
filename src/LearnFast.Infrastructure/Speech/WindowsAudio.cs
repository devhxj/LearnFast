using System.Runtime.InteropServices;
using System.Text;

namespace LearnFast.Infrastructure.Speech;

/// <summary>Windows 的 16 kHz 单声道 PCM 输入。用户松键后先归还驱动缓冲再将尾段送入识别器。</summary>
public sealed partial class WindowsAudio : Stream, IDictationCapture
{
    private const int Chunk = 3200;
    private readonly List<nint> _queue = [];
    private nint _handle;
    private volatile bool _finishing;
    private bool _stopped;
    private int _offset;

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct Format
    {
        public ushort Tag, Channels;
        public uint Samples, Bytes;
        public ushort Align, Bits, Extra;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public nint Data;
        public uint Length, Recorded;
        public nuint User;
        public uint Flags, Loops;
        public nint Next;
        public nuint Reserved;
    }

    private static readonly uint Size = (uint)Marshal.SizeOf<Header>();
    [LibraryImport("winmm.dll")] private static partial uint waveInOpen(out nint device, uint id, in Format format, nint callback, nint instance, uint flags);
    [LibraryImport("winmm.dll")] private static partial uint waveInPrepareHeader(nint device, nint header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInAddBuffer(nint device, nint header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInStart(nint device);
    [LibraryImport("winmm.dll")] private static partial uint waveInReset(nint device);
    [LibraryImport("winmm.dll")] private static partial uint waveInUnprepareHeader(nint device, nint header, uint size);
    [LibraryImport("winmm.dll")] private static partial uint waveInClose(nint device);
    [LibraryImport("winmm.dll", EntryPoint = "PlaySoundW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int PlaySound(string file, nint module, uint flags);

    /// <summary>以文件长度为界交给系统播放，避免把未经验证的在线响应作为无长度指针传给驱动。</summary>
    public static async Task PlayAsync(Stream wav, CancellationToken ct = default)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.wav");
        try
        {
            await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                await wav.CopyToAsync(output, ct).ConfigureAwait(false);
            if (await Task.Run(() => PlaySound(path, 0, 0x20002), ct).ConfigureAwait(false) == 0)
                throw new IOException("PlaySoundW");
        }
        finally { File.Delete(path); }
    }

    public WindowsAudio()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        var format = new Format { Tag = 1, Channels = 1, Samples = 16000, Bytes = 32000, Align = 2, Bits = 16 };
        Check(waveInOpen(out _handle, uint.MaxValue, in format, 0, 0, 0));
        try
        {
            for (var i = 0; i < 8; i++)
            {
                var ptr = Marshal.AllocHGlobal((int)Size + Chunk);
                _queue.Add(ptr);
                Marshal.StructureToPtr(new Header { Data = ptr + (int)Size, Length = Chunk }, ptr, false);
                Check(waveInPrepareHeader(_handle, ptr, Size));
                Check(waveInAddBuffer(_handle, ptr, Size));
            }
            Check(waveInStart(_handle));
        }
        catch { Dispose(); throw; }
    }

    public Stream Samples => this;
    public void Finish() => _finishing = true;

    private static void Check(uint code)
    {
        if (code != 0) throw new SpeechUnavailableException("microphone_error", $"waveIn ({code})");
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0) return 0;
        while (_queue.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_finishing && !_stopped)
            {
                Check(waveInReset(_handle));
                _stopped = true;
            }
            var ptr = _queue[0];
            var header = Marshal.PtrToStructure<Header>(ptr);
            if ((header.Flags & 1) == 0) // WHDR_DONE，等待驱动交还所有权。
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
                continue;
            }
            if (header.Recorded > Chunk) throw new InvalidDataException();
            var count = Math.Min(buffer.Length, (int)header.Recorded - _offset);
            unsafe { new ReadOnlySpan<byte>((void*)(header.Data + _offset), count).CopyTo(buffer.Span); }
            _offset += count;
            if (_offset == header.Recorded)
            {
                _offset = 0;
                if (_stopped)
                {
                    Check(waveInUnprepareHeader(_handle, ptr, Size));
                    Marshal.FreeHGlobal(ptr);
                    _queue.RemoveAt(0);
                }
                else
                {
                    Check(waveInAddBuffer(_handle, ptr, Size));
                    _queue.RemoveAt(0);
                    _queue.Add(ptr);
                }
            }
            if (count != 0) return count;
        }
        return 0;
    }

    protected override void Dispose(bool disposing)
    {
        if (_handle != 0)
        {
            waveInReset(_handle);
            foreach (var ptr in _queue)
            {
                // 驱动尚未归还缓冲时不可释放，防止驱动写入已释放的内存。
                if (waveInUnprepareHeader(_handle, ptr, Size) == 0) Marshal.FreeHGlobal(ptr);
            }
            _queue.Clear();
            waveInClose(_handle);
            _handle = 0;
        }
        base.Dispose(disposing);
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
