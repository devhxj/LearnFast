using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.App.State;

/// <summary>列表只保留报告摘要。选中某一场后再从课程目录加载该场的试题和作答。</summary>
public sealed record ExamHistoryItem(string ExamId, DateTimeOffset? SubmittedAtUtc, double Score, double MaxScore, int QuestionCount)
{
    internal static ExamHistoryItem From(ExamInstancePayload exam) => new(exam.ExamId, exam.SubmittedAtUtc,
        exam.QuestionIds.Sum(id => exam.Results[id].Earned),
        exam.QuestionIds.Sum(id => (double)ExamScoring.Points(exam, id)), exam.QuestionIds.Count);
}

/// <summary>独立保存每次考试。优先恢复未完成的作答或自评，浏览历史成绩不会再次记录掌握度和错题。</summary>
public sealed partial class CourseWorkspace
{
    private ExamPlan? _nextExam;
    public ExamSessionState? Exam { get; private set; }
    public IReadOnlyList<ExamHistoryItem> ExamHistory { get; private set; } = [];
    public int UnreadableExams { get; private set; }
    public bool HasActiveExam => Exam is { } exam && Status.CanResume(exam.Instance.Status);

    /// <summary>预览与开考共享种子、题序和分值。独立编号只在开考落盘，不占用旧版 current 的位置。</summary>
    public ExamPlan NextExam => _nextExam ??= ExamPlanner.Plan($"exam-{Guid.CreateVersion7():N}",
        Manifest, _exercises.Values, Random.Shared.Next());

    /// <summary>预览导出复用下一场的题序与种子。旧卷无快照时不能从改动后的课程借用题面。</summary>
    public ExamInstancePayload? PrintableExam
    {
        get
        {
            if (Exam is { } session) return session.Instance.QuestionSnapshot is null ? null : session.Instance;
            var plan = NextExam.Instance;
            return plan.QuestionIds.Count == 0 ? null : plan with
            {
                QuestionSnapshot = plan.QuestionIds.ToDictionary(id => id, id => _exercises[id], StringComparer.Ordinal)
            };
        }
    }

    private async Task RestoreExamsAsync()
    {
        var repo = _runtime.CourseRepository;
        var reports = new List<ExamHistoryItem>();
        ExamInstancePayload? active = null, latest = null;
        foreach (var id in repo.ListExamIds(Manifest.Id))
        {
            try
            {
                var exam = await repo.LoadExamAsync(Manifest.Id, id).ConfigureAwait(false);
                if (exam is null || exam.Status == Status.Abandoned) continue;
                if (exam.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion || exam.QuestionIds.Count == 0)
                {
                    UnreadableExams++;
                    continue;
                }
                if (Status.CanResume(exam.Status) && (exam.QuestionSnapshot is not null || exam.QuestionIds.All(_exercises.ContainsKey)))
                {
                    if (IsLater(exam, active)) active = exam;
                }
                else if (CanShowReport(exam))
                {
                    reports.Add(ExamHistoryItem.From(exam));
                    if (IsLater(exam, latest)) latest = exam;
                }
                else UnreadableExams++;
            }
            catch (Exception ex) when (ex is InvalidDataException or IOException or JsonException or UnauthorizedAccessException
                or InvalidOperationException or ArgumentException)
            {
                // 单份试卷损坏不应影响其他试卷和课程。保留磁盘文件供用户恢复，不能按现在的题库重新判历史卷。
                UnreadableExams++;
            }
        }
        ExamHistory = SortHistory(reports);
        if ((active ?? latest) is { } restored) SetExam(restored);

        static bool IsLater(ExamInstancePayload value, ExamInstancePayload? current) => current is null ||
            (Nullable.Compare(value.SubmittedAtUtc ?? value.StartedAtUtc, current.SubmittedAtUtc ?? current.StartedAtUtc) switch
            {
                0 => string.CompareOrdinal(value.ExamId, current.ExamId) > 0,
                var cmp => cmp > 0
            });
    }

    private static bool CanShowReport(ExamInstancePayload exam) => exam.Status == Status.Submitted &&
        exam.SchemaVersion <= LearnFastDomainConstants.CurrentCourseSchemaVersion &&
        exam.QuestionIds.Count != 0 && exam.QuestionIds.All(exam.Results.ContainsKey);

    private static ExamHistoryItem[] SortHistory(IEnumerable<ExamHistoryItem> reports) =>
        reports.OrderByDescending(r => r.SubmittedAtUtc).ThenByDescending(r => r.ExamId, StringComparer.Ordinal).ToArray();

    private void SetExam(ExamInstancePayload exam)
    {
        var session = new ExamSessionState(exam, _exercises);
        if (exam.Status == Status.Submitted) session.Submit(_runtime.Grading);
        Exam = session;
    }

    /// <summary>进入新卷预览，不写文件。答题或评分中不能借此绕过交卷。</summary>
    public void PreviewNextExam()
    {
        if (!HasActiveExam) Exam = null;
    }

    public void StartExam(DateTimeOffset? utcNow = null)
    {
        if (HasActiveExam || NextExam.Instance.QuestionIds.Count == 0) return;
        SetExam(NextExam.Instance with { StartedAtUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime() });
        _nextExam = null;
    }

    /// <summary>后台只读取试卷。排在当前会话保存之后，交由界面核对版本和当前活动课程再采用。</summary>
    internal async Task<ExamInstancePayload?> ReadReportAsync(ExamHistoryItem entry)
    {
        await FlushAsync().ConfigureAwait(false);
        var exam = await _runtime.CourseRepository.LoadExamAsync(Manifest.Id, entry.ExamId).ConfigureAwait(false);
        return exam is not null && CanShowReport(exam) && ExamHistoryItem.From(exam) == entry ? exam : null;
    }

    internal bool ShowReport(ExamInstancePayload exam)
    {
        if (HasActiveExam || exam.CourseId != Manifest.Id || !CanShowReport(exam) ||
            !ExamHistory.Contains(ExamHistoryItem.From(exam))) return false;
        SetExam(exam);
        return true;
    }

    public Task SaveExamAsync()
    {
        var snapshot = Exam?.Instance;
        if (snapshot is null) return Task.CompletedTask;
        if (CanShowReport(snapshot))
            ExamHistory = SortHistory(ExamHistory.Where(entry => entry.ExamId != snapshot.ExamId).Append(ExamHistoryItem.From(snapshot)));
        return PersistAsync(() => _runtime.CourseRepository.SaveExamAsync(Manifest.Id, snapshot));
    }
}
