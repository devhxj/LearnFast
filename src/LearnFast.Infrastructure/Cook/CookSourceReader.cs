using System.Text;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Chunking;
using LearnFast.Core.Cook;

namespace LearnFast.Infrastructure.Cook;

/// <summary>同一次生成共用确认页索引和本地识别队列。每个角色只向自己的草稿会话登记实际读过的引用。</summary>
/// <remarks>页图和索引都可能早于人工校对。传给模型的文字始终以本次运行的确认清单为准。</remarks>
internal sealed class CookSourceReader : IDisposable
{
    private readonly string _courseId;
    private readonly IRetrievalService _retrieval;
    private readonly CapabilityProfile _caps;
    private readonly ISourcePageOcr? _ocr;
    private readonly SemaphoreSlim _ocrGate = new(1, 1);
    private readonly Dictionary<string, SourceManifestPayload> _sources;
    private readonly SourceEvidence[] _pages;
    private readonly Dictionary<(string SourceId, int PageNumber), SourceEvidence> _byNumber;

    public CookSourceReader(string courseId, IReadOnlyList<SourceManifestPayload> sources, CapabilityProfile caps,
        IRetrievalService retrieval, ISourcePageOcr? ocr, CancellationToken ct)
    {
        _courseId = courseId;
        _retrieval = retrieval;
        _caps = caps;
        _sources = sources.ToDictionary(s => s.SourceId, StringComparer.Ordinal);
        _pages = sources.SelectMany(s => SourceEvidence.ConfirmedPages(s, ct)).ToArray();
        _byNumber = _pages.ToDictionary(e => (e.Source.SourceId, e.Page.PageNumber));
        if (caps.SupportsTools && caps.LocalOcrAvailable && _pages.Any(HasImage)) _ocr = ocr;
    }

    public CookReadOnlyToolCallbacks Bind(ICookDraftSession session, IReadOnlyList<string>? preferredRefs = null,
        bool blindReview = false)
    {
        // 盲审不能获得资料，也不应为每道题重复打包整份讲义。
        if (blindReview) return new((_, _) => Empty(), (_, _, _) => Empty());
        var paper = session.ExamPaperIds is { Count: > 0 } ids ? _pages.FirstOrDefault(e => ids.Contains(e.CitationId)) : null;
        return new((query, ct) => SearchAsync(session, paper, query, ct),
            (sourceId, number, ct) => ReadPageAsync(session, sourceId, number, ct),
            _caps.SupportsTools ? string.Empty : Pack(session, preferredRefs),
            _ocr is null ? null : (sourceId, number, box, ct) => VerifyAsync(session, sourceId, number, box, ct));

        static Task<(string, IReadOnlyList<string>)> Empty() =>
            Task.FromResult<(string, IReadOnlyList<string>)>((string.Empty, []));
    }

    private async Task<(string, IReadOnlyList<string>)> SearchAsync(ICookDraftSession session, SourceEvidence? paper,
        string query, CancellationToken ct)
    {
        var hits = await _retrieval.SearchAsync(_courseId, query, topK: 8, candidates: 20, ct).ConfigureAwait(false);
        var entries = new Dictionary<string, CitationPayload>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        void Append(SourceEvidence evidence, string text)
        {
            // 同一页的多个命中共用一个稳定编号，引用摘录取最高排名的片段。
            entries.TryAdd(evidence.CitationId, evidence.Cite(text));
            sb.AppendLine($"[{evidence.CitationId}] {text}");
            if (_ocr is not null && HasImage(evidence))
                sb.AppendLine($"source_id={evidence.Source.SourceId} page_number={evidence.Page.PageNumber}");
        }

        // 规划时优先提供用户所选样卷的卷首结构，其他页面仍须检索或翻页。
        if (paper is not null)
        {
            var header = DocumentChunker.SplitIntoParagraphChunks(paper.Text, DocumentChunker.OnlineMaxChunkChars);
            if (header.Count > 0) Append(paper, header[0]);
        }
        foreach (var hit in hits)
        {
            if (_sources.TryGetValue(hit.SourceId, out var source) &&
                SourceEvidence.Resolve(source, hit.Locator, hit.PageOrSegment, hit.Text, ct) is { } evidence)
                Append(evidence, hit.Text);
        }

        if (entries.Count == 0 && _pages.Length > 0) Append(_pages[0], _pages[0].Text);
        session.RegisterEvidenceCitations(entries);
        return (ReuseKeyCalculator.WrapUntrustedSourceFence("search_results", sb.ToString()), entries.Keys.ToArray());
    }

