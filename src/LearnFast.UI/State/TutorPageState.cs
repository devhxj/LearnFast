using LearnFast.Contracts.Course;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Grading;

namespace LearnFast.App.State;

/// <summary>导师面板当前子视图模式。</summary>
public enum TutorPanelMode
{
    MainChat,
    SideQuestion,
    MemoryPreview
}

/// <summary>
/// 导师页面强类型状态：管理主对话、临时旁问（内存态，关闭即丢弃，可另存为对话）、记忆预览与审批卡片队列。
/// </summary>
public sealed class TutorPageState
{
    public IGradingEngine Grading { get; init; } = new GradingEngine();
    private readonly Dictionary<(string Session, string Message), ExerciseCardState> _practice = [];
    private readonly Dictionary<string, TutorConversationPayload> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _drafts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TutorApprovalRequestPayload>> _liveApprovals = new(StringComparer.Ordinal);
    public IEnumerable<TutorConversationPayload> Conversations => _sessions.Values.OrderByDescending(c => c.UpdatedAtUtc);
    public string? AnchorExcerpt => _sessions.GetValueOrDefault(ConversationId)?.AnchorExcerpt;
    public string CourseId { get; set; } = string.Empty;
    public string CourseTitle { get; set; } = string.Empty;
    public string ConversationId { get; set { if (field != value) { field = value; EditorRevision++; } } } = $"conv-{Guid.NewGuid():N}";
    public string? ActiveTopicId { get; set; }
    /// <summary>主对话、旁问引文与问题的输入互相隔离。切换面板使此前的异步口述失效。</summary>
    public long EditorRevision { get; private set; }
    public bool EditingExcerpt { get; private set; }
    public TutorPanelMode PanelMode
    {
        get;
        set
        {
            if (field == value) return;
            if (field == TutorPanelMode.SideQuestion) DiscardSideQuestion();
            CloseWebSearch();
            LocalChangeDraft = null;
            field = value;
            ConfirmingApproval = null;
            EditingExcerpt = false;
            FocusedPractice = null;
            EditorRevision++;
        }
    } = TutorPanelMode.MainChat;

    public void FocusInput(bool excerpt)
    {
        if (EditingExcerpt == excerpt && FocusedPractice is null) return;
        FocusedPractice = null;
        EditingExcerpt = excerpt;
        EditorRevision++;
    }

    /// <summary>答题卡按会话与消息隔离。它们只在本次打开课程期间保留，不写入进度或错题本。</summary>
    public ExerciseCardState PracticeFor(TutorMessagePayload message)
    {
        var key = (ConversationId, message.MessageId);
        if (!_practice.TryGetValue(key, out var card))
            _practice[key] = card = new(message.ProposedExercise ?? throw new ArgumentException(nameof(message)), Grading);
        return card;
    }

    public ExerciseCardState? FocusedPractice { get; private set; }

    public void FocusPractice(ExerciseCardState card)
    {
        if (FocusedPractice == card) return;
        FocusedPractice = card;
        EditorRevision++;
    }

    /// <summary>提示只携带当前可见题面、选项与作答，不传答案、解析或评分状态。</summary>
    public void SetHintContext(ExerciseCardState? card)
    {
        CloseWebSearch();
        ExerciseContextId = card?.Exercise.Id;
        ExerciseContextTopicId = card?.Exercise.TopicId;
        ExerciseContextPrompt = card?.Exercise.Prompt;
        if (card?.Exercise.Options is { Count: > 0 } options)
            ExerciseContextPrompt += "\n" + string.Join("\n", options.Select((option, index) => $"{index} · {option}"));
        ExerciseStudentAttempt = card?.InputText;
        EditorRevision++;
    }

    public string? ExerciseContextId { get; private set; }
    public string? ExerciseContextTopicId { get; private set; }

    /// <summary>日期与记忆只在本机生成审批。关闭编辑框即释放，禁止把它带入主对话、会话标题或出题请求。</summary>
    public string? LocalChangeDraft { get; set { if (field != value) { field = value; EditorRevision++; } } }
    public string DraftInput { get; set { if (field != value) { field = value; EditorRevision++; } } } = string.Empty;
    public TutorReplyBuffer? Reply { get; private set; }
    public bool IsStreaming => Reply is not null;
    public string StreamingReplyText => Reply?.Text ?? string.Empty;
    public string? ExerciseContextPrompt { get; set; }
    public string? ExerciseStudentAttempt { get; set; }
    public bool TurnHasUntrustedExternalInput { get; private set; }

    public TutorWebSearchState? WebSearch { get; private set; }
    public TutorWebSourcePayload? Attachment { get; private set; }
    public void OpenWebSearch()
    {
        CloseWebSearch();
        LocalChangeDraft = null;
        FocusInput(false);
        WebSearch = new();
        EditorRevision++;
    }

    public void CloseWebSearch()
    {
        if (WebSearch is null && Attachment is null) return;
        WebSearch?.Cancel();
        WebSearch = null;
        Attachment = null;
        EditorRevision++;
    }

    public void AttachWebSource(TutorWebSourcePayload source)
    {
        if (WebSearch is not { Busy: false } search || !search.Results.Contains(source)) return;
        CloseWebSearch();
        Attachment = source;
    }

    public List<TutorMessagePayload> Messages { get; } = [];
    public List<TutorApprovalRequestPayload> Approvals
    {
        get
        {
            if (!_liveApprovals.TryGetValue(ConversationId, out var approvals))
                _liveApprovals[ConversationId] = approvals = [];
            return approvals;
        }
    }
    public Dictionary<string, string> ApprovalFeedback { get; } = new(StringComparer.Ordinal);

