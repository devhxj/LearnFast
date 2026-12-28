using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Chunking;
using LearnFast.Core.Exercises;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using PageStatus = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;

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
        var scale = CourseScaleProfile.Resolve(scaleTier);
        var topicCount = Math.Max(1, outline?.Topics.Count ?? scale.Topics.Min);
        var totalTok = (long)topicCount * scale.TokensPerTopic;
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
            topicCount * scale.Exercises.Min,
            topicCount * scale.Cards.Min,
            topicCount * scale.MinutesPerTopic,
            totalTok,
            priceKnown,
            cost);
    }
}

/// <summary>读取检查页状态机，管理页面校正、标注、顺序、排除与确认（不变量 3）。</summary>
public sealed partial class IngestReviewState
{
    public const double LowConfidenceThreshold = 0.80;
    private readonly List<SourceManifestPayload> _sources;

    public IngestReviewState(IEnumerable<SourceManifestPayload> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        _sources = sources.Select(SourceEvidence.InvalidateChangedSource).ToList();
        if (_sources.Count > 0)
        {
            SelectedSourceId = _sources[0].SourceId;
            SelectedPageNumber = _sources[0].Pages.FirstOrDefault()?.PageNumber ?? 1;
        }
    }

    public IReadOnlyList<SourceManifestPayload> Sources => _sources;
    public string? SelectedSourceId
    {
        get;
        set { if (field != value) { field = value; ResetEditor(); } }
    }
    public int SelectedPageNumber
    {
        get;
        set { if (field != value) { field = value; ResetEditor(); } }
    } = 1;

    public SourceManifestPayload? SelectedSource =>
        _sources.FirstOrDefault(s => string.Equals(s.SourceId, SelectedSourceId, StringComparison.Ordinal));

    public SourcePagePayload? SelectedPage =>
        SelectedSource?.Pages.FirstOrDefault(p => p.PageNumber == SelectedPageNumber);

    public int ConfirmedPageCount => _sources.Sum(s => s.Pages.Count(SourceEvidence.IsConfirmed));
    public bool HasEligiblePages => _sources.Any(s => !s.OriginalUnavailable && s.Pages.Any(SourceEvidence.CanConfirm));

    public bool CanEnterPlanning() => ConfirmedPageCount > 0 &&
        _sources.Where(s => s.IsExamPaper).All(s => SourceEvidence.ConfirmedPages(s).Any());

    /// <summary>每次规划以一份样卷的考试安排为准。切换样卷不会改变任一页的确认状态。</summary>
    public void ToggleExamPaper(string sourceId)
    {
        var index = FindSourceIndex(sourceId);
        if (index < 0 || _sources[index].SourceKind == LearnFastDomainConstants.SourceKinds.TopicSeed) return;
        var select = !_sources[index].IsExamPaper;
        for (var i = 0; i < _sources.Count; i++)
            if (_sources[i].IsExamPaper != (select && i == index))
                _sources[i] = _sources[i] with { IsExamPaper = select && i == index };
    }

    public static bool IsLowConfidenceLine(OcrLinePayload line) =>
        !line.EditedByUser && line.Confidence < LowConfidenceThreshold;

    /// <summary>正文替换后，原行框已无法对应编辑结果。重新识别产生的新行框可显式传入。</summary>
    public void ReplaceText(string sourceId, int pageNumber, string text, IReadOnlyList<OcrLinePayload>? lines = null)
    {
        EditPage(sourceId, pageNumber, page => lines is null && page.Text == text ? page : page with
        {
            Text = text, Lines = lines ?? []
        });
        if (lines is not null && sourceId == SelectedSourceId && pageNumber == SelectedPageNumber) ResetEditor();
    }

    public void UpdateLineText(string sourceId, int pageNumber, int lineIndex, string newText)
    {
        EditPage(sourceId, pageNumber, page =>
        {
            if (lineIndex < 0 || lineIndex >= page.Lines.Count || page.Lines[lineIndex].Text == newText) return page;
            var updated = page.Lines.ToList();
            updated[lineIndex] = updated[lineIndex] with
            {
                Text = newText, EditedByUser = true, OriginalText = updated[lineIndex].OriginalText ?? updated[lineIndex].Text
            };
            var joined = string.Join('\n', updated.Select(l => l.Text));
            return page with { Lines = updated, Text = joined };
        });
    }

