using System.Text;
using System.Text.Json;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>在子进程管道与进程内读取器的 JSON-Lines 边界，按相同规则消费当前作业的响应。</summary>
/// <remarks>每次 WriteLine 是一个完整响应。进程内回调由执行解析的后台线程调用，不能在回调中等待界面线程。</remarks>
internal sealed class IngestJobOutput(string jobId, CancellationTokenSource deadline, TimeSpan timeout,
    Action<IngestWorkerResponse>? onProgress) : TextWriter
{
    private readonly List<IngestWorkerResponse> _responses = [];
    private IngestWorkerResponse? _progress;
    private bool _finished;

    public override Encoding Encoding => Encoding.UTF8;
    public IReadOnlyList<IngestWorkerResponse> Responses => _responses;
    public bool HasResult => _finished && _responses[^1].Kind == "result";
    internal Exception? ProgressFailure { get; private set; }

    public override void WriteLine(string? value)
    {
        deadline.Token.ThrowIfCancellationRequested();
        if (_finished || string.IsNullOrWhiteSpace(value)) return;
        var frame = JsonSerializer.Deserialize(value, IngestIpcJsonContext.Default.IngestWorkerResponse);
        if (frame is null || frame.JobId != jobId) return;

        if (frame.Kind == "progress")
        {
            // 扫描件可能每页耗时数秒。仅当实际推进到下一页时续期，重复帧无法延长停滞任务。
            if (!frame.AdvancesPage(jobId, _progress)) return;
            _progress = frame;
            deadline.CancelAfter(timeout);
            _responses.Add(frame);
            try
            {
                onProgress?.Invoke(frame);
            }
            catch (Exception ex)
            {
                // 进程内执行时调用方与解析器在同一调用栈上。标记原异常让宿主过滤器放行，
                // 否则异常消息会被误写入资料错误响应，调用方也无法处理自身的错误。
                ProgressFailure = ex;
                throw;
            }
            // 调用方可以从进度回调取消。进程内模式也必须在下一页解析前停止。
            deadline.Token.ThrowIfCancellationRequested();
        }
        else if (frame.Kind is "result" or "error")
        {
            _responses.Add(frame);
            _finished = true;
        }
    }
}
