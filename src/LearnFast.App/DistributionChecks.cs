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

    /// <summary>从安装包走完整工具协议、两段审批、持久化和 Git 提交，覆盖 NativeAOT 元数据。</summary>
    public static async Task CookAsync(CancellationToken ct)
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-cook-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var source = await runtime.Ingest.CreateTopicSeedAsync("course", "seed", "参考角", "终边与 x 轴所夹的锐角。", cancellationToken: ct);
            var runner = runtime.CreateCookOrchestrator([source]);
            var request = new LearnFast.Infrastructure.Cook.CookPipelineRequest
            {
                CourseId = "course", RunId = "smoke", Sources = [source], CapabilitiesProvider = runtime.BuildCapabilitySnapshot
            };
            var plan = await runner.RunAsync(request, ct);
            if (plan.EndReason != "awaiting_outline_approval") throw new InvalidDataException(plan.PauseReason);
            var result = await runner.RunAsync(request with { OutlineApproved = true }, ct);
            if (result.TopicsReady <= 0 || result.EndReason != LearnFastDomainConstants.RunEndReasons.Completed ||
                string.IsNullOrEmpty(result.GitCommitSha)) throw new InvalidDataException(result.PauseReason);
        }
        finally
        {
            // Windows 上 Git 对象文件带只读属性。仅清理本次运行创建的独立临时目录。
            foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
                if (file.IsReadOnly) file.IsReadOnly = false;
            dir.Delete(true);
        }
    }

    public static async Task<int> SpeechAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var clock = Stopwatch.StartNew();
        // 此自检由用户或 CI 显式启动，从命令所在目录的 models 读取测试权重。图形程序只在受管目录发现模型。
        var engine = new LocalSpeechWorker(() => null, Environment.CurrentDirectory);
        var audio = await engine.SynthesizeWavAsync("今天我们学习三角函数。请在纸上画一个圆。", "0", 1.0, timeout.Token);
        Console.WriteLine($"[G5] Kokoro cold={clock.ElapsedMilliseconds}ms wav={audio.Length}B");
        using var wav = new MemoryStream(audio);
        using var pcm = WavePcmReader.Open(wav);
        using var asr = new HybridSpeechRecognizer(() => new(), dataDirectory: Environment.CurrentDirectory);
        clock.Restart();
        var final = false;
        await foreach (var segment in asr.StreamAsync(pcm, cancellationToken: timeout.Token))
        {
            final |= segment.IsFinal && segment.EndSeconds > 0;
            Console.WriteLine($"[G5] Zipformer final={segment.IsFinal} t={clock.ElapsedMilliseconds}ms chars={segment.Text.Length}");
        }
        if (!final) throw new InvalidDataException("Zipformer");
        // 使用不含扩展名提示的 WAV 字节流，让系统解码器完成格式探测、混声与重采样。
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
