using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Cook;

namespace LearnFast.Infrastructure.Cook;

/// <summary>区分获批的证据、可恢复的草稿与可以对学习者公开的引用。</summary>
/// <remarks>
/// 并发写作期间只合并已验收单元的证据。调度器在一波任务全部结束后串行保存快照、验收主题和发布清单。
/// 旧摘录即使仍在原文中，也只有在相应单元实际复用时才有资格进入本次发布。
/// </remarks>
internal sealed class CookEvidence
{
    private readonly IReadOnlyDictionary<string, CitationPayload> _approved;
    private readonly Dictionary<string, CitationPayload> _previous = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CitationPayload> _draft = new(StringComparer.Ordinal);
    private readonly HashSet<string> _published;

    public CookEvidence(CookOutlinePayload outline, IReadOnlyList<SourceManifestPayload> sources,
        IReadOnlyDictionary<string, CitationPayload>? previous)
    {
        _approved = OutlineApproval.Evidence(outline, sources);
        _published = new(_approved.Keys, StringComparer.Ordinal);
        if (previous is null) return;
        var byId = sources.ToDictionary(s => s.SourceId, StringComparer.Ordinal);
        foreach (var (id, citation) in previous)
        {
            if (citation?.SourceId is not { } sourceId || citation.Locator is null || string.IsNullOrWhiteSpace(citation.Quote)
                || !byId.TryGetValue(sourceId, out var source)) continue;
            var page = SourceEvidence.Resolve(source, citation.Locator, excerpt: citation.Quote);
            // 用宿主重新构造定位，不携带旧清单夹带的其他定位字段。
            if (page?.CitationId == id) _previous[id] = page.Cite(citation.Quote);
        }
    }

    /// <summary>同一单元的所有出处都必须可复核。缺一条就重新生成，不部分复用。</summary>
    public bool TryReuse(IEnumerable<string> references)
    {
        var ids = references.Distinct(StringComparer.Ordinal).ToArray();
        if (ids.Any(id => !_previous.ContainsKey(id))) return false;
        Accept(ids.Select(id => KeyValuePair.Create(id, _previous[id])));
        return true;
    }

    public void Accept(IEnumerable<KeyValuePair<string, CitationPayload>> citations)
    {
        lock (_draft)
        {
            foreach (var (id, citation) in citations)
            {
                // 并行作者可能分别读到同一页的不同片段。优先短摘录，等长时按序选取，消除完成顺序的影响。
                if (!_draft.TryGetValue(id, out var prior) || prior.Quote?.Length > citation.Quote?.Length ||
                    (prior.Quote?.Length == citation.Quote?.Length && string.CompareOrdinal(prior.Quote, citation.Quote) > 0))
                    _draft[id] = citation;
            }
        }
    }

    /// <summary>检查点须保留尚未调度到的可复用单元。清单只暴露获批大纲、已发布主题与本次待验收主题。</summary>
    public Dictionary<string, CitationPayload> Checkpoint() =>
        Select(_previous.Keys.Concat(_draft.Keys).Concat(_approved.Keys), includePrevious: true);

    public Dictionary<string, CitationPayload> ForManifest(TopicFilePayload? candidate = null) =>
        Select(candidate is null ? _published : _published.Concat(CitationReferences.FromTopic(candidate)), includePrevious: false);

    public void Publish(TopicFilePayload topic) => _published.UnionWith(CitationReferences.FromTopic(topic));

    private Dictionary<string, CitationPayload> Select(IEnumerable<string> ids, bool includePrevious)
    {
        var result = new Dictionary<string, CitationPayload>(StringComparer.Ordinal);
        foreach (var id in ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (_draft.TryGetValue(id, out var citation) ||
                (includePrevious && _previous.TryGetValue(id, out citation)) || _approved.TryGetValue(id, out citation))
                result.Add(id, citation);
        }
        return result;
    }
}
