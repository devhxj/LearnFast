using System.Text.Json;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Validation;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>课程分享与参数拟合共用的 UTF-8 JSONL 读取器。先限制每行字节数，再反序列化。</summary>
internal static class ReviewLogReader
{
    // 正常记录只有两份卡片状态，约 600 字节。保留扩展余量，避免遇到无换行文件时整包进入内存。
    internal const int MaxLineBytes = 64 * 1024;

    public static async Task ReadAsync(Stream stream, Action<ReviewLogEntryPayload>? accept, CancellationToken ct)
    {
        var data = new byte[MaxLineBytes + 1];
        var buffered = 0;
        var first = true;
        while (true)
        {
            var read = await stream.ReadAsync(data.AsMemory(buffered), ct).ConfigureAwait(false);
            var total = buffered + read;
            var start = 0;
            // 已保留的不完整前缀没有换行，只扫描刚读入的部分。
            var scan = buffered;
            while (Array.IndexOf(data, (byte)'\n', scan, total - scan) is var end && end >= 0)
            {
                Parse(data.AsSpan(start, end - start), first, accept);
                first = false;
                start = scan = end + 1;
            }
            buffered = total - start;
            if (buffered > MaxLineBytes) throw new InvalidDataException("单条复习日志超过大小限制。");
            if (read == 0)
            {
                if (buffered != 0) Parse(data.AsSpan(start, buffered), first, accept);
                return;
            }
            if (start != 0 && buffered > 0) data.AsSpan(start, buffered).CopyTo(data);
        }
    }

    private static void Parse(ReadOnlySpan<byte> line, bool first, Action<ReviewLogEntryPayload>? accept)
    {
        if (first && line.StartsWith("\uFEFF"u8)) line = line[3..];
        if (line.Trim("\r \t"u8).IsEmpty) return;
        var entry = JsonSerializer.Deserialize(line, ContractsJsonContext.Default.ReviewLogEntryPayload);
        if (!LearningSnapshot.IsReadable(entry)) throw new InvalidDataException("复习日志结构无效。");
        accept?.Invoke(entry!);
    }
}