    // 临时旁问独立存放于内存：不带工具、不带记忆、不写主历史，关闭即清空。
    public string? SideQuestionExcerpt { get; set { if (field != value) { field = value; EditorRevision++; } } }
    public string SidePrompt { get; set { if (field != value) { field = value; EditorRevision++; } } } = string.Empty;
    public int SideSession { get; private set; }
    public List<TutorMessagePayload> SideMessages { get; } = [];
    public MemorySelectionPreviewPayload? MemoryPreview { get; set; }
    public TutorApprovalRequestPayload? PendingBulkClearApproval { get; set; }
    public string? ConfirmingApproval { get; set; }

    /// <summary>磁盘消息可以回看，历史审批令牌不恢复。只有本进程收到的待处理卡片可以交互。</summary>
    public void LoadConversations(IEnumerable<TutorConversationPayload> conversations)
    {
        foreach (var conversation in conversations.Where(c => c.CourseId == CourseId))
            _sessions[conversation.ConversationId] = conversation;
        if (Conversations.FirstOrDefault() is { } latest) SelectConversation(latest);
    }

    public void SelectConversation(TutorConversationPayload? conversation)
    {
        if (IsStreaming || (conversation is not null && conversation.CourseId != CourseId)) return;
        LocalChangeDraft = null;
        if (DraftInput.Length > 0)
        {
            _drafts[ConversationId] = DraftInput;
            if (!_sessions.ContainsKey(ConversationId))
                _sessions[ConversationId] = new()
                {
                    CourseId = CourseId, ConversationId = ConversationId, Title = DraftInput,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                };
        }
        else _drafts.Remove(ConversationId);
        PanelMode = TutorPanelMode.MainChat;
        ConfirmingApproval = null;
        FocusInput(false);
        SetHintContext(null);
        Messages.Clear();
        ConversationId = conversation?.ConversationId ?? $"conv-{Guid.NewGuid():N}";
        DraftInput = _drafts.GetValueOrDefault(ConversationId, "");
        if (conversation is not null)
        {
            _sessions[ConversationId] = conversation;
            Messages.AddRange(conversation.Messages);
        }
        TurnHasUntrustedExternalInput = Messages.Any(m => m.HasUntrustedExternalInput);
    }

    public TutorReplyBuffer BeginStreaming()
    {
        EditorRevision++;
        return Reply = new();
    }

    public void EndStreaming() => Reply = null;

    public void AppendStreamingToken(string delta) => Reply?.Append(delta);

    public void ApplyTurnResult(string userText, TutorTurnResultPayload result, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(result);
        EndStreaming();
        TurnHasUntrustedExternalInput = TurnHasUntrustedExternalInput || result.TurnHasUntrustedExternalInput;
        MemoryPreview = result.MemoryPreview;

        Messages.Add(new TutorMessagePayload
        {
            MessageId = $"u-{Guid.NewGuid():N}",
            Role = "user",
            Text = userText,
            CreatedAtUtc = now
        });
        Messages.Add(new TutorMessagePayload
        {
            MessageId = $"a-{Guid.NewGuid():N}",
            Role = "assistant",
            Text = result.ReplyText,
            WebSource = result.WebSource,
            Citations = result.Citations,
            ProposedExercise = result.ProposedExercise,
            PendingApprovals = result.PendingApprovals,
            HasUntrustedExternalInput = result.TurnHasUntrustedExternalInput,
            CreatedAtUtc = now
        });

        foreach (var approval in result.PendingApprovals)
        {
            Approvals.Add(approval);
        }
        _sessions[ConversationId] = new()
        {
            ConversationId = ConversationId, CourseId = CourseId, AnchorExcerpt = AnchorExcerpt,
            Title = _sessions.GetValueOrDefault(ConversationId) is { Messages.Count: > 0 } current ? current.Title : userText,
            Messages = Messages.ToArray(), UpdatedAtUtc = now
        };
    }

    public void ApplySideQuestionResult(string userText, TutorTurnResultPayload result, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(result);
        SideMessages.Add(new TutorMessagePayload
        {
            MessageId = $"su-{Guid.NewGuid():N}",
            Role = "user",
            Text = userText,
            CreatedAtUtc = now
        });
        SideMessages.Add(new TutorMessagePayload
        {
            MessageId = $"sa-{Guid.NewGuid():N}",
            Role = "assistant",
            Text = result.ReplyText,
            HasUntrustedExternalInput = result.TurnHasUntrustedExternalInput,
            CreatedAtUtc = now
        });
    }

    public void CloseAndDiscardSideQuestion()
    {
        if (PanelMode == TutorPanelMode.SideQuestion) PanelMode = TutorPanelMode.MainChat;
        else DiscardSideQuestion();
    }

    private void DiscardSideQuestion()
    {
        SideSession++;
        SidePrompt = string.Empty;
        SideQuestionExcerpt = null;
        SideMessages.Clear();
    }

    public void UpdateApprovalStatus(string approvalId, string status, string message)
    {
        foreach (var approvals in _liveApprovals.Values)
        {
            var i = approvals.FindIndex(a => a.ApprovalId == approvalId);
            if (i >= 0) approvals[i] = approvals[i] with { Status = status };
        }

        if (PendingBulkClearApproval is not null
            && string.Equals(PendingBulkClearApproval.ApprovalId, approvalId, StringComparison.Ordinal))
        {
            PendingBulkClearApproval = PendingBulkClearApproval with { Status = status };
        }

        ApprovalFeedback[approvalId] = message;
    }

    public ExercisePayload? LatestProposedExercise =>
        Messages.LastOrDefault(m => m.ProposedExercise is not null)?.ProposedExercise;
}
