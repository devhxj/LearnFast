using LearnFast.Contracts.Learning;
using LearnFast.Core.Scheduling;
using Xunit;

namespace LearnFast.Tests;

public sealed class ReviewQueueTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 23, 59, 30, TimeSpan.Zero);
    private const string Today = "2026-12-28";
    private const string Tomorrow = "2026-12-29";

    private static ReviewsSnapshotPayload NewCards(int count) => new()
    {
        Cards = Enumerable.Range(1, count).ToDictionary(i => $"n{i}", i => new FsrsCardStatePayload { CardId = $"n{i}" })
    };

    [Fact]
    public void DailyReviewInterleavesNewAndDueDeterministicallyWithoutEarlyLearning()
    {
        var snapshot = NewCards(3);
        foreach (var id in new[] { "r3", "r4", "r2", "r1" })
            snapshot.Cards[id] = new() { CardId = id, State = "review", DueUtc = Now, Stability = 5, LastReviewUtc = Now.AddDays(-7) };
        snapshot.Cards["wait"] = new() { CardId = "wait", State = "relearning", DueUtc = Now.AddSeconds(1) };
        snapshot.Cards["due"] = new() { CardId = "due", State = "learning", DueUtc = Now };
        var scheduler = new Fsrs6Scheduler();
        Assert.Equal(["due", "r1", "r2", "n1", "r3", "r4", "n2"],
            scheduler.BuildDailyQueue(snapshot, Now, Today, 2).Select(c => c.CardId));
        Assert.Equal(Now.AddSeconds(1), Fsrs6Scheduler.NextDue(snapshot, Now));
        Assert.Equal(["due", "wait", "r1", "r2", "r3", "r4"],
            scheduler.BuildDailyQueue(snapshot, Now.AddSeconds(1), Today, 0).Select(c => c.CardId));
    }

    [Fact]
    public void MidnightReplenishesLimitAndUndoRestoresPreviousDateEvenWithRepetitionAlreadyDue()
    {
        var queue = new ReviewQueue(NewCards(3) with { DailyNewCardLimit = 1 }, new Fsrs6Scheduler());
        queue.LoadDaily(Now, Today);
        Assert.Equal(1, queue.Remaining);
        var initial = queue.Current;
        var log = queue.Rate(1, Now, Today, "first");
        Assert.Equal(Now.AddMinutes(1), log!.After.DueUtc);
        Assert.Equal(1, queue.StudiedToday);
        Assert.Null(queue.Current);
        Assert.False(queue.Advance(Now.AddSeconds(29), Today));
        Assert.True(queue.Advance(Now.AddSeconds(30), Tomorrow));
        Assert.Equal(0, queue.StudiedToday);
        Assert.Equal("n2", queue.Current!.CardId);
        Assert.True(queue.Advance(Now.AddMinutes(1), Tomorrow));
        Assert.Equal("n2", queue.Current.CardId);
        Assert.Equal(2, queue.Remaining);
        queue.Rate(4, Now.AddMinutes(1), Tomorrow, "second");
        Assert.Equal("n1", queue.Current!.CardId);
        Assert.True(queue.Undo(Now.AddMinutes(1), Tomorrow, "undo2")!.IsUndo);
        Assert.Equal(Today, queue.Snapshot.LastNewCardLocalDate);
        Assert.Equal(0, queue.StudiedToday);
        Assert.Equal(2, queue.Remaining);
        queue.Undo(Now.AddMinutes(1), Tomorrow, "undo1");
        Assert.Same(initial, queue.Current);
        Assert.Null(queue.Snapshot.LastNewCardLocalDate);
        Assert.Equal(1, queue.Remaining);
        Assert.Null(queue.NextDueUtc);
        Assert.False(queue.CanUndo);
    }

    [Fact]
    public void FreeReviewCanExceedLimitButCountsTowardDailyAndReopenedQueues()
    {
        var queue = new ReviewQueue(NewCards(4), new Fsrs6Scheduler());
        queue.LoadDaily(Now, Today);
        queue.SetLimit(0, Now, Today);
        Assert.Null(queue.Current);
        queue.LoadFree(2);
        queue.Rate(3, Now, Today, "one");
        queue.Rate(4, Now, Today, "two");
        Assert.Equal(2, queue.StudiedToday);
        queue.SetLimit(3, Now, Today);
        var reopened = new ReviewQueue(queue.Snapshot, new Fsrs6Scheduler());
        reopened.LoadDaily(Now, Today);
        Assert.Equal(1, reopened.Remaining);
        Assert.Equal("n3", reopened.Current!.CardId);
        Assert.Equal(Now.AddMinutes(10), reopened.NextDueUtc);
        reopened.LoadFree(1);
        Assert.Equal("n3", reopened.Current!.CardId);
    }

    [Fact]
    public void AlreadyRequeuedCardCanOnlyBeUndoneOnce()
    {
        var queue = new ReviewQueue(NewCards(1), new Fsrs6Scheduler());
        queue.LoadDaily(Now, Today);
        queue.Rate(1, Now, Today, "a");
        Assert.True(queue.Advance(Now.AddMinutes(1), Today));
        queue.Undo(Now.AddMinutes(1), Today, "b");
        Assert.Equal(1, queue.Remaining);
        Assert.Equal("new", queue.Current!.State);
        Assert.Null(queue.Undo(Now.AddMinutes(2), Today, "c"));
    }

    [Fact]
    public void UndoOnlyRemovesTheDecayAdjustedCardContributionAfterAnExam()
    {
        var mastery = new BetaMasteryCalculator();
        var before = mastery.RecordAttempt(new(), 0.9, 1, false, "practice", Now.AddDays(-7));
        var queue = new ReviewQueue(NewCards(1), new Fsrs6Scheduler());
        queue.LoadDaily(Now, Today);
        var scored = mastery.RecordReview(before, queue.Rate(1, Now, Today, "card")!);
        Assert.Same(before, mastery.UndoReview(scored, before, scored));
        var later = Now.AddDays(4);
        var graded = mastery.RecordAttempt(scored, 0.75, 4, false, "exam", later);
        var expected = mastery.RecordAttempt(before, 0.75, 4, false, "exam", later);
        var actual = mastery.UndoReview(graded, before, scored)!;
        Assert.Equal(expected.Alpha, actual.Alpha, 11);
        Assert.Equal(expected.Beta, actual.Beta, 11);
        Assert.Equal(0, actual.FlashcardEvidenceCount);
        Assert.Equal(later, actual.LastDecayUtc);
    }
}
