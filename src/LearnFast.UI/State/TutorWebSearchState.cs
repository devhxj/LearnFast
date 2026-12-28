using LearnFast.Contracts.Tutor;

namespace LearnFast.App.State;

/// <summary>仅当前对话的搜索草稿。检索词不会从题面、资料或聊天记录填充，取消后迟到的响应不能恢复已关闭的面板。</summary>
public sealed class TutorWebSearchState
{
    private CancellationTokenSource? _request;
    public string Query { get; set; } = "";
    public IReadOnlyList<TutorWebSourcePayload> Results { get; private set; } = [];
    public bool Busy => _request is not null;
    public string? FeedbackKey { get; private set; }

    internal CancellationTokenSource Begin()
    {
        Cancel();
        Results = [];
        FeedbackKey = null;
        return _request = new();
    }

    internal void Complete(CancellationTokenSource request, IReadOnlyList<TutorWebSourcePayload> results, string? feedback)
    {
        if (request != _request) return;
        _request = null;
        Results = results;
        FeedbackKey = feedback;
    }

    public void Cancel()
    {
        var request = _request;
        _request = null;
        request?.Cancel();
    }
}
