using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.State;

/// <summary>试录与日常口述共用的限时采集。松键、点击和超时只结束一次录音，识别仍可读完尾部采样。</summary>
/// <remarks>计时器可在后台停止设备，通知由界面调度并按会话身份核对。释放后到达的停止请求无效。</remarks>
internal sealed class TimedDictationCapture : IDictationCapture
{
    private readonly Lock _gate = new();
    private readonly IDictationCapture _device;
    private readonly Timer _timer;
    private readonly Action<TimedDictationCapture> _onStopped;
    private bool _disposed;
    private volatile bool _stopped;

    public TimedDictationCapture(IDictationCapture device, TimeSpan limit, Action<TimedDictationCapture> onStopped)
    {
        _device = device;
        _onStopped = onStopped;
        _timer = new Timer(_ => Finish(), null, limit, Timeout.InfiniteTimeSpan);
    }

    public Stream Samples => _device.Samples;
    public bool Processing => _stopped;

    public void Finish()
    {
        lock (_gate)
        {
            if (_disposed || _stopped) return;
            _stopped = true;
            _device.Finish();
        }
        // 不在锁内回调，UI 线程可能同时正在取消本次输入。
        _onStopped(this);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer.Dispose();
            _device.Dispose();
        }
    }
}
