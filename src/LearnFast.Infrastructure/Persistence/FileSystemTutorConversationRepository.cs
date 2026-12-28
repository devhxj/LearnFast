using LearnFast.Contracts;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using System.Text.Json;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>
/// 课程包内 <c>tutor/&lt;conversationId&gt;.json</c> 导师主对话持久化仓储。
/// </summary>
public sealed class FileSystemTutorConversationRepository : ITutorConversationRepository
{
    private readonly ICourseRepository _courseRepository;

    public FileSystemTutorConversationRepository(ICourseRepository courseRepository)
    {
        ArgumentNullException.ThrowIfNull(courseRepository);
        _courseRepository = courseRepository;
    }

    public async Task<TutorConversationPayload?> LoadAsync(
        string courseId,
        string conversationId,
        CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(conversationId, nameof(conversationId));
        var path = ResolveConversationPath(courseId, conversationId);
        var res = await AtomicJsonStore.ReadAsync(
            path,
            ContractsJsonContext.Default.TutorConversationPayload,
            cancellationToken).ConfigureAwait(false);
        if (res.Value is not { } value) return null;
        if (value.CourseId != courseId || value.ConversationId != conversationId || value.Title is null
            || value.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion
            || value.Messages is null || value.Messages.Any(m => m is null || m.Role is not ("user" or "assistant")
                || string.IsNullOrWhiteSpace(m.MessageId) || m.Text is null || m.Citations is null
                || m.Citations.Any(c => c?.Locator?.Kind is null || string.IsNullOrWhiteSpace(c.SourceId)
                    || string.IsNullOrWhiteSpace(c.CitationId))
                || m.ProposedExercise is { } exercise && !CourseValidator.IsReadableExercise(exercise))
            || value.Messages.Select(m => m.MessageId).Distinct(StringComparer.Ordinal).Count() != value.Messages.Count)
            throw new InvalidDataException("导师对话与文件编号、课程或版本不匹配。");
        return value;
    }

    public async Task SaveAsync(TutorConversationPayload conversation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(conversation);
        PathSandbox.ValidateSafeIdentifier(conversation.ConversationId, nameof(conversation.ConversationId));
        var path = ResolveConversationPath(conversation.CourseId, conversation.ConversationId);
        await AtomicJsonStore.WriteAsync(
            path,
            conversation,
            ContractsJsonContext.Default.TutorConversationPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            conversation.SchemaVersion,
            expectedBaselineHash: null,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<TutorConversationPayload>> ListAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var dir = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), "tutor");
        if (!Directory.Exists(dir))
        {
            return [];
        }

        var list = new List<TutorConversationPayload>();
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(dir, "*.json", options).OrderBy(f => f, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await LoadAsync(courseId, Path.GetFileNameWithoutExtension(file), cancellationToken).ConfigureAwait(false) is { } conversation)
                    list.Add(conversation);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                // 单个新版或损坏文件不能阻塞打开课程，原件留给用户恢复。
            }
        }

        return list.OrderByDescending(c => c.UpdatedAtUtc).ToList();
    }

    private string ResolveConversationPath(string courseId, string conversationId)
    {
        var courseDir = _courseRepository.GetCourseDirectory(courseId);
        return PathSandbox.ResolveSafePath(courseDir, $"tutor/{conversationId}.json");
    }
}
