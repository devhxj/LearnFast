using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Editing;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Persistence;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;

namespace LearnFast.Infrastructure.Editing;

/// <summary>改课计划生成。从同一份文件内容计算基线与前像，模型生成过程中不持有课程的写入权。</summary>
public sealed partial class CourseEditService
{
    public async Task<CourseEditPlanPayload> CreatePlanAsync(
        string courseId,
        string userInstruction,
        string? activeTopicId = null,
        string approvalMode = "manual",
        string? requestedOperation = null,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default,
        CourseEditOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(courseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userInstruction);
        var ct = cancellationToken;
        await EnsureTopicsEditableAsync(courseId, ct).ConfigureAwait(false);
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var manifest = await GetManifestAsync(courseId, ct).ConfigureAwait(false);
        var target = activeTopicId ?? manifest.Topics.FirstOrDefault()?.Id;
        if (target is null || !manifest.Topics.Any(t => t.Id == target))
            throw new InvalidDataException("未找到可供改课的主题。");
        var path = $"topics/{target}.json";
        var before = await ReadBeforeAsync(courseId, path, ct).ConfigureAwait(false);
        var topic = ReadTopic(before, target);
        var operation = requestedOperation ?? Operations.AddExercise;
        options ??= new();
        options = options with
        {
            ExerciseId = options.ExerciseId ?? topic.Exercises.FirstOrDefault()?.Id,
            LessonId = options.LessonId ?? topic.Lessons.FirstOrDefault()?.Id
        };
        if (options.Count is < 1 || options.Difficulty is < 1 or > 5 ||
            (operation == Operations.AddCard && options.Count > CourseScaleLimits.Default.MaxCards - topic.Cards.Count) ||
            (operation == Operations.AddExercise && options.Count > CourseScaleLimits.Default.MaxExercises - topic.Exercises.Count) ||
            (!TopicRevision.IsAddition(operation) && options.Count is > 1) ||
            (operation is Operations.UpdateExercise or Operations.DeleteExercise && !topic.Exercises.Any(e => e.Id == options.ExerciseId)) ||
            (options.LessonId is not null && !topic.Lessons.Any(l => l.Id == options.LessonId)))
            throw new InvalidDataException("改课数量、难度或目标超出允许范围。");

        var evidence = TopicRevision.Evidence(manifest, topic);
        var hasUntrusted = await HasUntrustedInputAsync(manifest, evidence.Values, ct).ConfigureAwait(false);
        var planId = $"edit-{Guid.NewGuid():N}";
        using var client = operation == Operations.DeleteExercise ? null : _clientFactory?.Invoke();
        var draft = client is null ? TopicRevision.FromExcerpts(topic, evidence, planId, operation, options)
            : await CourseEditDrafts.GenerateAsync(client, topic, evidence, userInstruction, planId, operation, options, ct).ConfigureAwait(false);
        return await SaveTopicPlanAsync(manifest, topic, before, draft, operation, options, userInstruction, planId,
            hasUntrusted, now, approvalMode, ct).ConfigureAwait(false);
    }

    /// <summary>模型提案和人工审题经过相同的引用、答案、整体校验与逐项预览。此阶段不修改课程包。</summary>
    private async Task<CourseEditPlanPayload> SaveTopicPlanAsync(CourseManifestPayload manifest, TopicFilePayload topic, string before,
        TopicFilePayload draft, string operation, CourseEditOptions options, string userInstruction, string planId,
        bool hasUntrusted, DateTimeOffset now, string approvalMode, CancellationToken ct)
    {
        var courseId = manifest.Id;
        var target = topic.TopicId;
        var path = $"topics/{target}.json";
        if (operation != Operations.DeleteExercise)
        {
            var evidence = TopicRevision.Evidence(manifest, topic);
            var part = operation switch
            {
                Operations.UpdateLesson => DraftPart.Lesson,
                Operations.AddCard => DraftPart.Cards,
                _ => DraftPart.Exercises
            };
            var validation = _validator.ValidateDraft(manifest, draft, evidence.Keys.ToHashSet(StringComparer.Ordinal), part, null);
            if (!validation.IsValid) throw new InvalidDataException(validation.Issues[0].Message);
        }
        var proposed = TopicRevision.Apply(topic, operation, draft, options);
        var count = draft.Cards.Count + draft.Exercises.Count;
        if (TopicRevision.IsAddition(operation) && options.Count is { } expected && count != expected)
            throw new InvalidDataException("实际生成的题卡数量与要求不一致。");
        await ValidateReplacementAsync(manifest, proposed, ct).ConfigureAwait(false);
        var summary = operation switch
        {
            Operations.AddCard => $"向主题 {target} 新增 {count} 张闪卡",
            Operations.AddExercise => $"向主题 {target} 新增 {count} 道练习",
            Operations.UpdateLesson => $"更新课次 {options.LessonId}",
            Operations.UpdateExercise => $"更新练习 {options.ExerciseId}",
            Operations.DeleteExercise => $"移除练习 {options.ExerciseId}",
            _ => throw new InvalidDataException("不支持的改课操作。")
        };
        var after = JsonSerializer.Serialize(proposed, ContractsJsonContext.Default.TopicFilePayload);
        var plan = BuildPlan(planId, courseId, userInstruction, operation, target, options.LessonId, summary, path, before, after,
            hasUntrusted, now, approvalMode, options.ExerciseId);
        await SavePlanAsync(courseId, plan, ct).ConfigureAwait(false);
        return plan;
    }

