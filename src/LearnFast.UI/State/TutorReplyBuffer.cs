using System.Text;

namespace LearnFast.App.State;

/// <summary>一次导师请求的临时文字。生产者只持有这一轮的缓冲，不能把迟到的增量写入后续对话。</summary>
/// <remarks>生成线程只追加。UI 按自己的时钟通知可见气泡，读取时才生成字符串快照，避免每个分片都复制全部文字。</remarks>
public sealed class TutorReplyBuffer
{
    private readonly Lock _gate = new();
    private readonly StringBuilder _text = new();
    private string _snapshot = string.Empty;
    private bool _pending;

    public event Action? Changed;

    public void Append(string delta)
    {
        if (string.IsNullOrEmpty(delta)) return;
        lock (_gate)
        {
            _text.Append(delta);
            _pending = true;
        }
    }

    public string Text
    {
        get
        {
            lock (_gate)
            {
                if (_snapshot.Length != _text.Length) _snapshot = _text.ToString();
                return _snapshot;
            }
        }
    }

    /// <summary>仅由界面线程调用。取出待刷新标记后再通知订阅者，不持锁进入布局或渲染。</summary>
    public void Present()
    {
        lock (_gate)
        {
            if (!_pending) return;
            _pending = false;
        }
        Changed?.Invoke();
    }
}
