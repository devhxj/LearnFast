using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Events;
using LearnFast.Core.Chunking;
using LearnFast.Core.Validation;

namespace LearnFast.Core.Abstractions;

/// <summary>课程生成阶段课程包 Git 版本快照服务契约。</summary>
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

/// <summary>课程生成期间单次任务作用域的草稿与证据集合（由宿主独占维护）。</summary>
public interface ICookDraftSession
{
    /// <summary>本轮生成的目标配额。单独校验已有课包时沿用兼容性限额。</summary>
    CourseScaleProfile? Scale => null;
    string? ExpectedTopicId => null;
    string? ExpectedExerciseId => null;
    /// <summary>用户指定的样卷页。模型提交时还必须与本轮已读证据求交。</summary>
    IReadOnlySet<string>? ExamPaperIds => null;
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

/// <summary>供代理工具调用的只读资料检索、翻页与本地核对回调。</summary>
/// <remarks>核对只返回本轮已读页中经用户确认的原文。无法复核时返回空值，不能借此增加引用权限。</remarks>
public sealed record CookReadOnlyToolCallbacks(
    Func<string, CancellationToken, Task<(string ResultJson, IReadOnlyList<string> CitationIds)>> SearchSourcesAsync,
    Func<string, int, CancellationToken, Task<(string ResultText, IReadOnlyList<string> CitationIds)>> ReadPageAsync,
    string? PrepackedEvidenceText = null,
    Func<string, int, PageBox?, CancellationToken, Task<string?>>? VerifyPageTextAsync = null);

/// <summary>
/// 课程生成单角色执行器接口：由 Agent 层实现（支持工具模式与无工具单次提交回退），供 Infrastructure 编排器调用。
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
