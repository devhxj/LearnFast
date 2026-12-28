using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Scheduling;

namespace LearnFast.App.State;

/// <summary>复习页的翻面状态和卡片目录。时间推进仅在换卡时重置当前解答。</summary>
public sealed class ReviewSessionState(
    IReadOnlyDictionary<string, CardPayload> cardCatalog, ReviewsSnapshotPayload snapshot, IFsrsScheduler scheduler)
{
    private readonly ReviewQueue _queue = new(snapshot, scheduler);
    public IReadOnlyDictionary<string, CardPayload> CardCatalog { get; private set; } = cardCatalog;
    public ReviewsSnapshotPayload Snapshot => _queue.Snapshot;
    public bool ShowingBack { get; private set; }
    public int Revealed { get; private set; }
    public int BlankCount => CurrentCard is { } card ? FlashcardContent.BlankCount(card) : 0;
    public string? ActiveCitationId { get; set; }
    public int RemainingCount => _queue.Remaining;
    public int CompletedCount => _queue.Completed;
    public bool IsFree => _queue.IsFree;
    public int DailyLimit => _queue.DailyLimit;
    public int StudiedToday => _queue.StudiedToday;
    public double? PersonalDecay => _queue.PersonalDecay;
    public DateTimeOffset? NextDueUtc => _queue.NextDueUtc;
    public FsrsCardStatePayload? CurrentState => _queue.Current;
    public CardPayload? CurrentCard => CurrentState is { } s ? CardCatalog.GetValueOrDefault(s.CardId) : null;
    public bool CanUndo => _queue.CanUndo;

    internal void RefreshCatalog(IReadOnlyDictionary<string, CardPayload> cards, DateTimeOffset now)
    {
        var previous = CurrentCard;
        CardCatalog = cards;
        _queue.Reconcile(cards.Keys, now, CourseWorkspace.LocalDate(now));
        if (previous != CurrentCard) ResetCard();
    }

    public void LoadDailyQueue(DateTimeOffset utcNow, string localDate, int? dailyNewLimit = null)
    {
        _queue.LoadDaily(utcNow, localDate, dailyNewLimit);
        ResetCard();
    }

    public void StartFreeReview(int maxCount)
    {
        _queue.LoadFree(maxCount);
        ResetCard();
    }

    public bool Advance(DateTimeOffset utcNow)
    {
        var previous = CurrentState;
        if (!_queue.Advance(utcNow, CourseWorkspace.LocalDate(utcNow))) return false;
        if (previous != CurrentState) ResetCard();
        return true;
    }

    public void SetDailyLimit(int limit, DateTimeOffset utcNow)
    {
        var previous = CurrentState;
        _queue.SetLimit(limit, utcNow, CourseWorkspace.LocalDate(utcNow));
        if (previous != CurrentState) ResetCard();
    }

    public void SetPersonalDecay(double? value, DateTimeOffset utcNow) =>
        _queue.SetPersonalDecay(value, utcNow, CourseWorkspace.LocalDate(utcNow));

    public void Flip()
    {
        if (CurrentCard is null) return;
        if (ShowingBack) ResetCard();
        else if (Revealed < BlankCount) Revealed++;
        else ShowingBack = true;
    }

    public ReviewLogEntryPayload? RateCurrent(int rating, DateTimeOffset utcNow)
    {
        var log = _queue.Rate(rating, utcNow, CourseWorkspace.LocalDate(utcNow), $"rev-{Guid.NewGuid():N}");
        if (log is not null) ResetCard();
        return log;
    }

    public ReviewLogEntryPayload? UndoLast(DateTimeOffset utcNow)
    {
        var log = _queue.Undo(utcNow, CourseWorkspace.LocalDate(utcNow), $"undo-{Guid.NewGuid():N}");
        if (log is not null) ResetCard();
        return log;
    }

    private void ResetCard()
    {
        ShowingBack = false;
        Revealed = 0;
        ActiveCitationId = null;
    }
}
