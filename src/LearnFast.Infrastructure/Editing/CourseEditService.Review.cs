using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Cook;
using LearnFast.Core.Editing;
using LearnFast.Core.Grading;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExerciseReviewStatuses;

namespace LearnFast.Infrastructure.Editing;

public sealed partial class CourseEditService
{
    /// <inheritdoc />
    public async Task<CourseEditPlanPayload?> CreateReviewPlanAsync(string courseId, ExerciseResolution request,
        string instruction, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instruction);
        var ct = cancellationToken;
        await EnsureTopicsEditableAsync(courseId, ct).ConfigureAwait(false);
        var manifest = await GetManifestAsync(courseId, ct).ConfigureAwait(false);
        if (!manifest.Topics.Any(t => t.Id == request.TopicId)) throw new InvalidDataException("主题已变更。");
        var before = await ReadBeforeAsync(courseId, $"topics/{request.TopicId}.json", ct).ConfigureAwait(false);
        var topic = ReadTopic(before, request.TopicId);
        var original = topic.Exercises.SingleOrDefault(request.Matches) ?? throw new InvalidDataException("原题已更改或争议已处理。");
        var untrusted = await HasUntrustedInputAsync(manifest, TopicRevision.Evidence(manifest, topic).Values, ct).ConfigureAwait(false);
        var draft = new TopicFilePayload { TopicId = request.TopicId };
        var operation = Operations.UpdateExercise;
        ExercisePayload? changed;
        switch (request.Action)
        {
            case ReviewAction.Delete:
                operation = Operations.DeleteExercise;
                changed = null;
                break;
            case ReviewAction.Confirm:
                changed = ExerciseReview.Record(original,
                    ExerciseReview.RequiresAnswer(original) ? Status.Verified : Status.RubricValidated);
                break;
            case ReviewAction.Correct:
                if (GradingEngine.ParseAnswerKey(original, request.Answer) is not { } key ||
                    ExerciseReview.Correct(original, key, request.Solution, _grading) is not { } corrected)
                    throw new InvalidDataException("请核对标准答案的格式。");
                changed = corrected;
                break;
            case ReviewAction.Recheck when _recheck is not null && ExerciseReview.RequiresAnswer(original):
                // 复核方只返回结论，不能借提案修改题干、引用或任意字段。无结论时原题保持隔离。
                var result = await _recheck(courseId, original, ct).ConfigureAwait(false);
                changed = result?.Review.Status switch
                {
                    Status.Verified => ExerciseReview.Record(original, Status.Verified),
                    Status.Corrected when result.Answer is { } answer => ExerciseReview.Correct(original, answer, result.Solution, _grading),
                    _ => null
                };
                if (changed is null) return null;
                break;
            default:
                throw new InvalidOperationException("当前无法独立复核该题。");
        }
        if (changed is not null) draft = draft with { Exercises = [changed] };
        return await SaveTopicPlanAsync(manifest, topic, before, draft, operation, new(ExerciseId: original.Id),
            instruction, $"edit-{Guid.NewGuid():N}", untrusted, DateTimeOffset.UtcNow, "manual", ct).ConfigureAwait(false);
    }
}
