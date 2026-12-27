using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;

namespace LearnFast.App.State;

/// <summary>课程规模档位预估结果（单价未知时显式标记 <see cref="PriceKnown"/> 为 <c>false</c>，绝不显示 0）。</summary>
public sealed record OutlineEstimate(
    string ScaleTier,
    int EstimatedExercises,
    int EstimatedCards,
    int EstimatedMinutes,
    long EstimatedTokens,
    bool PriceKnown,
    decimal? EstimatedCost);

/// <summary>新建课程与课程规模预估计算器（纯逻辑）。</summary>
public static class OutlineEstimateCalculator
{
    public static OutlineEstimate Estimate(
        CookOutlinePayload? outline,
        string scaleTier,
        decimal? inputPricePerMillion = null,
        decimal? outputPricePerMillion = null)
    {
        var topicCount = Math.Max(1, outline?.Topics.Count ?? 2);
        var (exPerTopic, cardPerTopic, minPerTopic, tokPerTopic) = scaleTier.ToLowerInvariant() switch
        {
            "deep" => (10, 12, 35, 18_000L),
            "standard" => (6, 8, 25, 11_000L),
            _ => (3, 4, 15, 6_000L)
        };

        var totalTok = topicCount * tokPerTopic;
        var priceKnown = inputPricePerMillion.HasValue && outputPricePerMillion.HasValue;
        decimal? cost = null;
        if (priceKnown)
        {
            var estInput = totalTok * 0.65m;
            var estOutput = totalTok * 0.35m;
            cost = estInput / 1_000_000m * inputPricePerMillion!.Value
                + estOutput / 1_000_000m * outputPricePerMillion!.Value;
        }

        return new OutlineEstimate(
            scaleTier,
            topicCount * exPerTopic,
            topicCount * cardPerTopic,
            topicCount * minPerTopic,
            totalTok,
            priceKnown,
            cost);
    }
}

/// <summary>
/// 读取检查页状态机：管理识别框置信度筛选、公式 LaTeX 补填、图示图注、页序调整、排除与确认门禁（不变量 3）。
/// </summary>
public sealed class IngestReviewState
{
    public const double LowConfidenceThreshold = 0.80;
    private readonly List<SourceManifestPayload> _sources;

    public IngestReviewState(IEnumerable<SourceManifestPayload> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources.ToList();
        if (_sources.Count > 0)
        {
            SelectedSourceId = _sources[0].SourceId;
            SelectedPageNumber = _sources[0].Pages.FirstOrDefault()?.PageNumber ?? 1;
        }
    }

    public IReadOnlyList<SourceManifestPayload> Sources => _sources;
    public string? SelectedSourceId { get; set; }
    public int SelectedPageNumber { get; set; } = 1;

    public SourceManifestPayload? SelectedSource =>
        _sources.FirstOrDefault(s => string.Equals(s.SourceId, SelectedSourceId, StringComparison.Ordinal));

    public SourcePagePayload? SelectedPage =>
        SelectedSource?.Pages.FirstOrDefault(p => p.PageNumber == SelectedPageNumber);

    public int ConfirmedPageCount => _sources.Sum(s =>
        s.Pages.Count(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed));

    public bool CanEnterPlanning() => ConfirmedPageCount > 0;

    public static bool IsLowConfidenceLine(OcrLinePayload line) => line.Confidence < LowConfidenceThreshold;

    /// <summary>正文替换后，原行框已无法对应编辑结果。重新识别产生的新行框可显式传入。</summary>
    public void ReplaceText(string sourceId, int pageNumber, string text, IReadOnlyList<OcrLinePayload>? lines = null) =>
        UpdatePage(sourceId, pageNumber, page => page with
        {
            Text = text, Lines = lines ?? [],
            Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck
        });

    public void UpdateLineText(string sourceId, int pageNumber, int lineIndex, string newText)
    {
        UpdatePage(sourceId, pageNumber, page =>
        {
            if (lineIndex < 0 || lineIndex >= page.Lines.Count) return page;
            var updated = page.Lines.ToList();
            updated[lineIndex] = updated[lineIndex] with { Text = newText, EditedByUser = true };
            var joined = string.Join('\n', updated.Select(l => l.Text));
            return page with { Lines = updated, Text = joined };
        });
    }

