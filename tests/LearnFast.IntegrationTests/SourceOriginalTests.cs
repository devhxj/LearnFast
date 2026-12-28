using System.Diagnostics;
using System.Text;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Git;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;
using Xunit;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.IntegrationTests;

/// <summary>原件留在独立临时课程内，片段测试使用自制阶跃采样，不会打开麦克风或扬声器。</summary>
public sealed class SourceOriginalTests
{
    [Fact]
    public async Task LateClipFromMp4WithIndexAtEndUsesAudioTrackAndExactDuration()
    {
        if (!OperatingSystem.IsLinux()) return;
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("lf-mp4-");
        try
        {
            // 自制静帧与单频测试信号。超过默认探测缓冲的普通 MP4 在不可定位的输入中会丢失整条音轨。
            var media = Path.Combine(dir.FullName, "第 2 课.MP4");
            using var encoder = Process.Start(new ProcessStartInfo("/usr/bin/ffmpeg")
            {
                UseShellExecute = false,
                ArgumentList =
                {
                    "-v", "error", "-nostdin", "-f", "lavfi", "-i", "color=c=white:size=240x136:rate=2:duration=16",
                    "-f", "lavfi", "-i", "sine=frequency=660:sample_rate=16000:duration=16",
                    "-map", "0:v", "-map", "1:a", "-c:v", "mpeg4", "-c:a", "aac", media
                }
            })!;
            await encoder.WaitForExitAsync(ct);
            Assert.Equal(0, encoder.ExitCode);
            var bytes = await File.ReadAllBytesAsync(media, ct);
            Assert.True(bytes.AsSpan().LastIndexOf("moov"u8) > bytes.AsSpan().IndexOf("mdat"u8));
            await File.WriteAllTextAsync(Path.ChangeExtension(media, ".srt"), "1\n00:00:12,500 --> 00:00:13,750\nLate excerpt\n", ct);
            var repo = new FileSystemCourseRepository(dir.FullName);
            var transcriber = new AudioIngestTranscriber(new NoTranscription(), repo);
            var source = await transcriber.TranscribeToSourceAsync("course", "recording", media, cancellationToken: ct);
            var clip = SourceAudioClip.FromPage("course", source, source.Pages.Single());
            using var worker = new InProcessIngestJobRunner();
            var reader = new FileSystemIngestService(repo, worker);
            using var wave = new MemoryStream(await reader.ReadAudioClipAsync(Assert.IsType<SourceAudioClip>(clip), ct));
            using var pcm = WavePcmReader.Open(wave);
            using var decoded = new MemoryStream();
            await pcm.CopyToAsync(decoded, ct);
            Assert.Equal(40_000, decoded.Length);
            Assert.True(decoded.ToArray().AsSpan().ContainsAnyExcept((byte)0));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task BatchPairsOnlyTheUsedSubtitleEvenIfItWasSelectedFirst()
    {
        var dir = Directory.CreateTempSubdirectory("lf-batch-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var media = Path.Combine(dir.FullName, "Lecture.wav");
            var subtitle = Path.ChangeExtension(media, ".srt");
            var alternate = Path.ChangeExtension(media, ".VTT");
            WriteSteps(media);
            await File.WriteAllTextAsync(subtitle, "1\n00:00:00,100 --> 00:00:00,900\nPrimary\n", ct);
            await File.WriteAllTextAsync(alternate, "WEBVTT\n\n00:00.100 --> 00:00.900\nAlternate\n", ct);
            var repo = new FileSystemCourseRepository(dir.FullName);
            using var worker = new InProcessIngestJobRunner();
            var reader = new MaterialBatchReader(new FileSystemIngestService(repo, worker),
                new AudioIngestTranscriber(new NoTranscription(), repo));
            var sources = await reader.ReadAsync("course", [subtitle, alternate, media, media, subtitle],
                firstNumber: 2, cancellationToken: ct);
            Assert.Equal(["Alternate", "Primary"], sources.Select(s => s.Pages.Single().Text));
            Assert.Null(sources[0].CompanionSubtitle);
            Assert.Equal("srt", sources[1].CompanionSubtitle!.Extension);
            Assert.Equal(["s3", "s4"], sources.Select(s => s.SourceId));
            Assert.Equal(2, Directory.EnumerateFiles(repo.GetCourseDirectory("course"), "source.json", SearchOption.AllDirectories).Count());
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task AudioWithSidecarKeepsBothOriginalsAndPlaysOnlyTheSelectedTimeRange()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("lf-audio-");
        try
        {
            var media = Path.Combine(dir.FullName, "Lesson 1.wav");
            var subtitle = Path.ChangeExtension(media, ".VTT");
            WriteSteps(media);
            await File.WriteAllTextAsync(Path.ChangeExtension(media, ".srt"), "no cues", ct);
            await File.WriteAllTextAsync(subtitle, "WEBVTT\n\n00:00.500 --> 00:00.750\nExact excerpt\n", ct);
            var repo = new FileSystemCourseRepository(dir.FullName);
            var transcriber = new AudioIngestTranscriber(new NoTranscription(), repo);
            var result = await transcriber.TranscribeToSourceAsync("course", "source", media, cancellationToken: ct);
            var page = Assert.Single(result.Pages);
            Assert.Equal("Exact excerpt", page.Text);
            Assert.Equal(Status.PendingCheck, page.Status);
            Assert.Equal("vtt", result.CompanionSubtitle!.Extension);
            Assert.Equal("wav", result.Original!.Extension);
            var root = repo.GetCourseDirectory("course");
            var raw = Path.Combine(root, "sources", "source", "raw");
            Assert.Equal(2, Directory.GetFiles(raw).Length);
            Assert.DoesNotContain(dir.FullName, await File.ReadAllTextAsync(Path.Combine(root, "sources", "source", "source.json"), ct));
            File.Delete(media);
            File.Delete(subtitle);
            var review = new IngestReviewState([result]);
            review.ConfirmAllEligiblePages();
            var saved = review.SelectedSource!;
            await repo.SaveSourceAsync("course", saved, ct);
            var loaded = (await repo.LoadSourceAsync("course", "source", ct))!;
            Assert.False(loaded.OriginalUnavailable);
            Assert.Equal(Status.Confirmed, loaded.Pages[0].Status);
            var clip = Assert.IsType<SourceAudioClip>(SourceAudioClip.FromPage("course", loaded, loaded.Pages[0]));
            Assert.Equal(.5, clip.StartSeconds);
            Assert.Equal(.75, clip.EndSeconds);
            using var worker = new InProcessIngestJobRunner();
            var reader = new FileSystemIngestService(repo, worker);
            if (OperatingSystem.IsLinux())
            {
                Assert.True(reader.SupportsAudioClips);
                var excerpt = await reader.ReadAudioClipAsync(clip, ct);
                using var stream = new MemoryStream(excerpt);
                using var pcm = WavePcmReader.Open(stream);
                using var decoded = new MemoryStream();
                await pcm.CopyToAsync(decoded, ct);
                Assert.Equal(8_000, decoded.Length);
                var bytes = decoded.ToArray();
                for (var i = 0; i < bytes.Length; i += 2) Assert.Equal((short)2400, BitConverter.ToInt16(bytes, i));
                await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAudioClipAsync(clip with { StartSeconds = 0 }, ct));
                using var cancelled = new CancellationTokenSource();
                cancelled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.ReadAudioClipAsync(clip, cancelled.Token));
            }

            // 同名字幕也是证据。媒体没有变化时，单独替换字幕同样必须撤销确认。
            var sidecar = Assert.Single(Directory.GetFiles(raw, "*.vtt"));
            var before = await File.ReadAllBytesAsync(sidecar, ct);
            await File.WriteAllTextAsync(sidecar, "changed", ct);
            var missing = (await repo.LoadSourceAsync("course", "source", ct))!;
            Assert.True(missing.OriginalUnavailable);
            Assert.Empty(SourceEvidence.ConfirmedPages(missing, ct));
            await Assert.ThrowsAsync<SourceOriginalChangedException>(() => repo.SaveSourceAsync("course", saved, ct));
            if (reader.SupportsAudioClips)
                await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAudioClipAsync(clip, ct));
            var recovered = new IngestReviewState([missing]);
            recovered.ConfirmAllEligiblePages();
            Assert.False(recovered.CanEnterPlanning());
            recovered.DetachUnavailableOriginal("source");
            Assert.False(recovered.CanEnterPlanning());
            recovered.ConfirmAllEligiblePages();
            Assert.True(recovered.CanEnterPlanning());
            Assert.Null(recovered.SelectedSource!.Original);
            Assert.Equal("Exact excerpt", recovered.SelectedPage!.Text);
            await File.WriteAllBytesAsync(sidecar, before, ct);
            Assert.False((await repo.LoadSourceAsync("course", "source", ct))!.OriginalUnavailable);
            var git = new GitCourseHistoryService();
            Assert.NotNull(git.CommitCourseSnapshot(root, "first"));
            using var history = new LibGit2Sharp.Repository(root);
            Assert.DoesNotContain(history.Index, e => e.Path.Contains("/raw/", StringComparison.Ordinal));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task ChangedOriginalDuringReviewStopsBeforePlanningAndPreservesManualCorrections()
    {
        var dir = Directory.CreateTempSubdirectory("lf-review-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var file = Path.Combine(dir.FullName, "lecture.srt");
            await File.WriteAllTextAsync(file, "1\n00:00:00,000 --> 00:00:02,000\nOriginal\n", ct);
            var page = new LearnFast.App.UI.Pages.MainPage { Runtime = runtime };
            await page.PrepareMaterialsAsync(null, [file]);
            var state = page.IngestState!;
            state.ReplaceText("s1", 1, "My edit");
            state.ConfirmAllEligiblePages();
            var archived = Assert.Single(Directory.EnumerateFiles(Path.Combine(dir.FullName, "data"), "*.srt", SearchOption.AllDirectories));
            await File.WriteAllTextAsync(archived, "another file", ct);
            await page.RunCookAsync(false);
            Assert.Equal(LearnFast.App.UI.Pages.MainPage.TabIngestReview, page.ActiveTabId);
            Assert.False(state.CanEnterPlanning());
            Assert.True(state.SelectedSource!.OriginalUnavailable);
            Assert.Equal("My edit", state.SelectedPage!.Text);
            Assert.Null(page.OutlineEditor);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task AdditionalRecordingNeedsReviewWithoutReplacingCourseOrNewCourseDraft()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("lf-extra-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var repo = runtime.CourseRepository;
            var sample = await runtime.OpenSampleCourseAsync(ct);
            var root = repo.GetCourseDirectory(sample.Id);
            var before = Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
                .ToDictionary(f => f, File.ReadAllText);
            var page = new MainPage { Runtime = runtime };
            await page.PrepareMaterialsAsync("Draft lesson", []);
            var draft = page.IngestState;
            var run = page.CookState;
            var media = Path.Combine(dir.FullName, "Lecture.wav");
            WriteSteps(media);
            await File.WriteAllTextAsync(Path.ChangeExtension(media, ".srt"), "1\n00:00:00,100 --> 00:00:00,900\nStagingWords\n", ct);
            await page.PrepareCourseAudioAsync(sample.Id, media);
            var review = page.IngestState!;
            var sourceId = Assert.Single(review.Sources).SourceId;
            Assert.NotSame(draft, review);
            Assert.False(review.CanEnterPlanning());
            await page.SaveCourseAudioAsync();
            Assert.DoesNotContain(sourceId, repo.ListSourceIds(sample.Id));
            Assert.Empty((await runtime.LibrarySearch.SearchAsync([sample], "StagingWords", ct)).Sources);
            review.ReplaceText(sourceId, 1, "EditedTranscript");
            review.ConfirmAllEligiblePages();
            Assert.True(review.CanEnterPlanning());
            await Task.WhenAll(page.SaveCourseAudioAsync(), page.SaveCourseAudioAsync());
            Assert.Equal(MainPage.TabShare, page.ActiveTabId);
            Assert.Same(draft, page.IngestState);
            Assert.Same(run, page.CookState);
            var saved = (await repo.LoadSourceAsync(sample.Id, sourceId, ct))!;
            Assert.False(saved.OriginalUnavailable);
            Assert.Equal("EditedTranscript", Assert.Single(SourceEvidence.ConfirmedPages(saved, ct)).Text);
            var indexed = await runtime.RetrievalService.SearchAsync(sample.Id, "EditedTranscript", cancellationToken: ct);
            Assert.Contains(indexed, hit => hit.SourceId == sourceId);
            Assert.Empty((await runtime.LibrarySearch.SearchAsync([sample], "StagingWords", ct)).Sources);
            foreach (var (file, text) in before)
                Assert.Equal(text, await File.ReadAllTextAsync(file, ct));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    private sealed class DeferredReader : IIngestJobRunner
    {
        public TaskCompletionSource<CancellationToken> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<(bool Succeeded, IReadOnlyList<IngestWorkerResponse> Responses, int? ExitCode)> RunSingleJobAsync(
            IngestWorkerRequest request, TimeSpan timeout, Action<IngestWorkerResponse>? onProgress = null,
            CancellationToken cancellationToken = default)
        {
            Started.SetResult(cancellationToken);
            // 模拟一个不能立刻打断的解码器，切页之后仍发出一次进度和结果。
            await Release.Task.WaitAsync(timeout);
            onProgress?.Invoke(new(request.JobId, "progress", 1, 1));
            return (false, [], 1);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancelledReadReleasesOnlyItsOwnFilesAndCannotStealTheCurrentPage(bool navigate)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("lf-cancel-import-");
        try
        {
            var reader = new DeferredReader();
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), ingestWorker: reader, useFakeAi: true);
            var file = Path.Combine(dir.FullName, "Lecture.srt");
            await File.WriteAllTextAsync(file, "1\n00:00:00,100 --> 00:00:00,900\nStagingWords\n", ct);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse };
            var pending = page.PrepareMaterialsAsync(null, [file]);
            var token = await reader.Started.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
            if (navigate) page.NavigateTo(MainPage.TabSettings);
            else page.CancelMaterialRead();
            Assert.True(token.IsCancellationRequested);
            if (!navigate) await page.PrepareMaterialsAsync("Replacement", []);
            reader.Release.SetResult();
            await pending;
            Assert.Equal(navigate ? MainPage.TabSettings : MainPage.TabIngestReview, page.ActiveTabId);
            if (navigate) Assert.Null(page.IngestState);
            else Assert.Equal("Replacement", page.IngestState!.SelectedSource!.Title);
            var courses = Path.Combine(runtime.DataDirectory, "Courses");
            Assert.Equal(navigate ? 0 : 1, Directory.GetDirectories(courses).Length);
            Assert.True(File.Exists(file));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    private static void WriteSteps(string path)
    {
        using var writer = new BinaryWriter(File.Create(path), Encoding.ASCII);
        writer.Write("RIFF"u8);
        writer.Write(36 + 32000);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(16000);
        writer.Write(32000);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(32000);
        for (var i = 0; i < 16000; i++) writer.Write((short)(i is >= 8000 and < 12000 ? 2400 : -1500));
    }

    private sealed class NoTranscription : ISpeechRecognizer
    {
        public IAsyncEnumerable<SpeechTranscriptSegment> StreamAsync(Stream pcm16kMonoStream, string language = "auto",
            IReadOnlyList<string>? hotwords = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<IReadOnlyList<SpeechTranscriptSegment>> TranscribeAsync(string mediaFilePath, string language = "auto",
            IReadOnlyList<string>? hotwords = null, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("使用同名有效字幕时不应调用转写服务。");
    }
}
