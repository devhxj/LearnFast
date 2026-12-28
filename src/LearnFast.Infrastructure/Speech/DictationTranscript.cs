using System.ComponentModel;
using System.Runtime.CompilerServices;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Speech;

/// <summary>拼接口述分段。试录、输入框和二次识别共用相同的预览与提交语义。</summary>
public sealed class DictationTranscript
{
    /// <summary>仅包含已完成的片段。用户中途取消时不把预览写入输入框。</summary>
    public string Text { get; private set; } = "";

    /// <summary>返回当前整段预览。连续的中间结果会替换尚未确认的片段。</summary>
    public string Update(SpeechTranscriptSegment segment)
    {
        var combined = (Text + " " + segment.Text).Trim();
        if (segment.IsFinal) Text = combined;
        return combined;
    }

    /// <summary>实时显示双语预览，录音完成后只提交一套最终文字。</summary>
    /// <remarks>
    /// 流式识别器会在停顿时结束一段。保留这些片段的原始时间戳，直到整段确认成功。
    /// 确认进程可能在输出第一段后失败，必须等它正常退出再发出最终结果，否则回退时会重复写入。
    /// 指定语言时不能用自动检测结果替代。取消或采集失败时始终放弃本次输入。
    /// </remarks>
    public static async IAsyncEnumerable<SpeechTranscriptSegment> ConfirmAsync(
        IAsyncEnumerable<SpeechTranscriptSegment> streaming,
        Func<CancellationToken, IAsyncEnumerable<SpeechTranscriptSegment>> confirm,
        bool required, Func<CancellationToken, ValueTask<bool>>? prepareAudio = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var preview = new DictationTranscript();
        var fallback = new List<SpeechTranscriptSegment>();
        await foreach (var part in streaming.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (part.IsFinal && !required) fallback.Add(part);
            yield return part with { Text = preview.Update(part), IsFinal = false };
        }

        cancellationToken.ThrowIfCancellationRequested();
        // 采集结束前不能判定整段静音。确认为静音与确认模型未能返回文本含义不同，
        // 前者应丢弃预览，后者在自动语言模式仍可以采用实时识别。
        if (prepareAudio is not null && !await prepareAudio(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield break;
        }
        var confirmed = new List<SpeechTranscriptSegment>();
        try
        {
            await foreach (var part in confirm(cancellationToken).WithCancellation(cancellationToken).ConfigureAwait(false))
                if (part.IsFinal && !string.IsNullOrWhiteSpace(part.Text)) confirmed.Add(part);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            // 取消进程时管道也会断开。先传播取消，不能把它当作可回退的模型故障。
            cancellationToken.ThrowIfCancellationRequested();
            if (required) throw;
            confirmed.Clear();
        }
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var part in confirmed.Count == 0 ? fallback : confirmed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return part;
        }
    }
}