    public void UpdateFormulaLatex(string sourceId, int pageNumber, string regionId, string latex)
    {
        EditPage(sourceId, pageNumber, page =>
        {
            if (!page.FormulaRegions.Any(f => f.RegionId == regionId && f.Latex != latex)) return page;
            var updated = page.FormulaRegions
                .Select(f => f.RegionId == regionId ? f with { Latex = latex } : f)
                .ToList();
            return page with { FormulaRegions = updated };
        });
    }

    public void UpdateFigureCaption(string sourceId, int pageNumber, string regionId, string caption)
    {
        EditPage(sourceId, pageNumber, page =>
        {
            if (!page.FigureRegions.Any(f => f.RegionId == regionId && f.Caption != caption)) return page;
            var updated = page.FigureRegions
                .Select(f => f.RegionId == regionId ? f with { Caption = caption } : f)
                .ToList();
            return page with { FigureRegions = updated };
        });
    }

    public void ToggleExcludePage(string sourceId, int pageNumber)
    {
        UpdatePage(sourceId, pageNumber, page => page.Status == PageStatus.Excluded
            ? page with
            {
                Status = page.StatusBeforeExclusion is PageStatus.Failed or PageStatus.PendingOcr
                    ? page.StatusBeforeExclusion : PageStatus.PendingCheck,
                StatusBeforeExclusion = null
            }
            : page with { Status = PageStatus.Excluded, StatusBeforeExclusion = page.Status });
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
        if (_sources.Any(s => s.SourceId == sourceId && !s.OriginalUnavailable))
            UpdatePage(sourceId, pageNumber, ConfirmEligible);
    }

    /// <summary>确认提交时发现原件变化。保留当前输入，用户可以恢复原件或明确选择只保留校对内容。</summary>
    public void MarkOriginalUnavailable(string sourceId, bool focus = true)
    {
        var index = FindSourceIndex(sourceId);
        if (index < 0) return;
        _sources[index] = SourceEvidence.RequireReview(_sources[index] with { OriginalUnavailable = true });
        // 定时保存的结果可能在用户开始编辑另一页后才回来，不能从当前编辑器抢走焦点。
        if (!focus) return;
        SelectedSourceId = sourceId;
        SelectedPageNumber = _sources[index].Pages.FirstOrDefault()?.PageNumber ?? 1;
        ResetEditor();
    }

    public void DetachUnavailableOriginal(string sourceId)
    {
        var index = FindSourceIndex(sourceId);
        if (index < 0 || !_sources[index].OriginalUnavailable) return;
        _sources[index] = _sources[index] with { OriginalUnavailable = false, Original = null, CompanionSubtitle = null };
        ResetEditor();
    }

    public void ConfirmAllEligiblePages()
    {
        for (var i = 0; i < _sources.Count; i++)
            if (!_sources[i].OriginalUnavailable && _sources[i].Pages.Any(SourceEvidence.CanConfirm))
                SetPages(i, _sources[i].Pages.Select(ConfirmEligible).ToArray());
    }

    private static SourcePagePayload ConfirmEligible(SourcePagePayload page) =>
        SourceEvidence.CanConfirm(page) ? page with { Status = PageStatus.Confirmed } : page;

    /// <summary>根据原图两角的归一化坐标创建空标注。填入内容才会成为可确认的正文。</summary>
    public string? AddRegion(string sourceId, int pageNumber, ReviewRegionKind kind, double[] box)
    {
        if (kind is not (ReviewRegionKind.Formula or ReviewRegionKind.Figure) || PageBox.From(box) is null)
            return null;

        string? id = null;
        EditPage(sourceId, pageNumber, page =>
        {
            if (string.IsNullOrEmpty(page.ImagePath)) return page;
            id = $"r-{Guid.NewGuid():N}";
            return kind == ReviewRegionKind.Formula
                ? page with { FormulaRegions = [.. page.FormulaRegions, new(id, [.. box])] }
                : page with { FigureRegions = [.. page.FigureRegions, new(id, [.. box])] };
        });
        return id;
    }

    public void RemoveRegion(string sourceId, int pageNumber, ReviewRegionKind kind, string regionId) =>
        EditPage(sourceId, pageNumber, page => kind switch
        {
            ReviewRegionKind.Formula when page.FormulaRegions.Any(f => f.RegionId == regionId) =>
                page with { FormulaRegions = page.FormulaRegions.Where(f => f.RegionId != regionId).ToArray() },
            ReviewRegionKind.Figure when page.FigureRegions.Any(f => f.RegionId == regionId) =>
                page with { FigureRegions = page.FigureRegions.Where(f => f.RegionId != regionId).ToArray() },
            _ => page
        });

