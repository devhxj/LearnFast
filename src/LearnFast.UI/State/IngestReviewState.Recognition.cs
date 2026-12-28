using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;

namespace LearnFast.App.State;

/// <summary>重新识别和纠错共用同一套预览与批准流程。视觉转写没有可靠行框。</summary>
public enum RecognitionMethod { Local, Vision, Proofread }

/// <summary>单次识别请求的页快照。此对象的身份用于拒绝切页、重试或人工改动后迟到的响应。</summary>
public sealed record RecognitionRequest(string SourceId, SourcePagePayload Page, RecognitionMethod Method,
    CancellationToken Token, SourceAnnotation? Annotation = null);

/// <summary>候选暂存在内存。只有用户采纳才会改动资料，仍须重新确认方可用于生成课程。</summary>
public sealed record RecognitionCandidate(RecognitionRequest Request, string Text, IReadOnlyList<OcrLinePayload>? Lines);

public sealed partial class IngestReviewState
{
    private RecognitionRequest? _recognizing;
    private CancellationTokenSource? _cancel;
    public bool Recognizing => _recognizing is not null;
    public RecognitionCandidate? Candidate { get; private set; }

    public RecognitionRequest? BeginRecognition(RecognitionMethod method, ReviewRegionKey? target = null)
    {
        if (!CanEdit || SelectedSourceId is not { } source || SelectedPage is not { } page ||
            Recognizing || Candidate is not null) return null;
        SourceAnnotation? annotation = null;
        if (target is { } key)
        {
            if (key != SelectedRegion || SourceAnnotation.Resolve(page, key) is not { } selected) return null;
            if (!(method == RecognitionMethod.Proofread && selected.HasContext ||
                  method == RecognitionMethod.Vision && selected.HasImage)) return null;
            annotation = selected;
        }
        else if (string.IsNullOrWhiteSpace(page.ImagePath)) return null;
        _cancel = new();
        return _recognizing = new(source, page, method, _cancel.Token, annotation);
    }

    private bool Matches(RecognitionRequest request) => CanEdit && request.SourceId == SelectedSourceId &&
        ReferenceEquals(request.Page, SelectedPage) && (request.Annotation is null || request.Annotation.Key == SelectedRegion);

    public bool IsRecognizing(RecognitionRequest request) => ReferenceEquals(request, _recognizing) && Matches(request);

    public void DiscardRecognition()
    {
        _recognizing = null;
        Candidate = null;
        // 先撤销身份，取消回调即使同步回到界面也不能把旧请求当成当前请求。
        var stop = _cancel;
        _cancel = null;
        if (stop is not null)
        {
            try { stop.Cancel(); }
            finally { stop.Dispose(); }
        }
    }

    public bool OfferRecognition(RecognitionRequest request, string text, IReadOnlyList<OcrLinePayload>? lines = null)
    {
        if (!IsRecognizing(request)) return false;
        _recognizing = null;
        _cancel?.Dispose();
        _cancel = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (request.Annotation is { } annotation)
        {
            if (lines is not null || text == annotation.Text) return false;
        }
        else if (request.Method == RecognitionMethod.Vision)
        {
            if (text == request.Page.Text) return false;
            lines = null;
        }
        else
        {
            if (lines is not { Count: > 0 } || text != string.Join('\n', lines.Select(l => l.Text))) return false;
            if (request.Method == RecognitionMethod.Proofread &&
                (lines.Count != request.Page.Lines.Count || text == request.Page.Text)) return false;
        }
        Candidate = new(request, text, lines);
        return true;
    }

    public bool AcceptRecognition(RecognitionCandidate candidate)
    {
        if (!ReferenceEquals(candidate, Candidate) || !Matches(candidate.Request)) return false;
        DiscardRecognition();
        var request = candidate.Request;
        if (request.Annotation is { } target)
        {
            // 选区识别复用手工修改语义，撤销本页确认，同时保留正文、识别行及其他标注。
            ChangeEditorText(request.SourceId, request.Page.PageNumber, target.Key, candidate.Text);
            return true;
        }
        ReplaceText(request.SourceId, request.Page.PageNumber, candidate.Text, candidate.Lines);
        if (request.Method == RecognitionMethod.Vision) SelectRegion(ReviewRegionKey.WholePage);
        if (request.Method == RecognitionMethod.Proofread)
        {
            var first = Enumerable.Range(0, request.Page.Lines.Count)
                .FirstOrDefault(i => request.Page.Lines[i].Text != candidate.Lines![i].Text, -1);
            if (first >= 0) SelectRegion(new(ReviewRegionKind.Line, first));
        }
        return true;
    }
}
