using LearnFast.Infrastructure.Enhancers;

namespace LearnFast.App.State;

/// <summary>大纲上的封面选择。请求和候选留在内存，只有显式采用的图片可随审批进入课程包。</summary>
public sealed class CourseCoverDraft(CourseArtwork? original = null)
{
    private CancellationTokenSource? _request;
    public CourseArtwork? Selected { get; private set; } = original;
    public CourseArtwork? Preview { get; private set; }
    public string Description { get; set; } = "";
    public bool Generating => _request is not null;
    public bool Failed { get; private set; }

    public CancellationTokenSource? Begin()
    {
        if (Generating || string.IsNullOrWhiteSpace(Description)) return null;
        Preview = null;
        Failed = false;
        return _request = new();
    }

    /// <summary>请求创建者在回调后释放令牌。离开页面或取消后即使供应商返回成功也丢弃结果。</summary>
    public void Complete(CancellationTokenSource request, CourseArtwork? artwork)
    {
        if (request != _request) return;
        _request = null;
        if (request.IsCancellationRequested) return;
        Preview = artwork;
        Failed = artwork is null;
    }

    public void Cancel()
    {
        var previous = _request;
        _request = null;
        previous?.Cancel();
    }

    public void SelectPreview()
    {
        if (Preview is null) return;
        Selected = Preview;
        Preview = null;
        Description = "";
    }

    public void UseBuiltin()
    {
        Cancel();
        Selected = Preview = null;
        Failed = false;
    }
}
