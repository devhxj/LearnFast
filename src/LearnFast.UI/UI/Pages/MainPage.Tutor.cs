using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Tutor;

namespace LearnFast.App.UI.Pages;

/// <summary>导师与学习侧栏共享会话。临时旁问关闭后丢弃迟到的回复，只有显式提升才写入主历史。</summary>
public sealed partial class MainPage
{
    private string? _approvalToConfirm;

    /// <summary>将流式文本暂存在当前课程，最终以服务返回的已校验回复替换。</summary>
    public async Task AskTutorAsync(string prompt, bool side = false)
    {
        if (_runtime is null || TutorState is not { IsStreaming: false } state || string.IsNullOrWhiteSpace(prompt)) return;
        var session = state.SideSession;
        state.BeginStreaming();
        _workflowVersion.Value++;
        try
        {
            var request = new TutorTurnRequestPayload
            {
                CourseId = state.CourseId, ConversationId = state.ConversationId, ActiveTopicId = state.ActiveTopicId,
                UserPrompt = prompt, IsSideQuestion = side, SideQuestionExcerpt = side ? state.SideQuestionExcerpt : null,
                ActiveExercisePrompt = state.ExerciseContextPrompt, StudentAttempt = state.ExerciseStudentAttempt
            };
            var result = await _runtime.TutorService.SendTurnAsync(request, onTextDelta: delta => DispatchUi(() =>
            {
                if (!state.IsStreaming || !ReferenceEquals(state, TutorState)) return;
                state.AppendStreamingToken(delta);
                _workflowVersion.Value++;
            }));
            DispatchUi(() =>
            {
                if (side && session != state.SideSession) return;
                if (side) state.ApplySideQuestionResult(prompt, result, DateTimeOffset.UtcNow);
                else state.ApplyTurnResult(prompt, result, DateTimeOffset.UtcNow);
                if (result.ErrorMessage is { } error && ReferenceEquals(state, TutorState)) _statusBanner.Value = error;
            });
        }
        finally
        {
            DispatchUi(() => { state.EndStreaming(); _workflowVersion.Value++; });
        }
    }

    private async Task PromoteQuestionAsync()
    {
        if (_runtime is null || TutorState is not { SideMessages.Count: > 0 } state) return;
        var conversation = await _runtime.TutorService.PromoteSideQuestionAsync(state.CourseId,
            state.SideMessages[0].Text, state.SideQuestionExcerpt ?? "", state.SideMessages.ToArray());
        DispatchUi(() =>
        {
            state.ConversationId = conversation.ConversationId;
            state.Messages.Clear();
            state.Messages.AddRange(conversation.Messages);
            state.CloseAndDiscardSideQuestion();
            _workflowVersion.Value++;
        });
    }

    private async Task RefreshMemoryAsync()
    {
        if (_runtime is null || TutorState is not { } state) return;
        var preview = await _runtime.TutorService.PreviewMemorySelectionAsync(state.CourseId, state.ActiveTopicId, DateTimeOffset.UtcNow);
        DispatchUi(() => { state.MemoryPreview = preview; _workflowVersion.Value++; });
    }

    private async Task RequestClearMemoryAsync()
    {
        if (_runtime is null || TutorState is not { } state) return;
        var approval = await _runtime.TutorService.RequestBulkClearMemoryAsync();
        DispatchUi(() => { state.PendingBulkClearApproval = approval; _workflowVersion.Value++; });
    }

    private void ResolveApproval(string id, bool approve, bool requiresDouble)
    {
        if (_runtime is null || TutorState is not { } state) return;
        if (approve && requiresDouble && _approvalToConfirm != id)
        {
            _approvalToConfirm = id;
            state.ApprovalFeedback[id] = AppStrings.Get("tutor.approve_double");
            _workflowVersion.Value++;
            return;
        }
        _approvalToConfirm = null;
        RunUiAction(async () =>
        {
            var result = await _runtime.TutorService.ResolveApprovalAsync(id, approve, requiresDouble);
            DispatchUi(() =>
            {
                state.UpdateApprovalStatus(id, result.Status, result.Message);
                if (ReferenceEquals(TutorState, state))
                {
                    _statusBanner.Value = result.Message;
                    if (result.Succeeded && approve) RunUiAction(RefreshMemoryAsync);
                }
                _workflowVersion.Value++;
            });
        });
    }
}
