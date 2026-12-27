using LearnFast.Contracts.Course;
using LearnFast.Contracts.Tutor;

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
    public string CourseId { get; set; } = string.Empty;
    public string CourseTitle { get; set; } = string.Empty;
    public string ConversationId { get; set; } = $"conv-{Guid.NewGuid():N}";
    public string? ActiveTopicId { get; set; }
    public TutorPanelMode PanelMode { get; set; } = TutorPanelMode.MainChat;

    public string DraftInput { get; set; } = string.Empty;
    public bool IsStreaming { get; private set; }
    public string StreamingReplyText { get; private set; } = string.Empty;
    public string? ExerciseContextPrompt { get; set; }
    public string? ExerciseStudentAttempt { get; set; }
    public bool TurnHasUntrustedExternalInput { get; private set; }

    public List<TutorMessagePayload> Messages { get; } = [];
    public List<TutorApprovalRequestPayload> Approvals { get; } = [];
    public Dictionary<string, string> ApprovalFeedback { get; } = new(StringComparer.Ordinal);

    // 临时旁问独立存放于内存：不带工具、不带记忆、不写主历史，关闭即清空。
    public string? SideQuestionExcerpt { get; set; }
    public string SidePrompt { get; set; } = string.Empty;
    public int SideSession { get; private set; }
    public List<TutorMessagePayload> SideMessages { get; } = [];
    public MemorySelectionPreviewPayload? MemoryPreview { get; set; }
    public TutorApprovalRequestPayload? PendingBulkClearApproval { get; set; }

    public void BeginStreaming()
    {
        IsStreaming = true;
        StreamingReplyText = string.Empty;
    }

    public void EndStreaming()
    {
        IsStreaming = false;
        StreamingReplyText = string.Empty;
    }

    public void AppendStreamingToken(string delta)
    {
        if (!string.IsNullOrEmpty(delta))
        {
            IsStreaming = true;
            StreamingReplyText += delta;
        }
    }

    public void ApplyTurnResult(string userText, TutorTurnResultPayload result, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(result);
        IsStreaming = false;
        StreamingReplyText = string.Empty;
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
            CreatedAtUtc = now
        });
    }

    public void CloseAndDiscardSideQuestion()
    {
        SideSession++;
        SidePrompt = string.Empty;
        SideQuestionExcerpt = null;
        SideMessages.Clear();
        PanelMode = TutorPanelMode.MainChat;
    }

    public void UpdateApprovalStatus(string approvalId, string status, string message)
    {
        for (var i = 0; i < Approvals.Count; i++)
        {
            if (string.Equals(Approvals[i].ApprovalId, approvalId, StringComparison.Ordinal))
            {
                Approvals[i] = Approvals[i] with { Status = status };
                break;
            }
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
