using System.Diagnostics;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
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
            await resumed.SaveExamAsync();
            resumed.StartExam();
            await resumed.SaveExamAsync();
            var another = await CourseWorkspace.OpenAsync(runtime, manifest.Id, now);
            if (!another.HasActiveExam || another.ExamHistory.Count != 1 ||
                another.ExamHistory[0].ExamId != exam.Instance.ExamId || another.Exam!.Instance.ExamId == exam.Instance.ExamId)
                throw new InvalidDataException("exam history");
            await CheckRubricsAsync(runtime, manifest.Id, ct);
        }
        finally { dir.Delete(true); }
    }

    /// <summary>跑通源生成细则、嵌套草稿和逐项评分。只使用自检目录与离线客户端。</summary>
    private static async Task CheckRubricsAsync(DesktopAppRuntime runtime, string courseId, CancellationToken ct)
    {
        var question = new LearnFast.Contracts.Course.ExercisePayload
        {
            Id = "written", TopicId = "sample", Type = LearnFastDomainConstants.ExerciseTypes.OpenEnded, Prompt = "请举例说明。",
            RubricCriteria = [new("idea", "定义", 3), new("case", "举例", 1)]
        };
        var session = new ExamSessionState(new() { ExamId = "assessment", CourseId = courseId, QuestionIds = [question.Id] },
            new Dictionary<string, LearnFast.Contracts.Course.ExercisePayload> { [question.Id] = question });
        session.SetDraftAnswer(question.Id, "例子");
        if (!session.BeginAssessment()) throw new InvalidDataException("assessment");
        var card = session.AssessmentCard(question.Id);
        card.UpdateRubricInput("case", "1");
        session.SaveRubricDraft(card);
        await runtime.CourseRepository.SaveExamAsync(courseId, session.Instance, ct);
        var saved = await runtime.CourseRepository.LoadExamAsync(courseId, session.Instance.ExamId, ct);
        if (saved?.RubricDrafts?[question.Id]["case"] != "1") throw new InvalidDataException("rubric draft");
        session = new ExamSessionState(saved, session.Exercises);
        session.ScoreRubric(question.Id, await runtime.OpenEndedGrader.GradeAsync(question, card.InputText, true, cancellationToken: ct));
        session.Submit(runtime.Grading);
        await runtime.CourseRepository.SaveExamAsync(courseId, session.Instance, ct);
        var report = await runtime.CourseRepository.LoadExamAsync(courseId, session.Instance.ExamId, ct);
        if (report?.Results[question.Id].Assessment is not { UsedMultiGrader: true, Criteria.Count: 2 })
            throw new InvalidDataException("rubric report");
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
        using var asr = new HybridSpeechRecognizer(() => new() { ConfirmAutoDictation = false }, dataDirectory: Environment.CurrentDirectory);
        clock.Restart();
        var final = false;
        await foreach (var segment in asr.StreamAsync(pcm, cancellationToken: timeout.Token))
        {
            final |= segment.IsFinal && segment.EndSeconds > 0;
            Console.WriteLine($"[G5] Zipformer final={segment.IsFinal} t={clock.ElapsedMilliseconds}ms chars={segment.Text.Length}");
        }
        if (!final) throw new InvalidDataException("Zipformer");
        using var automatic = new HybridSpeechRecognizer(() => new(), dataDirectory: Environment.CurrentDirectory);
        using var silence = new MemoryStream(new byte[5 * Pcm16Mono.BytesPerSecond]);
        if (await automatic.StreamAsync(silence, cancellationToken: timeout.Token).AnyAsync(timeout.Token))
            throw new InvalidDataException("Digital silence");
        // 前置完整的 25 秒静音块。确认时应略过静音，后续可引用的原始位置保持不变。
        const int leadSeconds = SpeechPcmFormat.TranscriptionBlockSeconds;
        using var padded = new MemoryStream();
        padded.Position = leadSeconds * Pcm16Mono.BytesPerSecond;
        wav.Position = 0;
        using (var samples = WavePcmReader.Open(wav))
            await samples.CopyToAsync(padded, timeout.Token);
        padded.Position = 0;
        var expectedEnd = padded.Length / (double)Pcm16Mono.BytesPerSecond;
        var confirmed = await automatic.StreamAsync(padded, "zh", cancellationToken: timeout.Token)
            .Where(part => part.IsFinal).ToListAsync(timeout.Token);
        if (confirmed is not [{ StartSeconds: leadSeconds }] || confirmed[0].EndSeconds != expectedEnd)
            throw new InvalidDataException("SenseVoice silence offset");
        Console.WriteLine($"[G5] Digital silence empty, confirmed segment {leadSeconds}–{expectedEnd:F3}s");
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
        await CheckNarrationAsync(engine, timeout.Token);
        return 0;
    }

    /// <summary>使用同一模型合成两段，第一段含换行。按首段时长模拟播放，测量到下一段就绪仍需等待多久。</summary>
    private static async Task CheckNarrationAsync(LocalSpeechWorker engine, CancellationToken ct)
    {
        var temp = Directory.CreateTempSubdirectory("learnfast-narration-");
        try
        {
            var config = new EnhancerProviderCardPayload { Enabled = true, ProviderType = "local", Voice = "0" };
            using var service = new TtsService(() => config, temp.FullName, engine);
            string[] parts = ["今天我们学习三角函数。\n请在纸上画一个圆。", "再画一条半径。"];
            var audio = new List<byte[]>();
            var timer = Stopwatch.StartNew();
            await foreach (var (index, stream) in service.NarrateAsync(parts, ct))
            {
                var wait = timer.ElapsedMilliseconds;
                if (index != audio.Count || WavePcmReader.DurationSeconds(stream) is not { } duration || duration <= 0)
                    throw new InvalidDataException("Kokoro sequence");
                Console.WriteLine($"[G5] Narration part={index + 1} wait={wait}ms audio={duration:F3}s");
                audio.Add(await ReadAsync(stream));
                if (index == 0) await Task.Delay(TimeSpan.FromSeconds(duration), ct);
                timer.Restart();
            }
            if (audio.Count != parts.Length || audio[0].AsSpan().SequenceEqual(audio[1]))
                throw new InvalidDataException("Kokoro sequence");
            timer.Restart();
            await foreach (var (index, stream) in service.NarrateAsync(parts, ct))
            {
                var replay = await ReadAsync(stream);
                if (!replay.AsSpan().SequenceEqual(audio[index])) throw new InvalidDataException("Kokoro cache");
            }
            if (service.CacheHits != parts.Length || service.CacheMisses != parts.Length)
                throw new InvalidDataException("Kokoro cache");
            Console.WriteLine($"[G5] Narration cache={service.CacheHits}/{parts.Length} replay={timer.ElapsedMilliseconds}ms");

            async Task<byte[]> ReadAsync(Stream stream)
            {
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, ct);
                return copy.ToArray();
            }
        }
        finally { temp.Delete(true); }
    }
}
