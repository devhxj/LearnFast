using System.Diagnostics;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.Contracts;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App;

/// <summary>解压后的二进制验收。临时课程库与用户数据完全隔离，语音权重按需单独检查。</summary>
internal static class DistributionChecks
{
    public static async Task SampleAsync(CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-smoke-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var manifest = await runtime.OpenSampleCourseAsync(ct);
            var now = DateTimeOffset.UtcNow;
            var course = await CourseWorkspace.OpenAsync(runtime, manifest.Id, now);
            if (course.Study is null || course.Practice.Count == 0 || !course.Study.TryNextStep()) throw new InvalidDataException("study");
            foreach (var item in course.Topics.SelectMany(t => t.Exercises))
                if (runtime.Grading.SelfCheckAnswerKey(item).Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
                    throw new InvalidDataException(item.Id);
            course.Review.Flip();
            await course.SaveReviewAsync(course.Review.RateCurrent(3, now) ?? throw new InvalidDataException("review"));
            await course.SaveReviewAsync(course.Review.UndoLast(now) ?? throw new InvalidDataException("undo"));
            course.StartExam();
            var exam = course.Exam ?? throw new InvalidDataException("exam");
            exam.TickSeconds(1);
            await course.SaveExamAsync();
            var resumed = await CourseWorkspace.OpenAsync(runtime, manifest.Id, now);
            if (resumed.Exam?.Instance.RemainingSeconds != exam.Instance.RemainingSeconds ||
                resumed.Exam.Submit(runtime.Grading).MaxScore <= 0) throw new InvalidDataException("resume");
        }
        finally { dir.Delete(true); }
    }

    public static async Task<int> SpeechAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var clock = Stopwatch.StartNew();
        var engine = new LocalSpeechWorker(() => null);
        var audio = await engine.SynthesizeWavAsync("今天我们学习三角函数。请在纸上画一个圆。", "0", 1.0, timeout.Token);
        Console.WriteLine($"[G5] Kokoro cold={clock.ElapsedMilliseconds}ms wav={audio.Length}B");
        using var wav = new MemoryStream(audio);
        using var pcm = WavePcmReader.Open(wav);
        using var asr = new HybridSpeechRecognizer(() => new());
        clock.Restart();
        var final = false;
        await foreach (var segment in asr.StreamAsync(pcm, cancellationToken: timeout.Token))
        {
            final |= segment.IsFinal && segment.EndSeconds > 0;
            Console.WriteLine($"[G5] Zipformer final={segment.IsFinal} t={clock.ElapsedMilliseconds}ms chars={segment.Text.Length}");
        }
        if (!final) throw new InvalidDataException("Zipformer");
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllBytesAsync(path, audio, timeout.Token);
            clock.Restart();
            var segments = await asr.TranscribeAsync(path, cancellationToken: timeout.Token);
            if (segments.Count == 0 || segments[0].EndSeconds <= 0) throw new InvalidDataException("SenseVoice");
            Console.WriteLine($"[G5] SenseVoice cold={clock.ElapsedMilliseconds}ms segments={segments.Count}");
        }
        finally { File.Delete(path); }
        return 0;
    }
}
