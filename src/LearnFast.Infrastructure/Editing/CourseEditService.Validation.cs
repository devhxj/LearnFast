using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Calendar;
using LearnFast.Core.Editing;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Persistence;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;

namespace LearnFast.Infrastructure.Editing;

/// <summary>审批执行与撤销恢复共用的文件身份、操作范围和课程一致性校验。</summary>
public sealed partial class CourseEditService
{
    private async Task<CourseManifestPayload> GetManifestAsync(string id, CancellationToken ct)
    {
        var manifest = await _courseRepository.LoadManifestAsync(id, ct).ConfigureAwait(false);
        if (manifest is null || manifest.Id != id || !CourseValidator.IsReadableManifest(manifest))
            throw new InvalidDataException("课程清单缺失或不匹配。");
        if (manifest.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion)
            throw new SchemaVersionMismatchException("course.json", manifest.SchemaVersion, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        return manifest;
    }

    private static TopicFilePayload ReadTopic(string json, string topicId)
    {
        var topic = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.TopicFilePayload);
        if (topic is null || topic.TopicId != topicId || !CourseValidator.IsReadableTopic(topic))
            throw new InvalidDataException("主题文件内容与目标编号不匹配。");
        if (topic.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion)
            throw new SchemaVersionMismatchException(topicId, topic.SchemaVersion, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        return topic;
    }

    private static string ResolveAllowedCourseTarget(string courseDir, string relativePath)
    {
        if (relativePath != "course.json")
        {
            if (!relativePath.StartsWith("topics/", StringComparison.Ordinal) || !relativePath.EndsWith(".json", StringComparison.Ordinal))
                throw new InvalidDataException("改课仅允许修改课程清单或主题。");
            PathSandbox.ValidateSafeIdentifier(relativePath["topics/".Length..^5], nameof(relativePath));
        }
        return PathSandbox.ResolveSafePath(courseDir, relativePath);
    }

    private async Task ValidateReplacementAsync(CourseManifestPayload manifest, TopicFilePayload proposed, CancellationToken ct)
    {
        if (!manifest.Topics.Any(t => t.Id == proposed.TopicId))
            throw new InvalidDataException("课程清单中不存在目标题目所属的主题。");
        var ids = new CourseValidator.CourseIds();
        var allowed = manifest.Citations.Keys.ToHashSet(StringComparer.Ordinal);
        foreach (var summary in manifest.Topics)
        {
            if (summary.File != $"topics/{summary.Id}.json") throw new InvalidDataException("清单里的主题路径与编号不符。");
            var topic = proposed.TopicId == summary.Id
                ? proposed : await _courseRepository.LoadTopicAsync(manifest.Id, summary.Id, ct).ConfigureAwait(false);
            if (topic is null && summary.Status == LearnFastDomainConstants.TopicStatuses.NeedsReview) continue;
            if (topic is null) throw new InvalidDataException("课程主题缺失。");
            var result = _validator.ValidateNextTopic(manifest, topic, allowed, ids, preserveUnknownBlocks: true);
            if (!result.IsValid) throw new InvalidDataException(result.Issues[0].Message);
        }
    }

    /// <summary>用声明的操作重建目标快照，阻止新增项覆盖原题、附改清单或篡改其他课次。</summary>
    private void ValidateOperation(CourseManifestPayload manifest, CourseEditItemPayload item)
    {
        if (item.BeforeText is null || item.ProposedText is null || item.BaselineHash != Hash(item.BeforeText))
            throw new InvalidDataException("计划文件的基线无效。");
        if (item.RelativePath == "course.json")
        {
            var before = JsonSerializer.Deserialize(item.BeforeText, ContractsJsonContext.Default.CourseManifestPayload);
            var after = JsonSerializer.Deserialize(item.ProposedText, ContractsJsonContext.Default.CourseManifestPayload);
            if (item.Operation != Operations.UpdateManifest || before is null || after is null || before.Id != manifest.Id ||
                StudyDate.Parse(after.ExamDate) is null || !SameManifest(before with { ExamDate = after.ExamDate }, after))
                throw new InvalidDataException("清单更新超出考试目标的范围。");
            return;
        }
        if (item.RelativePath != $"topics/{item.TopicId}.json") throw new InvalidDataException("改课路径不匹配。");
        var original = ReadTopic(item.BeforeText, item.TopicId);
        var proposed = ReadTopic(item.ProposedText, item.TopicId);
        var draft = new TopicFilePayload { TopicId = item.TopicId };
        var options = new CourseEditOptions(ExerciseId: item.ExerciseId, LessonId: item.LessonId);
        draft = item.Operation switch
        {
            Operations.AddExercise => draft with { Exercises = proposed.Exercises.Skip(original.Exercises.Count).ToList() },
            Operations.AddCard => draft with { Cards = proposed.Cards.Skip(original.Cards.Count).ToList() },
            Operations.UpdateLesson => draft with { Lessons = proposed.Lessons.Where(l => l.Id == item.LessonId).ToList() },
            Operations.UpdateExercise => draft with { Exercises = proposed.Exercises.Where(e => e.Id == item.ExerciseId).ToList() },
            Operations.DeleteExercise => draft,
            _ => throw new InvalidDataException("未知的改课操作。")
        };
        if (item.Operation != Operations.DeleteExercise)
        {
            var part = item.Operation switch
            {
                Operations.UpdateLesson => DraftPart.Lesson,
                Operations.AddCard => DraftPart.Cards,
                _ => DraftPart.Exercises
            };
            var check = _validator.ValidateDraft(manifest, draft, TopicRevision.Evidence(manifest, original).Keys.ToHashSet(StringComparer.Ordinal),
                part, null);
            if (!check.IsValid) throw new InvalidDataException(check.Issues[0].Message);
        }
        var result = TopicRevision.Apply(original, item.Operation, draft, options);
        if (JsonSerializer.Serialize(result, ContractsJsonContext.Default.TopicFilePayload) !=
            JsonSerializer.Serialize(proposed, ContractsJsonContext.Default.TopicFilePayload))
            throw new InvalidDataException("计划修改了声明操作以外的内容。");
    }

    private static bool SameManifest(CourseManifestPayload a, CourseManifestPayload b) =>
        JsonSerializer.Serialize(a, ContractsJsonContext.Default.CourseManifestPayload) ==
        JsonSerializer.Serialize(b, ContractsJsonContext.Default.CourseManifestPayload);

    private async Task SaveTargetAsync(string courseId, string path, string text, string expectedHash, CancellationToken ct)
    {
        var manifest = await GetManifestAsync(courseId, ct).ConfigureAwait(false);
        if (path == "course.json")
        {
            var next = JsonSerializer.Deserialize(text, ContractsJsonContext.Default.CourseManifestPayload);
            if (next is null || !CourseValidator.IsReadableManifest(next) || !SameManifest(manifest with { ExamDate = next.ExamDate }, next)
                || next.ExamDate is not null && StudyDate.Parse(next.ExamDate) is null)
                throw new InvalidDataException("课程清单更新无效。");
            await _courseRepository.SaveManifestAsync(next, expectedHash, ct).ConfigureAwait(false);
            return;
        }
        var topic = ReadTopic(text, path["topics/".Length..^5]);
        await ValidateReplacementAsync(manifest, topic, ct).ConfigureAwait(false);
        await _courseRepository.SaveTopicAsync(courseId, topic, expectedHash, ct).ConfigureAwait(false);
    }
}
