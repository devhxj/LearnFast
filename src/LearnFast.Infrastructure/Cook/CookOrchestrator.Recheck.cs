using System.Collections.Concurrent;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Core.Cook;
using LearnFast.Core.Exercises;
using LearnFast.Core.Security;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.Infrastructure.Cook;

public sealed partial class CookOrchestrator
{
    /// <summary>用户点选一题后才复核。与首次生成共用盲审、选项还原、独立裁判、费用检查和受限工具。</summary>
    /// <remarks>每次复核使用单独的运行号，只写费用账本。成功结果仍由改课服务生成待批准差异，不能在这里写主题。</remarks>
    public async Task<ExercisePayload?> RecheckAsync(CookPipelineRequest request, ExercisePayload original, CancellationToken ct)
    {
        if (!ExerciseReview.RequiresAnswer(original) || ExerciseEligibility.CanPractice(original))
            throw new InvalidOperationException("仅能复核尚有争议的客观题。");
        var manifest = await _repository.LoadManifestAsync(request.CourseId, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("未找到课程。");
        var summary = manifest.Topics.Single(t => t.Id == original.TopicId);
        var topic = new CookOutlineTopicPayload { Id = summary.Id, Title = summary.Title, SourceRefs = original.Refs };
        var state = new TopicWorkState(topic, null);
        state.SetExercises([original]);
        var exercise = state.GetExercisesSnapshot().Single();
        var caps = request.CapabilitiesProvider();
        var budget = request.Budget ?? new BudgetLedger(ModelPricing.Unknown);
        var roles = new ConcurrentDictionary<string, CookRoleUsagePayload>(StringComparer.Ordinal);
        var citations = new CookEvidence(new() { CourseTitle = manifest.Title, Topics = [topic] }, request.Sources, null);
        using var reader = new CookSourceReader(request.CourseId, request.Sources, caps, _retrieval, _ocr, ct);
        PathSandbox.ValidateSafeIdentifier(request.RunId, nameof(request.RunId));
        var directory = PathSandbox.ResolveSafePath(_repository.GetCourseDirectory(request.CourseId), $"runs/{request.RunId}");
        if (Directory.Exists(directory)) throw new InvalidOperationException("复核运行号重复。");
        var usagePath = Path.Combine(directory, "usage.json");
        var queue = new Queue<CookWorkItem>();
        queue.Enqueue(new("review", topic.Id, $"review:{exercise.Id}", 200, ExerciseReview.Fingerprint(exercise), exercise));
        while (queue.TryDequeue(out var item))
        {
            ct.ThrowIfCancellationRequested();
            if (!CheckGuards(request, caps, budget).Allowed) throw new RecheckStoppedException(End.Paused);
            AgentRunOutcome result;
            try
            {
                result = await ExecuteWorkItemAsync(item, state, request, reader, caps, budget, roles, citations,
                    queue.Enqueue, static (_, _, _, _) => Task.CompletedTask, ct).ConfigureAwait(false);
            }
            finally
            {
                // 退避、上限和取消均可能已经产生用量。只保存角色与汇总，不另存题目、回答或资料。
                if (!roles.IsEmpty) await SaveUsageAsync(usagePath, request.RunId, budget, roles).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (result.EndReason != End.Completed) throw new RecheckStoppedException(result.EndReason);
        }
        var reviewed = state.GetExercisesSnapshot().Single();
        return ExerciseReview.IsCurrent(reviewed) && ExerciseEligibility.CanPractice(reviewed) ? reviewed : null;
    }
}

/// <summary>复核中止时只向界面返回稳定的结束原因，避免把模型响应作为提示信息。</summary>
public sealed class RecheckStoppedException(string reason) : InvalidOperationException("独立复核未完成。")
{
    public string Reason { get; } = reason;
}