    // 确认只适用于当时展示的内容。任何实际修改都先撤销本页确认，失败诊断和排除页不能通过编辑绕过确认而用于生成课程。
    private void EditPage(string sourceId, int pageNumber, Func<SourcePagePayload, SourcePagePayload> edit) =>
        UpdatePage(sourceId, pageNumber, page =>
        {
            if (page.Status is not (PageStatus.PendingCheck or PageStatus.PendingOcr or PageStatus.Confirmed)) return page;
            var changed = edit(page);
            return ReferenceEquals(changed, page) ? page : changed with { Status = PageStatus.PendingCheck };
        });

    private void UpdatePage(string sourceId, int pageNumber, Func<SourcePagePayload, SourcePagePayload> updater)
    {
        var srcIdx = FindSourceIndex(sourceId);
        if (srcIdx < 0) return;
        var pages = _sources[srcIdx].Pages.ToArray();
        var index = Array.FindIndex(pages, page => page.PageNumber == pageNumber);
        if (index < 0) return;
        var updated = updater(pages[index]);
        if (ReferenceEquals(updated, pages[index])) return;
        pages[index] = updated;
        SetPages(srcIdx, pages);
    }

    private void SetPages(int index, IReadOnlyList<SourcePagePayload> pages)
    {
        var source = _sources[index];
        var before = source.SourceId == SelectedSourceId ? SelectedPage : null;
        _sources[index] = source with
        {
            Pages = pages,
            ConfirmedRawSha256 = pages.Any(SourceEvidence.IsConfirmed) ? source.RawSha256 : null
        };
        if (before is not null && !ReferenceEquals(before, SelectedPage))
        {
            DiscardRecognition();
            // 重新识别后同一个行号可能对应另一处文字。普通逐行编辑仍需保留焦点。
            if (SelectedPage is not { } after ||
                after.Status == PageStatus.Excluded || !Exists(after, SelectedRegion))
                ResetEditor();
            else EditorRevision++;
        }
    }

    private int FindSourceIndex(string sourceId) =>
        _sources.FindIndex(s => string.Equals(s.SourceId, sourceId, StringComparison.Ordinal));
}

/// <summary>单主题写作和独立审核的进度。只有宿主确认装配完成后才允许提前学习。</summary>
public sealed class TopicLaneSnapshot
{
    public required string TopicId { get; init; }
    public required string Title { get; set; }
    public string LessonStatus { get; set; } = "pending";
    public string ExerciseStatus { get; set; } = "pending";
    public string CardStatus { get; set; } = "pending";
    internal Dictionary<string, string> Reviews { get; } = new(StringComparer.Ordinal);
    public string ReviewStatus => Reviews.ContainsValue("failed") ? "failed"
        : Reviews.ContainsValue("needs_review") ? "needs_review"
        : IsReadyToLearn ? "completed" : Reviews.ContainsValue("running") ? "running" : "pending";
    public string TopicStatus { get; set; } = LearnFastDomainConstants.TopicStatuses.Draft;
    public string LastToolCall { get; set; } = string.Empty;
    public string LastSnippet { get; set; } = string.Empty;
    public bool IsReadyToLearn => TopicStatus == LearnFastDomainConstants.TopicStatuses.Ready;
}

/// <summary>待人工确认或裁决项。</summary>
public sealed record PendingReviewItem(string ItemId, string TopicId, string Kind, string Reason, string? ExerciseId = null);

/// <summary>
/// 课程生成双泳道进度面板状态机：消费实时事件或回放 <c>events.jsonl</c>，保证严格按序号去重有序、不丢帧不乱序。
/// </summary>
public sealed class CookPanelState
{
    private readonly Dictionary<string, TopicLaneSnapshot> _lanes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastAgentSeqByRunKey = new(StringComparer.Ordinal);
    private readonly List<PendingReviewItem> _pendingItems = [];
    private readonly List<long> _appliedGlobalSequences = [];
    private readonly HashSet<long> _seenGlobalSequences = [];

