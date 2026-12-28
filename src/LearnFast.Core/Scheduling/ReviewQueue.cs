using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Scheduling;

/// <summary>单课复习调度。调用方提供 UTC 时钟、本地日期及日志编号，持久化每次操作后的快照和日志。</summary>
/// <remarks>普通复习按本地日历限流。自由复习显式选卡，可超出当日额度，但首次评分仍计入当日用量。</remarks>
public sealed class ReviewQueue
{
    private sealed record UndoPoint(ReviewLogEntryPayload Log, int NewCount, string? Date);
    private readonly Stack<UndoPoint> _undo = new();
    private readonly List<FsrsCardStatePayload> _queue = [];
    private readonly IFsrsScheduler _standard;
    private IFsrsScheduler _scheduler;
    private string _date = "";
    private int? _sessionLimit;

    public ReviewQueue(ReviewsSnapshotPayload snapshot, IFsrsScheduler standard)
    {
        Snapshot = snapshot;
        _standard = standard;
        _scheduler = PersonalDecay is { } decay ? Fsrs6Scheduler.ForPersonalDecay(decay) : standard;
    }

    public ReviewsSnapshotPayload Snapshot { get; private set; }
    public int DailyLimit => _sessionLimit ?? Fsrs6Scheduler.DailyNewLimit(Snapshot);
    public int StudiedToday => Fsrs6Scheduler.StudiedToday(Snapshot, _date);
    public double? PersonalDecay => FsrsParameterFitter.ValidDecay(Snapshot.PersonalDecay);
    public DateTimeOffset? NextDueUtc { get; private set; }
    public bool IsFree { get; private set; }
    public int Remaining => _queue.Count;
    public int Completed { get; private set; }
    public FsrsCardStatePayload? Current => _queue.Count == 0 ? null : _queue[0];
    public bool CanUndo => _undo.Count != 0;

    /// <summary>增量改课只改变卡片集合。保留已评分的状态、当日额度和当前卡，撤销栈不能越过已经移除的卡片。</summary>
    public void Reconcile(IEnumerable<string> cardIds, DateTimeOffset utcNow, string date)
    {
        var cards = cardIds.ToDictionary(id => id, id => Snapshot.Cards.GetValueOrDefault(id)
            ?? new FsrsCardStatePayload { CardId = id, DueUtc = utcNow }, StringComparer.Ordinal);
        if (cards.Count == Snapshot.Cards.Count && cards.Keys.All(Snapshot.Cards.ContainsKey)) return;
        var retained = _undo.TakeWhile(point => cards.ContainsKey(point.Log.CardId)).ToArray();
        _undo.Clear();
        foreach (var point in retained.Reverse()) _undo.Push(point);
        Snapshot = Snapshot with { Cards = cards };
        _queue.RemoveAll(card => !cards.ContainsKey(card.CardId));
        Rebuild(utcNow, date, Current);
    }

    public void LoadDaily(DateTimeOffset utcNow, string date, int? limit = null)
    {
        _sessionLimit = limit is { } value ? Math.Max(0, value) : null;
        IsFree = false;
        Completed = 0;
        Rebuild(utcNow, date);
    }

    public void LoadFree(int count)
    {
        IsFree = true;
        Completed = 0;
        _queue.Clear();
        // 先选从未见过或上次复习最久远的卡，连续开始短批次时不会总是看到编号最小的几张。
        _queue.AddRange(Snapshot.Cards.Values.OrderBy(c => c.LastReviewUtc)
            .ThenBy(c => c.CardId, StringComparer.Ordinal).Take(Math.Max(1, count)));
    }

    public void SetLimit(int limit, DateTimeOffset utcNow, string date)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        _sessionLimit = null;
        Snapshot = Snapshot with { DailyNewCardLimit = limit };
        if (!IsFree) Rebuild(utcNow, date, Current);
    }

    public void SetPersonalDecay(double? value, DateTimeOffset utcNow, string date)
    {
        var decay = FsrsParameterFitter.ValidDecay(value);
        Snapshot = Snapshot with { PersonalDecay = decay };
        _scheduler = decay.HasValue ? Fsrs6Scheduler.ForPersonalDecay(decay) : _standard;
        if (!IsFree) Rebuild(utcNow, date, Current);
    }

    /// <summary>每秒调用仅比较日期和下一个到期时间。自动补入卡片时保留正在阅读的卡片。</summary>
    public bool Advance(DateTimeOffset utcNow, string date)
    {
        if (_date == date && !(NextDueUtc <= utcNow)) return false;
        if (_date != date && !IsFree) Completed = 0;
        Rebuild(utcNow, date, Current);
        return true;
    }

    public ReviewLogEntryPayload? Rate(int rating, DateTimeOffset utcNow, string date, string entryId)
    {
        if (Current is not { } current) return null;
        var (next, log) = _scheduler.Review(current, rating, utcNow, entryId);
        _undo.Push(new(log, Snapshot.NewCardsStudiedToday, Snapshot.LastNewCardLocalDate));
        if (current.State == "new")
        {
            var count = Fsrs6Scheduler.StudiedToday(Snapshot, date);
            Snapshot = Snapshot with
            {
                LastNewCardLocalDate = date,
                NewCardsStudiedToday = count == int.MaxValue ? count : count + 1
            };
        }
        Replace(next);
        _queue.RemoveAt(0);
        if (_date != date && !IsFree) Completed = 0;
        Completed++;
        // 队列已经按比例穿插，不要在每次评分后重新分配，否则剩下的新卡会被一直推迟。
        if (_date != date || NextDueUtc <= utcNow) Rebuild(utcNow, date);
        else if (NextDueUtc is null || next.DueUtc < NextDueUtc) NextDueUtc = next.DueUtc;
        return log;
    }

    public ReviewLogEntryPayload? Undo(DateTimeOffset utcNow, string date, string entryId)
    {
        if (!_undo.TryPop(out var point)) return null;
        var (restored, undo) = Fsrs6Scheduler.Undo(point.Log, utcNow, entryId);
        Snapshot = Snapshot with { NewCardsStudiedToday = point.NewCount, LastNewCardLocalDate = point.Date };
        Replace(restored);
        Completed = Math.Max(0, Completed - 1);
        Rebuild(utcNow, date);
        // 计时器可能已重新排入这张卡，撤销只能留下一个副本。自由复习的未到期卡也应可重评。
        _queue.RemoveAll(card => card.CardId == restored.CardId);
        _queue.Insert(0, restored);
        return undo;
    }

    private void Rebuild(DateTimeOffset utcNow, string date, FsrsCardStatePayload? pinned = null)
    {
        _date = date;
        NextDueUtc = Fsrs6Scheduler.NextDue(Snapshot, utcNow);
        if (IsFree) return;
        _queue.Clear();
        _queue.AddRange(_scheduler.BuildDailyQueue(Snapshot, utcNow, date, DailyLimit));
        if (pinned is not null && _queue.Remove(pinned)) _queue.Insert(0, pinned);
    }

    private void Replace(FsrsCardStatePayload card) =>
        Snapshot = Snapshot with { Cards = new(Snapshot.Cards, StringComparer.Ordinal) { [card.CardId] = card } };
}
