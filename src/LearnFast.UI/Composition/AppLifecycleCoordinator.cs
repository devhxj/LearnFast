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
    private readonly Action<Action>? _uiDispatcher;
    private readonly List<Action> _lowMemoryHandlers = [];
    private readonly Lock _sync = new();
    private int _lowMemoryCleanupCount;

    public AppLifecycleCoordinator(ICourseRepository repository, Action<Action>? uiDispatcher = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
        _uiDispatcher = uiDispatcher;
    }

    public ExamSessionState? ActiveExam { get; set; }
    public CookPanelState? ActiveCookPanel { get; set; }
    public DateTimeOffset? LastBackgroundedUtc { get; private set; }
    public DateTimeOffset? LastResumedUtc { get; private set; }
    public int LowMemoryCleanupCount => Volatile.Read(ref _lowMemoryCleanupCount);

    public void RegisterLowMemoryCacheCleaner(Action cleaner)
    {
        ArgumentNullException.ThrowIfNull(cleaner);
        lock (_sync)
        {
            _lowMemoryHandlers.Add(cleaner);
        }
    }

    public void UnregisterLowMemoryCacheCleaner(Action cleaner)
    {
        ArgumentNullException.ThrowIfNull(cleaner);
        lock (_sync)
        {
            _lowMemoryHandlers.Remove(cleaner);
        }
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
            void PauseCook()
            {
                cook.IsPaused = true;
                cook.PauseReason = AppStrings.Get("lifecycle.paused_background");
            }

            if (_uiDispatcher is not null)
            {
                _uiDispatcher(PauseCook);
            }
            else
            {
                PauseCook();
            }
        }
    }

    public void OnResuming(DateTimeOffset utcNow)
    {
        LastResumedUtc = utcNow;
    }

    public int OnLowMemory()
    {
        Action[] snapshot;
        lock (_sync)
        {
            snapshot = [.. _lowMemoryHandlers];
        }

        var invoked = 0;
        foreach (var cleaner in snapshot)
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

        Interlocked.Add(ref _lowMemoryCleanupCount, invoked);
        return invoked;
    }
}