    public string RunId { get; set; } = string.Empty;
    public string CurrentStage { get; private set; } = Stages.Plan;
    public string? EndReason { get; private set; }
    public bool IsRunning { get; private set; }
    public bool IsStopping { get; private set; }
    public bool IsTerminal => EndReasons.IsTerminal(EndReason);
    public bool IsPaused => !IsTerminal && EndReason is not null;
    public bool CanResume => IsPaused && EndReason != EndReasons.AwaitingOutlineApproval;
    public string? PauseReason { get; private set; }
    internal Action? PauseRequested { get; set; }
    public int MaxWriteConcurrency { get; set; } = 3;
    public long TotalInputTokens { get; set; }
    public long TotalOutputTokens { get; set; }
    public decimal? KnownCostSpent { get; set; }
    public BudgetTotals Budget { get; private set; }
    public IReadOnlyList<long> AppliedGlobalSequences => _appliedGlobalSequences;
    public IReadOnlyCollection<TopicLaneSnapshot> Lanes => _lanes.Values.OrderBy(l => l.TopicId, StringComparer.Ordinal).ToList();
    public IReadOnlyList<PendingReviewItem> PendingItems => _pendingItems;
    public int ReadyTopicCount => _lanes.Values.Count(l => l.IsReadyToLearn);

    public void ShowUsage(BudgetTotals totals)
    {
        Budget = totals;
        TotalInputTokens = totals.InputTokens;
        TotalOutputTokens = totals.OutputTokens;
        KnownCostSpent = totals.Cost;
    }

    /// <summary>从最后一次提交的波次恢复。事件可能比检查点多出半波，不能据此显示可学或重放模型输出。</summary>
    internal void Restore(CookRunRecordPayload run, IReadOnlySet<string> published, BudgetTotals totals)
    {
        RunId = run.RunId;
        Begin(run.Stage ?? Stages.Plan);
        ShowUsage(totals);
        if (run.ApprovedOutline is { } outline) RegisterOutlineTopics(outline);
        foreach (var lane in _lanes.Values)
        {
            string Status(string kind) => run.UnitStatuses.GetValueOrDefault(CookUnitId.ForTopic(lane.TopicId, kind)) switch
            {
                "completed" => "completed", "failed" => "failed", _ => "pending"
            };
            lane.LessonStatus = Status("lesson");
            lane.ExerciseStatus = Status("exercises");
            lane.CardStatus = Status("cards");
            if (published.Contains(lane.TopicId) && run.ReadyTopicIds?.Contains(lane.TopicId) != false)
                lane.TopicStatus = LearnFastDomainConstants.TopicStatuses.Ready;
        }
        foreach (var issue in run.UnitIssues)
        {
            if (!_lanes.TryGetValue(issue.TopicId, out var lane) || lane.IsReadyToLearn) continue;
            if (issue.Kind is "review" or "verdict") lane.Reviews[issue.UnitId] = "failed";
            _pendingItems.Add(new(issue.UnitId, issue.TopicId, issue.Kind, issue.Reason, issue.ExerciseId));
        }
        // 异常关机的 running 记录也只提供恢复入口，绝不自动调用模型。
        Finish(run.EndReason == EndReasons.Running ? EndReasons.Paused : run.EndReason, run.PauseReason);
    }

    /// <summary>开始一次尝试。每次恢复后角色序号重新从头计数，运行文件的全局序号继续递增。</summary>
    public void Begin(string stage)
    {
        _lastAgentSeqByRunKey.Clear();
        _pendingItems.Clear();
        // 新一轮只认本轮复用/装配事件，避免重做某一主题时仍能打开上一轮的旧内容。
        foreach (var lane in _lanes.Values)
        {
            lane.LessonStatus = lane.ExerciseStatus = lane.CardStatus = "pending";
            lane.Reviews.Clear();
            lane.TopicStatus = LearnFastDomainConstants.TopicStatuses.Draft;
            lane.LastSnippet = lane.LastToolCall = string.Empty;
        }
        CurrentStage = stage;
        EndReason = PauseReason = null;
        IsRunning = true;
        IsStopping = false;
    }

    /// <summary>取消令牌发出后须等并行单元退出和检查点提交，期间暂不接受新命令。</summary>
    internal void MarkStopping() => IsStopping = IsRunning;

    /// <summary>结束原因决定后续允许的操作。主题全部就绪时仍可能正在写入 Git 快照。</summary>
    public void Finish(string reason, string? detail = null)
    {
        IsRunning = IsStopping = false;
        EndReason = reason;
        PauseReason = IsPaused ? detail ?? PauseReason : null;
        if (reason == EndReasons.Completed) CurrentStage = Stages.Completed;
        foreach (var lane in _lanes.Values)
        {
            if (lane.LessonStatus == "running") lane.LessonStatus = "pending";
            if (lane.ExerciseStatus == "running") lane.ExerciseStatus = "pending";
            if (lane.CardStatus == "running") lane.CardStatus = "pending";
            foreach (var key in lane.Reviews.Where(p => p.Value == "running").Select(p => p.Key).ToArray())
                lane.Reviews.Remove(key);
        }
    }