    public void UpdateFormulaLatex(string sourceId, int pageNumber, string regionId, string latex)
    {
        UpdatePage(sourceId, pageNumber, page =>
        {
            var updated = page.FormulaRegions
                .Select(f => f.RegionId == regionId ? f with { Latex = latex } : f)
                .ToList();
            return page with { FormulaRegions = updated };
        });
    }

    public void UpdateFigureCaption(string sourceId, int pageNumber, string regionId, string caption)
    {
        UpdatePage(sourceId, pageNumber, page =>
        {
            var updated = page.FigureRegions
                .Select(f => f.RegionId == regionId ? f with { Caption = caption } : f)
                .ToList();
            return page with { FigureRegions = updated };
        });
    }

    public void ToggleExcludePage(string sourceId, int pageNumber)
    {
        UpdatePage(sourceId, pageNumber, page =>
            page.Status == LearnFastDomainConstants.SourcePageStatuses.Excluded
                ? page with { Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck }
                : page with { Status = LearnFastDomainConstants.SourcePageStatuses.Excluded });
    }

    public void MovePageOrder(string sourceId, int pageNumber, int delta)
    {
        var srcIdx = FindSourceIndex(sourceId);
        if (srcIdx < 0) return;

        var pages = _sources[srcIdx].Pages.ToList();
        var idx = pages.FindIndex(p => p.PageNumber == pageNumber);
        var target = idx + delta;
        if (idx < 0 || target < 0 || target >= pages.Count) return;

        (pages[idx], pages[target]) = (pages[target], pages[idx]);
        _sources[srcIdx] = _sources[srcIdx] with { Pages = pages };
    }

    public void ConfirmPage(string sourceId, int pageNumber)
    {
        var srcIdx = FindSourceIndex(sourceId);
        if (srcIdx < 0) return;

        var src = _sources[srcIdx];
        var pages = src.Pages.Select(p =>
            p.PageNumber == pageNumber
            && p.Status != LearnFastDomainConstants.SourcePageStatuses.Excluded
            && p.Status != LearnFastDomainConstants.SourcePageStatuses.Failed
                ? p with { Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed }
                : p).ToList();

        _sources[srcIdx] = src with
        {
            Pages = pages,
            ConfirmedRawSha256 = pages.Any(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed)
                ? src.RawSha256
                : null
        };
    }

    public void ConfirmAllEligiblePages()
    {
        for (var i = 0; i < _sources.Count; i++)
        {
            var src = _sources[i];
            var pages = src.Pages.Select(p =>
                p.Status is LearnFastDomainConstants.SourcePageStatuses.PendingCheck
                    or LearnFastDomainConstants.SourcePageStatuses.PendingOcr
                    ? p with { Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed }
                    : p).ToList();

            _sources[i] = src with
            {
                Pages = pages,
                ConfirmedRawSha256 = pages.Any(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed)
                    ? src.RawSha256
                    : null
            };
        }
    }

    private void UpdatePage(string sourceId, int pageNumber, Func<SourcePagePayload, SourcePagePayload> updater)
    {
        var srcIdx = FindSourceIndex(sourceId);
        if (srcIdx < 0) return;

        var src = _sources[srcIdx];
        var pages = src.Pages.Select(p => p.PageNumber == pageNumber ? updater(p) : p).ToList();
        _sources[srcIdx] = src with { Pages = pages };
    }

    private int FindSourceIndex(string sourceId) =>
        _sources.FindIndex(s => string.Equals(s.SourceId, sourceId, StringComparison.Ordinal));
}

/// <summary>单主题双泳道监控快照。</summary>
public sealed class TopicLaneSnapshot
{
    public required string TopicId { get; init; }
    public required string Title { get; set; }
    public string LessonStatus { get; set; } = "pending";
    public string ExerciseStatus { get; set; } = "pending";
    public string CardStatus { get; set; } = "pending";
    public string TopicStatus { get; set; } = LearnFastDomainConstants.TopicStatuses.Draft;
    public string LastToolCall { get; set; } = string.Empty;
    public string LastSnippet { get; set; } = string.Empty;
    public string? EndReason { get; set; }
    public bool IsReadyToLearn => TopicStatus == LearnFastDomainConstants.TopicStatuses.Ready;
}

