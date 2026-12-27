using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Events;

namespace LearnFast.Core.Abstractions;

/// <summary>做熟阶段课程包 Git 版本快照服务契约。</summary>
public interface ICourseGitService
{
    bool HasRepository(string courseDirectory);
    string? CommitCourseSnapshot(string courseDirectory, string message, string authorName = "LearnFast");
}

/// <summary>课程包本地 Git 版本历史只读浏览与差异读取契约。</summary>
public interface ICourseHistoryReader
{
    IReadOnlyList<CourseCommitSummaryPayload> ListCommits(string courseDirectory, int maxCount = 30);
    CourseCommitDiffPayload? GetCommitDiff(string courseDirectory, string sha, int maxLines = 200);
}

/// <summary>做熟运行期单次任务作用域的草稿与证据集合（由宿主独占维护）。</summary>
public interface ICookDraftSession
{
    string? ExpectedTopicId => null;
    string? ExpectedExerciseId => null;
    string CourseId { get; }
    string RunId { get; }
    IReadOnlySet<string> AllowedEvidenceCitationIds { get; }
    /// <summary>宿主侧已核验的检索引用字典（可选，用于阻止模型覆盖 <c>source_id</c> 与 <c>locator</c>）。</summary>
    IReadOnlyDictionary<string, CitationPayload>? AllowedEvidenceCitations => null;
    int ValidationRejections { get; }
    CookOutlinePayload? Outline { get; }
    CookDraftLessonPayload? LessonDraft { get; }
    CookDraftExercisesPayload? ExercisesDraft { get; }
    CookDraftCardsPayload? CardsDraft { get; }
    CookDraftAnswerPayload? AnswerDraft { get; }
    CookDraftVerdictPayload? VerdictDraft { get; }
    void AllowCitations(IEnumerable<string> citationIds);
    void RegisterEvidenceCitations(IEnumerable<KeyValuePair<string, CitationPayload>> citations) =>
        AllowCitations(citations.Select(kv => kv.Key));
    void RecordValidationRejection();
    void RecordOutline(CookOutlinePayload outline);
    void RecordLessonDraft(CookDraftLessonPayload lessonDraft);
    void RecordExercisesDraft(CookDraftExercisesPayload exercisesDraft);
    void RecordCardsDraft(CookDraftCardsPayload cardsDraft);
    void RecordAnswerDraft(CookDraftAnswerPayload answerDraft);
    void RecordVerdictDraft(CookDraftVerdictPayload verdictDraft);
}

/// <summary>供代理工具调用的只读资料检索与翻页回调集合。</summary>
public sealed record CookReadOnlyToolCallbacks(
    Func<string, CancellationToken, Task<(string ResultJson, IReadOnlyList<string> CitationIds)>> SearchSourcesAsync,
    Func<string, int, CancellationToken, Task<(string ResultText, IReadOnlyList<string> CitationIds)>> ReadPageAsync,
    string? PrepackedEvidenceText = null);

/// <summary>
/// 完整做熟单角色执行器接口：由 Agent 层实现（支持工具模式与无工具单次提交回退），供 Infrastructure 编排器调用。
/// </summary>
public interface ICookDraftExecutor
{
    Task<AgentRunOutcome> ExecuteRoleAsync(
        CookRoleRequest request,
        string submitToolName,
        ICookDraftSession session,
        CookReadOnlyToolCallbacks readCallbacks,
        Action<CookAgentEventPayload>? onEvent,
        CancellationToken cancellationToken);
}