    internal void PauseForBackground(string reason)
    {
        if (!IsRunning || IsStopping) return;
        PauseReason = reason;
        if (PauseRequested is { } pause) pause();
        else Finish(EndReasons.Paused, reason);
    }

    public void RegisterOutlineTopics(CookOutlinePayload outline)
    {
        var topicIds = outline.Topics.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in _lanes.Keys.Where(id => !topicIds.Contains(id)).ToArray()) _lanes.Remove(id);
        _pendingItems.RemoveAll(item => !topicIds.Contains(item.TopicId));
        foreach (var t in outline.Topics)
        {
            if (_lanes.TryGetValue(t.Id, out var existing)) existing.Title = t.Title;
            else _lanes[t.Id] = new TopicLaneSnapshot { TopicId = t.Id, Title = t.Title };
        }
    }

    public bool ApplyStageEvent(CookStageEventPayload evt, long? globalSequence = null)
    {
        if (globalSequence is { } seq && !AcceptGlobalSequence(seq))
        {
            return false;
        }

        RunId = evt.RunId;
        switch (evt.Status)
        {
            // v0.1.0 的启动事件名为 init，回放时也应点亮规划阶段。
            case "started" or "resumed":
                if (!IsRunning) Begin(evt.Stage == "init" ? Stages.Plan : evt.Stage);
                break;
            case "running": CurrentStage = evt.Stage; break;
            case "pending" when evt.Stage == "outline_approval": Finish(EndReasons.AwaitingOutlineApproval); break;
            case EndReasons.Completed when evt.Stage == Stages.Completed: Finish(EndReasons.Completed); break;
            case EndReasons.Paused or EndReasons.Cancelled or EndReasons.Failed or EndReasons.RateLimited
                or EndReasons.MaxIterations or EndReasons.Timeout:
                Finish(evt.Status);
                break;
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
            case "review" or "verdict":
                lane.Reviews[evt.UnitId] = evt.UnitStatus;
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
                _pendingItems.Add(new(evt.UnitId, evt.TopicId, evt.UnitKind, evt.Reason ?? evt.UnitStatus, evt.ExerciseId));
            }
        }
        else if (evt.UnitStatus == "completed") _pendingItems.RemoveAll(p => p.ItemId == evt.UnitId);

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

        var topicId = CookUnitId.TopicOf(evt.RunKey);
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
            // 单个角色结束不代表主题已装配。主题状态只取自宿主发出的进度事件。
        }

        return true;
    }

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
            else if (LearnFastDomainConstants.EventChannels.CookStageChannels.Contains(entry.Channel))
            {
                var s = JsonSerializer.Deserialize(entry.PayloadJson, ContractsJsonContext.Default.CookStageEventPayload);
                if (s is not null && ApplyStageEvent(s, entry.Sequence)) applied++;
            }
        }

        return applied;
    }

    public bool CanOpenTopicForEarlyStudy(string topicId) =>
        _lanes.TryGetValue(topicId, out var lane) && lane.IsReadyToLearn;

    /// <summary>审核项由当前题库派生。改课、放弃或撤销后重新读取，不能仅在界面移除提醒。</summary>
    internal void SyncDisputes(IEnumerable<TopicFilePayload> topics)
    {
        foreach (var topic in topics)
        {
            if (!_lanes.TryGetValue(topic.TopicId, out var lane) || !lane.IsReadyToLearn) continue;
            _pendingItems.RemoveAll(i => i.TopicId == topic.TopicId && i.Reason == "needs_review");
            foreach (var key in lane.Reviews.Where(p => p.Value == "needs_review").Select(p => p.Key).ToArray())
                lane.Reviews.Remove(key);
            foreach (var exercise in topic.Exercises.Where(e => !ExerciseEligibility.CanPractice(e)))
            {
                var key = $"verdict:{exercise.Id}";
                lane.Reviews[key] = "needs_review";
                _pendingItems.Add(new(key, exercise.TopicId, "verdict", "needs_review", exercise.Id));
            }
        }
    }

    private bool AcceptGlobalSequence(long seq)
    {
        if (!_seenGlobalSequences.Add(seq))
        {
            return false;
        }

        _appliedGlobalSequences.Add(seq);
        return true;
    }

}