/// <summary>待人工确认或裁决项。</summary>
public sealed record PendingReviewItem(string ItemId, string TopicId, string Kind, string Reason);

/// <summary>
/// 做熟双泳道监控面板状态机：消费实时事件或回放 <c>events.jsonl</c>，保证严格按序号去重有序、不丢帧不乱序。
/// </summary>
public sealed class CookPanelState
{
    private readonly Dictionary<string, TopicLaneSnapshot> _lanes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastAgentSeqByRunKey = new(StringComparer.Ordinal);
    private readonly List<PendingReviewItem> _pendingItems = [];
    private readonly List<long> _appliedGlobalSequences = [];
    private readonly HashSet<long> _seenGlobalSequences = [];

    public string RunId { get; set; } = string.Empty;
    public string CurrentStage { get; set; } = "plan";
    public bool IsRunning { get; set; }
    public bool IsPaused { get; set; }
    public string? PauseReason { get; set; }
    public int MaxWriteConcurrency { get; set; } = 3;
    public long TotalInputTokens { get; set; }
    public long TotalOutputTokens { get; set; }
    public decimal? KnownCostSpent { get; set; }
    public bool HasUnknownPriceUsage { get; set; } = true;
    public IReadOnlyList<long> AppliedGlobalSequences => _appliedGlobalSequences;
    public IReadOnlyCollection<TopicLaneSnapshot> Lanes => _lanes.Values.OrderBy(l => l.TopicId, StringComparer.Ordinal).ToList();
    public IReadOnlyList<PendingReviewItem> PendingItems => _pendingItems;
    public int ReadyTopicCount => _lanes.Values.Count(l => l.IsReadyToLearn);

    public void RegisterOutlineTopics(CookOutlinePayload outline)
    {
        foreach (var t in outline.Topics)
        {
            if (!_lanes.ContainsKey(t.Id))
            {
                _lanes[t.Id] = new TopicLaneSnapshot { TopicId = t.Id, Title = t.Title };
            }
        }
    }

    public bool ApplyStageEvent(CookStageEventPayload evt, long? globalSequence = null)
    {
        if (globalSequence is { } seq && !AcceptGlobalSequence(seq))
        {
            return false;
        }

        RunId = evt.RunId;
        CurrentStage = evt.Stage;
        IsRunning = evt.Status is "started" or "running";
        if (evt.Stage == "completed" && evt.Status == "completed")
        {
            IsRunning = false;
            IsPaused = false;
        }

        return true;
    }

    public bool ApplyProgressEvent(CookProgressEventPayload evt, long? globalSequence = null)
    {
        var seq = globalSequence ?? evt.Sequence;
        if (!AcceptGlobalSequence(seq))
        {
            return false;
        }

        if (!_lanes.TryGetValue(evt.TopicId, out var lane))
        {
            lane = new TopicLaneSnapshot { TopicId = evt.TopicId, Title = evt.TopicId };
            _lanes[evt.TopicId] = lane;
        }

        switch (evt.UnitKind)
        {
            case "lesson":
                lane.LessonStatus = evt.UnitStatus;
                break;
            case "exercises":
                lane.ExerciseStatus = evt.UnitStatus;
                break;
            case "cards":
                lane.CardStatus = evt.UnitStatus;
                break;
        }

        if (!string.IsNullOrWhiteSpace(evt.TopicStatus))
        {
            lane.TopicStatus = evt.TopicStatus;
        }

        if (evt.UnitStatus is "needs_review" or "failed")
        {
            if (_pendingItems.All(p => p.ItemId != evt.UnitId))
            {
                _pendingItems.Add(new PendingReviewItem(evt.UnitId, evt.TopicId, evt.UnitKind, $"单元状态：{evt.UnitStatus}"));
            }
        }

        return true;
    }

