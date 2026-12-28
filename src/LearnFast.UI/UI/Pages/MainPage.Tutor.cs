using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Tutor;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.TutorApprovalKinds;

namespace LearnFast.App.UI.Pages;

/// <summary>导师与学习侧栏共享会话。临时旁问关闭后丢弃迟到的回复，只有显式提升才写入主历史。</summary>
public sealed partial class MainPage
{
    private async Task SearchWebAsync()
    {
        if (_runtime is not { } runtime || TutorState is not { IsStreaming: false, WebSearch: { Busy: false } search }) return;
        var request = search.Begin();
        _workflowVersion.Value++;
        IReadOnlyList<TutorWebSourcePayload> results = [];
        string? feedback = null;
        try
        {
            results = await runtime.WebSearch.SearchAsync(search.Query, request.Token);
            if (results.Count == 0) feedback = "web.empty";
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        catch (ArgumentException) { feedback = "web.invalid"; }
        catch (Exception) { feedback = "web.failed"; }
        finally
        {
            DispatchUi(() =>
            {
                search.Complete(request, results, feedback);
                request.Dispose();
                if (TutorState?.WebSearch == search) _workflowVersion.Value++;
            });
        }
    }

    /// <summary>将流式文本暂存在当前课程，最终以服务返回的已校验回复替换。</summary>
    public async Task AskTutorAsync(string prompt, bool side = false, bool requestExercise = false)
    {
        if (_runtime is null || TutorState is not { IsStreaming: false } state || string.IsNullOrWhiteSpace(prompt)) return;
        var session = state.SideSession;
        var web = TutorWebSources.CanAttach(side, requestExercise, state.ExerciseContextPrompt) ? state.Attachment : null;
        state.CloseWebSearch();
        var reply = state.BeginStreaming();
        _workflowVersion.Value++;
        try
        {
            var request = new TutorTurnRequestPayload
            {
                CourseId = state.CourseId, ConversationId = state.ConversationId,
                WebSource = web,
                ActiveTopicId = state.ExerciseContextTopicId ?? state.ActiveTopicId,
                ActiveExerciseId = state.ExerciseContextId, RequestExercise = requestExercise,
                SideHistory = side ? state.SideMessages.TakeLast(6).ToArray() : [],
                UserPrompt = prompt, IsSideQuestion = side, SideQuestionExcerpt = side ? state.SideQuestionExcerpt : null,
                ActiveExercisePrompt = state.ExerciseContextPrompt, StudentAttempt = state.ExerciseStudentAttempt
            };
            var result = await _runtime.TutorService.SendTurnAsync(request, onTextDelta: reply.Append);
            DispatchUi(() =>
            {
                if (state.Reply != reply) return;
                if (side && session != state.SideSession) return;
                if (side) state.ApplySideQuestionResult(prompt, result, DateTimeOffset.UtcNow);
                else state.ApplyTurnResult(prompt, result, DateTimeOffset.UtcNow);
                if (result.ErrorMessage is { } error && ReferenceEquals(state, TutorState)) _statusBanner.Value = error;
            });
        }
        finally
        {
            DispatchUi(() =>
            {
                if (state.Reply == reply) state.EndStreaming();
                if (ReferenceEquals(state, TutorState)) _workflowVersion.Value++;
            });
        }
    }

    private async Task PromoteQuestionAsync()
    {
        if (_runtime is null || TutorState is not { SideMessages.Count: > 0, IsStreaming: false } state) return;
        var session = state.SideSession;
        var conversation = await _runtime.TutorService.PromoteSideQuestionAsync(state.CourseId,
            state.SideMessages[0].Text, state.SideQuestionExcerpt ?? "", state.SideMessages.ToArray());
        DispatchUi(() =>
        {
            if (session != state.SideSession || !ReferenceEquals(TutorState, state)) return;
            state.SelectConversation(conversation);
            _workflowVersion.Value++;
        });
    }

    private async Task RefreshMemoryAsync()
    {
        if (_runtime is null || TutorState is not { } state) return;
        var preview = await _runtime.TutorService.PreviewMemorySelectionAsync(state.CourseId, state.ActiveTopicId, DateTimeOffset.UtcNow);
        DispatchUi(() =>
        {
            if (!ReferenceEquals(TutorState, state)) return;
            state.MemoryPreview = preview;
            _workflowVersion.Value++;
        });
    }

    private async Task RequestClearMemoryAsync()
    {
        if (_runtime is null || TutorState is not { } state) return;
        var approval = await _runtime.TutorService.RequestBulkClearMemoryAsync();
        DispatchUi(() => { state.PendingBulkClearApproval = approval; _workflowVersion.Value++; });
    }

    /// <summary>本地输入只转换为审批卡。读取期间误切会话，审批不得出现在另一个对话里或覆盖其输入。</summary>
    public async Task RequestTutorChangeAsync(TutorChangeRequest request)
    {
        if (_runtime is null || TutorState is not { IsStreaming: false } state) return;
        var session = state.ConversationId;
        var approval = await _runtime.TutorService.RequestChangeAsync(state.CourseId, request, state.TurnHasUntrustedExternalInput);
        DispatchUi(() =>
        {
            if (!ReferenceEquals(TutorState, state) || state.ConversationId != session) return;
            if (approval is null) _statusBanner.Value = AppStrings.Get("tutor.unchanged");
            else
            {
                state.Approvals.Add(approval);
            }
            _workflowVersion.Value++;
        });
    }

    /// <summary>一次调用对应一次显式点击，二次确认由实际审批卡决定。切换对话后须重新确认。</summary>
    public async Task ResolveApprovalAsync(string id, bool approve)
    {
        if (_runtime is null || TutorState is not { } state) return;
        var course = _course;
        var conversation = state.ConversationId;
        var approval = state.PendingBulkClearApproval?.ApprovalId == id ? state.PendingBulkClearApproval :
            state.Approvals.FirstOrDefault(a => a.ApprovalId == id);
        if (approval is not { Status: LearnFast.Contracts.LearnFastDomainConstants.ApprovalStatuses.Pending }) return;
        if (approve && approval.RequiresDoubleConfirm && state.ConfirmingApproval != id)
        {
            state.ConfirmingApproval = id;
            _workflowVersion.Value++;
            return;
        }
        state.ConfirmingApproval = null;
        var result = await _runtime.TutorService.ResolveApprovalAsync(id, approve, approval.RequiresDoubleConfirm);
        DispatchUi(() =>
        {
            state.UpdateApprovalStatus(id, result.Status, result.Message);
            if (ReferenceEquals(TutorState, state) && conversation == state.ConversationId)
            {
                _statusBanner.Value = result.Message;
                if (result.Succeeded && approve && approval.Kind is Kinds.WriteMemory or Kinds.BulkClearMemory)
                    RunUiAction(RefreshMemoryAsync);
            }
            _workflowVersion.Value++;
        });
        if (result.Succeeded && approve && course is not null && approval.Kind is Kinds.SaveExercise or Kinds.UpdateGoal)
            await RefreshEditsAsync(course);
    }
}
