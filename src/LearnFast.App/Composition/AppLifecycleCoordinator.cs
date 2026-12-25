using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.Composition;

/// <summary>
/// 跨平台应用生命周期与低内存协调器：切后台时自动落盘未交卷模拟考草稿并暂停做熟任务，低内存时清理可重建预览缓存。
/// </summary>
public sealed class AppLifecycleCoordinator : IAppLifecycleCoordinator
{
    private readonly ICourseRepository _repository;
    private readonly List<Action> _lowMemoryHandlers = [];

    public AppLifecycleCoordinator(ICourseRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    public ExamSessionState? ActiveExam { get; set; }
    public CookPanelState? ActiveCookPanel { get; set; }
    public DateTimeOffset? LastBackgroundedUtc { get; private set; }
    public DateTimeOffset? LastResumedUtc { get; private set; }
    public int LowMemoryCleanupCount { get; private set; }

    public void RegisterLowMemoryCacheCleaner(Action cleaner)
    {
        ArgumentNullException.ThrowIfNull(cleaner);
        _lowMemoryHandlers.Add(cleaner);
    }

    public async Task OnBackgroundingAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default)
    {
        LastBackgroundedUtc = utcNow;

        if (ActiveExam is { Instance.Status: "in_progress" } exam)
        {
            await _repository.SaveExamAsync(exam.Instance.CourseId, exam.Instance, cancellationToken).ConfigureAwait(false);
        }

        if (ActiveCookPanel is { IsRunning: true } cook)
        {
            cook.IsPaused = true;
            cook.PauseReason = AppStrings.Get("lifecycle.paused_background");
        }
    }

    public void OnResuming(DateTimeOffset utcNow)
    {
        LastResumedUtc = utcNow;
    }

    public int OnLowMemory()
    {
        var invoked = 0;
        foreach (var cleaner in _lowMemoryHandlers)
        {
            try
            {
                cleaner();
                invoked++;
            }
            catch
            {
                // 缓存清理异常不得中断系统低内存回调。
            }
        }

        LowMemoryCleanupCount += invoked;
        return invoked;
    }
}
