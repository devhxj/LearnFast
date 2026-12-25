using LearnFast.Contracts;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;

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
        return res.Value;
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
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var res = await AtomicJsonStore.ReadAsync(
                file,
                ContractsJsonContext.Default.TutorConversationPayload,
                cancellationToken).ConfigureAwait(false);
            if (res.Value is not null)
            {
                list.Add(res.Value);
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
