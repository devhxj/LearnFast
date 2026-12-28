using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class DictationTranscriptTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1, 1)]
    [InlineData(5, 1)]
    [InlineData(6, 2)]
    [InlineData(12, 4)]
    [InlineData(32, 4)]
    public void OfflineInferenceLeavesCapacityForTheDesktop(int processors, int threads) =>
        Assert.Equal(threads, SpeechInferenceBudget.OfflineThreads(processors));

    [Fact]
    public void ConfirmationOnlyPreloadsWhenThereIsEnoughHeadroom()
    {
        const long gib = 1024L * 1024 * 1024;
        Assert.False(SpeechInferenceBudget.CanPreload(2, 8 * gib, 7 * gib, gib));
        Assert.False(SpeechInferenceBudget.CanPreload(8, 4 * gib - 1, 3 * gib, gib));
        Assert.True(SpeechInferenceBudget.CanPreload(8, 4 * gib, 3 * gib, 2 * gib));
        Assert.False(SpeechInferenceBudget.CanPreload(8, 4 * gib, 3 * gib, 2 * gib + 1));
        Assert.False(SpeechInferenceBudget.CanPreload(8, 4 * gib, 7 * gib, 3 * gib + 1));
        Assert.True(SpeechInferenceBudget.CanPreload(8, 8 * gib, 0, 0));
    }

    [Theory]
    [InlineData("auto", true, false, true)]
    [InlineData("auto", false, false, false)]
    [InlineData("en", false, true, true)]
    [InlineData("zh", true, true, true)]
    public void ProbeRequiresConfirmationOnlyForFixedLanguages(string language, bool accuracy, bool required, bool used)
    {
        var root = Directory.CreateTempSubdirectory("learnfast-dictation-");
        try
        {
            var live = root.CreateSubdirectory("live");
            var offline = root.CreateSubdirectory("offline");
            foreach (var part in new[] { "encoder", "decoder", "joiner" })
                File.WriteAllText(Path.Combine(live.FullName, $"{part}-epoch-99-avg-1.int8.onnx"), "model");
            File.WriteAllText(Path.Combine(live.FullName, "tokens.txt"), "tokens");
            File.WriteAllText(Path.Combine(offline.FullName, "tokens.txt"), "tokens");
            var config = new AsrConfigPayload
            {
                Language = language, ConfirmAutoDictation = accuracy,
                LocalModelDir = live.FullName, OfflineModelDir = offline.FullName
            };
            var absent = SherpaOnnxRuntimeProbe.Probe(config);
            Assert.Equal(required, absent.NeedsConfirmation);
            Assert.Equal(!required, absent.ModelFilesPresent);
            Assert.Null(absent.ConfirmationDirectory);
            Assert.Equal(required ? "missing_final_model" : null, (absent with { RuntimeLibraryPresent = true }).Diagnostic);
            File.WriteAllText(Path.Combine(offline.FullName, "model.int8.onnx"), "model");
            var installed = SherpaOnnxRuntimeProbe.Probe(config);
            Assert.True(installed.ModelFilesPresent);
            Assert.Equal(used ? offline.FullName : null, installed.ConfirmationDirectory);
            Assert.Equal(live.FullName, installed.StreamingDirectory);
        }
        finally { root.Delete(true); }
    }

    private static readonly SpeechTranscriptSegment First = new("one", true, 0, 1);
    private static readonly SpeechTranscriptSegment Second = new("two", true, 1, 2);
    private static IAsyncEnumerable<SpeechTranscriptSegment> Live() =>
        new SpeechTranscriptSegment[] { new("o", false), First, new("t", false, 1, 1.5), Second }.ToAsyncEnumerable();

    [Fact]
    public async Task ConfirmationReplacesPreviewAndPreservesDeliberatelyRepeatedWords()
    {
        var transcript = new DictationTranscript();
        var previews = new List<string>();
        var final = new SpeechTranscriptSegment[] { new("好", true, 0, 1), new("好", true, 1, 2) };
        var received = new List<SpeechTranscriptSegment>();
        await foreach (var part in DictationTranscript.ConfirmAsync(Live(), _ => final.ToAsyncEnumerable(), false, cancellationToken: Ct))
        {
            var view = transcript.Update(part);
            if (part.IsFinal) received.Add(part);
            else
            {
                previews.Add(view);
                Assert.Empty(transcript.Text);
            }
        }
        Assert.Equal(["o", "one", "one t", "one two"], previews);
        Assert.Equal(final, received);
        Assert.Equal("好 好", transcript.Text);
    }

    [Fact]
    public async Task QuietSpeechWithoutPreviewCanStillBeConfirmed()
    {
        var parts = await DictationTranscript.ConfirmAsync(AsyncEnumerable.Empty<SpeechTranscriptSegment>(),
            _ => new[] { First }.ToAsyncEnumerable(), false, cancellationToken: Ct).ToListAsync(Ct);
        Assert.Equal(First, Assert.Single(parts));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EmptyConfirmationFallsBackOnlyWhenLanguageIsAutomatic(bool required)
    {
        var empty = new SpeechTranscriptSegment[] { new("partial", false), new(" ", true) };
        var parts = await DictationTranscript.ConfirmAsync(Live(), _ => empty.ToAsyncEnumerable(), required, cancellationToken: Ct).ToListAsync(Ct);
        var finals = parts.Where(p => p.IsFinal).ToList();
        if (required) Assert.Empty(finals);
        else Assert.Equal([First, Second], finals);
    }

    [Fact]
    public async Task WorkerFailureDiscardsPartialConfirmationAndPreservesOriginalTimestamps()
    {
        var parts = await DictationTranscript.ConfirmAsync(Live(), _ => FailingWorker(), false, cancellationToken: Ct).ToListAsync(Ct);
        Assert.Equal([First, Second], parts.Where(p => p.IsFinal));
        Assert.DoesNotContain(parts, p => p.Text == "incomplete");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            DictationTranscript.ConfirmAsync(Live(), _ => FailingWorker(), true, cancellationToken: Ct).ToListAsync(Ct).AsTask());
    }

    [Fact]
    public async Task CancellationDuringPipeFailureNeverCommitsTheFallback()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var transcript = new DictationTranscript();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var part in DictationTranscript.ConfirmAsync(Live(), _ => FailingWorker(cancel), false, cancellationToken: cancel.Token))
                transcript.Update(part);
        });
        Assert.True(cancel.IsCancellationRequested);
        Assert.Empty(transcript.Text);
    }

    [Fact]
    public async Task FailedCaptureNeverStartsConfirmation()
    {
        var called = false;
        await Assert.ThrowsAsync<InvalidDataException>(() => DictationTranscript.ConfirmAsync(FailingWorker(), _ =>
        {
            called = true;
            return Live();
        }, false, cancellationToken: Ct).ToListAsync(Ct).AsTask());
        Assert.False(called);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmedSilenceDiscardsFalsePositivesBeforeStartingAnotherWorker(bool voice)
    {
        var transcript = new DictationTranscript();
        var events = new List<string>();
        await foreach (var part in DictationTranscript.ConfirmAsync(Live(), _ =>
        {
            events.Add("confirm");
            return AsyncEnumerable.Empty<SpeechTranscriptSegment>();
        }, false, _ =>
        {
            events.Add("prepare");
            return ValueTask.FromResult(voice);
        }, Ct))
        {
            transcript.Update(part);
            if (!part.IsFinal) events.Add("preview");
        }
        Assert.Equal(["preview", "preview", "preview", "preview", "prepare"], events.Take(5));
        Assert.Equal(voice, events.Contains("confirm"));
        Assert.Equal(voice ? "one two" : "", transcript.Text);
    }

    private static async IAsyncEnumerable<SpeechTranscriptSegment> FailingWorker(CancellationTokenSource? cancel = null)
    {
        yield return new("incomplete", true, 0, 1);
        await Task.Yield();
        cancel?.Cancel();
        throw new InvalidDataException("worker failed");
    }
}
