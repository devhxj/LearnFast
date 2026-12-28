using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Chunking;
using LearnFast.Core.Editing;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Persistence;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;

namespace LearnFast.Infrastructure.Editing;

/// <summary>导师提案和显式改课共用同一种计划。审批前只在宿主内存保存快照，拒绝与超时不会生成可另行执行的计划文件。</summary>
public sealed partial class CourseEditService
{
    internal async Task<CourseEditPlanPayload?> PreviewTutorChangeAsync(CourseManifestPayload manifest, TutorProposalDraft draft,
        IReadOnlyList<TutorCitationPayload> citations, bool untrusted, DateTimeOffset now, CancellationToken ct)
    {
        var id = $"edit-{Guid.NewGuid():N}";
        if (draft.Kind == LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal && StudyDate.Parse(draft.GoalExamDate) is not null)
        {
            var before = await ReadBeforeAsync(manifest.Id, "course.json", ct).ConfigureAwait(false);
            var baseline = JsonSerializer.Deserialize(before, ContractsJsonContext.Default.CourseManifestPayload);
            if (baseline is null || !SameManifest(manifest, baseline) || baseline.ExamDate == draft.GoalExamDate) return null;
            var after = JsonSerializer.Serialize(baseline with { ExamDate = draft.GoalExamDate }, ContractsJsonContext.Default.CourseManifestPayload);
            var label = $"更新考试日期为 {draft.GoalExamDate}";
            return BuildPlan(id, manifest.Id, label, Operations.UpdateManifest, "", null, label, "course.json", before, after, untrusted, now);
        }
        if (draft.Kind != LearnFastDomainConstants.TutorApprovalKinds.SaveExercise ||
            draft.Exercise is not { } exercise || draft.TopicId != exercise.TopicId ||
            !manifest.Topics.Any(t => t.Id == exercise.TopicId && t.Status != LearnFastDomainConstants.TopicStatuses.NeedsReview)) return null;

        // 代理已检查本轮工具返回的证据。这里再与真实清单核对，临时检索命中不能挪用其他位置的永久引用。
        var allowed = citations.Where(c => manifest.Citations.TryGetValue(c.CitationId, out var known)
            && known.SourceId == c.SourceId && SourceEvidence.SameLocation(known.Locator, c.Locator))
            .Select(c => c.CitationId).ToHashSet(StringComparer.Ordinal);
        var path = $"topics/{exercise.TopicId}.json";
        var original = await ReadBeforeAsync(manifest.Id, path, ct).ConfigureAwait(false);
        var topic = ReadTopic(original, exercise.TopicId);
        // 对话检索可跨主题。保存时须同时满足本轮与目标主题的证据范围，避免批准后才发现无法执行。
        allowed.IntersectWith(TopicRevision.Evidence(manifest, topic).Keys);
        var delta = new TopicFilePayload { TopicId = exercise.TopicId, Exercises = [exercise] };
        if (!_validator.ValidateDraft(manifest, delta, allowed, DraftPart.Exercises, null).IsValid) return null;
        var lesson = topic.Lessons.FirstOrDefault(l => LearnFast.Core.Cook.CitationReferences.FromLessons([l]).Intersect(exercise.Refs).Any())
            ?? topic.Lessons.FirstOrDefault();
        var next = TopicRevision.Apply(topic, Operations.AddExercise, delta, new(LessonId: lesson?.Id));
        await ValidateReplacementAsync(manifest, next, ct).ConfigureAwait(false);
        var proposed = JsonSerializer.Serialize(next, ContractsJsonContext.Default.TopicFilePayload);
        return BuildPlan(id, manifest.Id, $"保存导师练习 {exercise.Id}", Operations.AddExercise, exercise.TopicId, lesson?.Id,
            exercise.Prompt, path, original, proposed, untrusted, now);
    }

    /// <summary>只接受当前进程内一次性令牌对应的已校验快照，不从会话 JSON 重新构建写请求。</summary>
    internal async Task<TutorApprovalResolution> ApplyTutorChangeAsync(CourseEditPlanPayload plan, bool doubleConfirmed, DateTimeOffset now, CancellationToken ct)
    {
        var item = plan.Items.Single();
        using var mutation = CourseMutation.Enter(_courseRepository.GetCourseDirectory(plan.CourseId));
        var actual = await ReadBeforeAsync(plan.CourseId, item.RelativePath, ct).ConfigureAwait(false);
        if (Hash(actual) != item.BaselineHash) return new(false, "baseline_conflict", "文件已被外部修改，已拒绝覆盖。");
        // 保存执行前像以便崩溃诊断。用户已确认的计划仍要经过同一套执行前校验。
        await SavePlanAsync(plan.CourseId, plan, ct).ConfigureAwait(false);
        var applied = await ApplyAsync(plan.CourseId, plan, new HashSet<string>(StringComparer.Ordinal) { item.ItemId },
            doubleConfirmed, now, ct).ConfigureAwait(false);
        var result = applied.Items.Single();
        if (result.Status != "applied")
            return new(false, result.Status == "conflicted" ? "baseline_conflict" : result.Status, result.ErrorMessage ?? "改课未完成。");
        return new(true, LearnFastDomainConstants.ApprovalStatuses.Approved, plan.UserInstruction, applied.AppliedCommitSha);
    }
}