    private Task<(string, IReadOnlyList<string>)> ReadPageAsync(ICookDraftSession session, string sourceId, int number,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!_byNumber.TryGetValue((sourceId, number), out var evidence))
            return Task.FromResult<(string, IReadOnlyList<string>)>(("（未找到已确认页面）", []));

        var text = evidence.Text;
        session.RegisterEvidenceCitations([new(evidence.CitationId, evidence.Cite(text))]);
        return Task.FromResult<(string, IReadOnlyList<string>)>(($"[{evidence.CitationId}] {text}", [evidence.CitationId]));
    }

    private static bool HasImage(SourceEvidence evidence) => !string.IsNullOrWhiteSpace(evidence.Page.ImagePath);

    private async Task<string?> VerifyAsync(ICookDraftSession session, string sourceId, int number, PageBox? box,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (_ocr is null || !_byNumber.TryGetValue((sourceId, number), out var evidence) || !HasImage(evidence) ||
            session.AllowedEvidenceCitations?.ContainsKey(evidence.CitationId) != true) return null;

        // 并行作者共用一个名额，避免同时启动多份加载模型的读取进程。
        await _ocrGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var lines = await _ocr.ReOcrRegionAsync(_courseId, sourceId, number,
                box is null ? null : [box.X, box.Y, box.Width, box.Height], ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            var text = string.Join('\n', lines.Select(line => line.Text)).Trim();
            // 用户可能在读取检查时删除了隐私信息。整段必须逐字匹配，禁止把原始行、差异或图片交还模型。
            if (text.Length == 0 || !evidence.Text.Contains(text, StringComparison.Ordinal)) return null;
            return $"[{evidence.CitationId}] {text}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // 子进程错误可能包含绝对路径及原始资料。无法核对时沿用已经确认的文字。
            ct.ThrowIfCancellationRequested();
            return null;
        }
        finally { _ocrGate.Release(); }
    }

    private string Pack(ICookDraftSession session, IReadOnlyList<string>? preferredRefs)
    {
        // 无工具模型不能翻页。先放本主题或样卷所引用的页，给指令、修复轮次与输出留空间。
        var packed = new StringBuilder();
        var remaining = Math.Clamp(_caps.ContextWindowTokens / 2, 256, 65536);
        foreach (var evidence in _pages.OrderByDescending(e => session.ExamPaperIds?.Contains(e.CitationId) == true
            || preferredRefs?.Contains(e.CitationId) == true))
        {
            var id = evidence.CitationId;
            remaining -= id.Length + 5;
            if (remaining < 1) break;
            var text = evidence.Text;
            var length = Math.Min(text.Length, Math.Min(remaining, Math.Max(256, _caps.ContextWindowTokens / 2 / _pages.Length)));
            if (length > 0 && char.IsHighSurrogate(text[length - 1])) length--;
            if (length == 0) continue;
            var excerpt = text[..length];
            packed.Append('[').Append(id).Append("] ").AppendLine(excerpt);
            remaining -= length;
            session.RegisterEvidenceCitations([new(id, evidence.Cite(excerpt))]);
        }
        return ReuseKeyCalculator.WrapUntrustedSourceFence("confirmed_pages", packed.ToString());
    }

    public void Dispose() => _ocrGate.Dispose();
}
