using System.Runtime.CompilerServices;

namespace LearnFast.Infrastructure.Speech;

public sealed partial class TtsService
{
    /// <summary>按播放顺序交付已揭示的段落。音频流借用至下一次迭代或枚举结束，提前退出会终止本次合成。</summary>
    /// <remarks>
    /// 本地只预取下一段，上一段播放与下一段合成可以重叠。在线必须等播放器请求下一段才提交。
    /// 配置改变时结束本次朗读，避免沿用撤回的授权或把已经排队的本地文字改发给在线服务。
    /// </remarks>
    public async IAsyncEnumerable<(int Index, Stream Audio)> NarrateAsync(IReadOnlyList<string> parts,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (parts.Count == 0) yield break;
        var config = _configProvider();
        var local = config.Enabled && string.Equals(config.ProviderType, "local", StringComparison.OrdinalIgnoreCase);
        using var session = local && parts.Count > 1 ? _localBackend?.OpenNarration() : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task<Stream>? next = null;
        try
        {
            for (var index = 0; index < parts.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_configProvider() != config) yield break;
                var pending = next ?? Generate(index);
                next = null;
                await using var audio = await pending.ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (_configProvider() != config) yield break;
                if (local && index + 1 < parts.Count) next = Generate(index + 1);
                yield return (index, audio);
            }
        }
        finally
        {
            if (next is not null)
            {
                // 提前退出时也要观察后台任务、释放未播放的流，然后才可释放进程。
                // 正常消费时错误在对应段落抛出，废弃的预取错误不能覆盖播放失败或用户取消。
                await stop.CancelAsync().ConfigureAwait(false);
                try { await (await next.ConfigureAwait(false)).DisposeAsync().ConfigureAwait(false); }
                catch (Exception) when (stop.IsCancellationRequested) { }
            }
        }

        Task<Stream> Generate(int index) =>
            SynthesizeCoreAsync(config, session, parts[index], string.Empty, config.Speed, stop.Token);
    }
}