    public bool ApplyAgentEvent(CookAgentEventPayload evt, long? globalSequence = null)
    {
        if (globalSequence is { } gSeq && !AcceptGlobalSequence(gSeq))
        {
            return false;
        }

        // 同一 runKey 下只接收严格递增的代理序号，防止重放或竞态倒序覆盖。
        if (_lastAgentSeqByRunKey.TryGetValue(evt.RunKey, out var last) && evt.Sequence <= last)
        {
            return false;
        }

        _lastAgentSeqByRunKey[evt.RunKey] = evt.Sequence;

        var topicId = ExtractTopicIdFromRunKey(evt.RunKey);
        if (topicId is not null)
        {
            if (!_lanes.TryGetValue(topicId, out var lane))
            {
                lane = new TopicLaneSnapshot { TopicId = topicId, Title = topicId };
                _lanes[topicId] = lane;
            }

            if (evt.Kind == "tool_call" && !string.IsNullOrWhiteSpace(evt.ToolName))
            {
                lane.LastToolCall = evt.ToolName;
            }
            else if (evt.Kind == "text" && !string.IsNullOrWhiteSpace(evt.Content))
            {
                lane.LastSnippet = evt.Content.Length > 80 ? evt.Content[..80] : evt.Content;
            }
            else if (evt.Kind == "end")
            {
                lane.EndReason = evt.EndReason ?? evt.Content;
            }
        }

        return true;
    }

    public void ResolvePendingItem(string itemId) =>
        _pendingItems.RemoveAll(p => string.Equals(p.ItemId, itemId, StringComparison.Ordinal));

    /// <summary>按序号排序并回放 <c>events.jsonl</c> 行集合（乱序与重复帧均会被稳定归序去重）。</summary>
    public int ReplayEventsJsonl(IEnumerable<string> jsonLines)
    {
        var entries = new List<CookEventLogEntryPayload>();
        foreach (var line in jsonLines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var entry = JsonSerializer.Deserialize(line, ContractsJsonContext.Default.CookEventLogEntryPayload);
            if (entry is not null)
            {
                entries.Add(entry);
            }
        }

        var applied = 0;
        foreach (var entry in entries.OrderBy(e => e.Sequence))
        {
            if (entry.Channel == LearnFastDomainConstants.EventChannels.CookProgress)
            {
                var p = JsonSerializer.Deserialize(entry.PayloadJson, ContractsJsonContext.Default.CookProgressEventPayload);
                if (p is not null && ApplyProgressEvent(p, entry.Sequence)) applied++;
            }
            else if (entry.Channel.StartsWith("cook:agent:", StringComparison.Ordinal))
            {
                var a = JsonSerializer.Deserialize(entry.PayloadJson, ContractsJsonContext.Default.CookAgentEventPayload);
                if (a is not null && ApplyAgentEvent(a, entry.Sequence)) applied++;
            }
            else if (entry.Channel is LearnFastDomainConstants.EventChannels.CookStarted
                or LearnFastDomainConstants.EventChannels.CookStage
                or LearnFastDomainConstants.EventChannels.CookCompleted
                or LearnFastDomainConstants.EventChannels.CookApprovalRequired)
            {
                var s = JsonSerializer.Deserialize(entry.PayloadJson, ContractsJsonContext.Default.CookStageEventPayload);
                if (s is not null && ApplyStageEvent(s, entry.Sequence)) applied++;
            }
        }

        return applied;
    }

    public bool CanOpenTopicForEarlyStudy(string topicId) =>
        _lanes.TryGetValue(topicId, out var lane) && lane.IsReadyToLearn;

    private bool AcceptGlobalSequence(long seq)
    {
        if (!_seenGlobalSequences.Add(seq))
        {
            return false;
        }

        _appliedGlobalSequences.Add(seq);
        return true;
    }

    private static string? ExtractTopicIdFromRunKey(string runKey)
    {
        if (!runKey.StartsWith("topic:", StringComparison.Ordinal))
        {
            return null;
        }

        var rest = runKey[6..];
        var colon = rest.IndexOf(':');
        return colon > 0 ? rest[..colon] : rest;
    }
}