    // 先学时的进度独立存放，仍允许写入。改课写入的主题会被暂停运行中的草稿覆盖，必须等定稿或明确取消。
    private async Task EnsureTopicsEditableAsync(string courseId, CancellationToken ct)
    {
        if (await _courseRepository.HasPendingWritingAsync(courseId, ct).ConfigureAwait(false))
            throw new InvalidOperationException("请先完成或取消课程生成。");
    }

    private static CourseEditPlanPayload BuildPlan(string planId, string courseId, string instruction, string operation,
        string topicId, string? lessonId, string summary, string path, string before, string after,
        bool untrusted, DateTimeOffset now, string approvalMode = "manual", string? exerciseId = null)
    {
        var auto = string.Equals(approvalMode, "auto", StringComparison.OrdinalIgnoreCase);
        var diff = ThreeWayMergeEngine.BuildLineDiff(FormatForReview(before), FormatForReview(after), int.MaxValue);
        if (diff.Count == 0) throw new InvalidDataException("改课草案未产生内容变化。");
        return new()
        {
            PlanId = planId, CourseId = courseId, UserInstruction = instruction.Trim(),
            ApprovalMode = auto ? "auto" : "manual", HasUntrustedInput = untrusted, CreatedAtUtc = now, UpdatedAtUtc = now,
            Items = [new CourseEditItemPayload
            {
                ItemId = $"{planId}-i1", RelativePath = path, Operation = operation, TopicId = topicId, LessonId = lessonId,
                Summary = summary, ExerciseId = exerciseId, BaselineHash = Hash(before), BeforeText = before, ProposedText = after, DiffLines = diff,
                RequiresConfirm = !auto || TopicRevision.RequiresSecondConfirmation(operation, untrusted)
            }]
        };
    }

    private async Task<bool> HasUntrustedInputAsync(CourseManifestPayload manifest, IEnumerable<CitationPayload> evidence, CancellationToken ct)
    {
        if (string.Equals(manifest.Origin, LearnFastDomainConstants.CourseOrigins.External, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var sourceId in evidence.Select(c => c.SourceId).Distinct(StringComparer.Ordinal))
        {
            var source = await _courseRepository.LoadSourceAsync(manifest.Id, sourceId, ct).ConfigureAwait(false);
            if (source?.TrustLevel == LearnFastDomainConstants.TrustLevels.ExternalUntrusted) return true;
        }
        return false;
    }

    private async Task<string> ReadBeforeAsync(string courseId, string relativePath, CancellationToken ct)
    {
        var absolute = ResolveAllowedCourseTarget(_courseRepository.GetCourseDirectory(courseId), relativePath);
        return ThreeWayMergeEngine.NormalizeLineEndings(await File.ReadAllTextAsync(absolute, ct).ConfigureAwait(false));
    }

    private static string Hash(string text) => AtomicJsonStore.ComputeNormalizedSha256(Encoding.UTF8.GetBytes(text));

    // 实际 JSON 通常是单行。按字段换行才能展示小范围差异，以及把不同字段的修改分别交给三方合并。
    private static string FormatForReview(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            document.RootElement.WriteTo(writer);
        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, checked((int)buffer.Length));
    }
}
