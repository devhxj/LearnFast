namespace LearnFast.App.State;

/// <summary>同一课程里的学习记录、考试草稿和切后台保存共用写入顺序。</summary>
/// <remarks>在界面线程捕获快照并排队，取得次序后再调度到线程池。反过来会让快速作答或撤销倒序落盘。</remarks>
internal sealed class CourseWriteQueue
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task FlushAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
    }

    public async Task RunAsync(Func<Task> write, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { await Task.Run(write, ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    public async Task<T> RunAsync<T>(Func<Task<T>> read)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(read).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }
}
