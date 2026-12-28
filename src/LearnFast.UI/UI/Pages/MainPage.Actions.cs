using System.Text;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Export;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Speech;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Lms;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// <see cref="MainPage"/> 的增强模型、分享包与三期工具动作接线（统一经 <see cref="DiagnosticLocalizer"/> 本地化诊断码，
/// 并确保全部异步回调经 UI 调度器写回 AwAUI 线程亲和 <c>State&lt;T&gt;</c> 且无未观察异常）。
/// </summary>
public sealed partial class MainPage
{
    private const long MaxImportCsvBytes = 10L * 1024 * 1024;

    public string? ActiveCourseId { get => _course?.Manifest.Id ?? field; init; }

    private string? ResolveTargetCourseId() =>
        !string.IsNullOrWhiteSpace(ActiveCourseId)
            ? ActiveCourseId
            : StudyState?.Manifest.Id ?? ExamState?.Instance.CourseId;

    private void DispatchUi(Action update)
    {
        if (_dispatcher is { } dispatcher)
        {
            if (dispatcher.CheckAccess()) update();
            else dispatcher.Post(update);
        }
        else if (_runtime is not null)
        {
            _runtime.EventBus.DispatchToUi(update);
        }
        else
        {
            update();
        }
    }

    private void SetStatusAndRefresh(string message) => DispatchUi(() =>
    {
        _statusBanner.Value = message;
        _workflowVersion.Value++;
    });

    /// <summary>统一触发界面异步动作：集中捕获异常并经 UI 线程回显状态栏，杜绝未观察任务异常。</summary>
    private void RunUiAction(Func<Task> action)
    {
        if (_dataRetired || _dataRequest is not null) return;
        Interlocked.Increment(ref _activeActions);
        _ = ExecuteUiActionAsync(action);
    }

    private async Task ExecuteUiActionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (TtsUnavailableException ex)
        {
            SetStatusAndRefresh(DiagnosticLocalizer.Format(ex.Code, ex.Message));
        }
        catch (SpeechUnavailableException ex)
        {
            SetStatusAndRefresh(DiagnosticLocalizer.Format(ex.Code, ex.Message));
        }
        catch (CookRunChangedException)
        {
            SetStatusAndRefresh(AppStrings.Get("outline.conflict"));
        }
        catch (ExamChangedException)
        {
            // 活动试卷由 ExamView 提供重新打开按钮，避免同时出现两份警告。
            DispatchUi(() =>
            {
                if (ActiveTabId == TabExam && ExamState?.HasConflict == true) _workflowVersion.Value++;
                else SetStatusAndRefresh(AppStrings.Get("exam.history_changed"));
            });
        }
        catch (ProgressChangedException)
        {
            SetStatusAndRefresh(AppStrings.Get("study.progress_changed"));
        }
        catch (Exception ex)
        {
            SetStatusAndRefresh(ex.Message);
        }
        finally
        {
            // 等待本次操作排入 UI 队列的最后一个回调。它仍可能触发下一次落盘或打开课程。
            DispatchUi(() => Interlocked.Decrement(ref _activeActions));
        }
    }

    private readonly HashSet<Task> _pendingSaves = [];

    /// <summary>先在 UI 线程捕获学习和设置快照。这里只跟踪不依赖界面回调的本地写入，不能传入对话框或模型请求。</summary>
    private void RunBackgroundSave(Func<Task> saveAction) => RunUiAction(() => TrackLocalSaveAsync(saveAction()));

    private async Task TrackLocalSaveAsync(Task save)
    {
        lock (_pendingSaves) _pendingSaves.Add(save);
        try { await save.ConfigureAwait(false); }
        finally { lock (_pendingSaves) _pendingSaves.Remove(save); }
    }

    private void FinishLocalSaves()
    {
        Task[] pending;
        lock (_pendingSaves) pending = [.. _pendingSaves];
        if (pending.Length == 0) return;
        // 窗口销毁后将立即解除目录写锁并退出。等待原始写入任务，不能等待需要 UI 调度的状态提示。
        try { Task.WhenAll(pending).GetAwaiter().GetResult(); }
        catch (Exception ex)
        {
            // 此时已无可操作的窗口，不输出文件名或可能含私人资料的异常正文。
            Console.Error.WriteLine($"[save] {ex.GetType().Name}");
        }
    }

    private CancellationTokenSource? _reading;
    private FilmPlayback? _narratedFilm;

    private void StopReading()
    {
        if (_reading is not { } session) return;
        _reading = null;
        session.Cancel();
        _narratedFilm?.EndNarration(false);
        _narratedFilm = null;
        _workflowVersion.Value++;
    }

    private async Task ReadAloudCurrentStepAsync()
    {
        if (_runtime is not { } runtime || StudyState is not { } study) return;
        var plan = StudyNarration.Plan(study);
        if (plan.Count == 0) { SetStatusAndRefresh(DiagnosticLocalizer.Format("empty_text")); return; }
        StopReading();
        var session = _reading = new CancellationTokenSource();
        var ct = session.Token;
        var sentences = plan.Select(part => part.Text).ToArray();
        _workflowVersion.Value++;
        try
        {
            await foreach (var (index, stream) in runtime.Tts.NarrateAsync(sentences, ct).ConfigureAwait(false))
            {
                var part = plan[index];
                ct.ThrowIfCancellationRequested();
                if (part.Film is { } film)
                {
                    var duration = WavePcmReader.DurationSeconds(stream);
                    DispatchUi(() =>
                    {
                        if (_reading != session || StudyState != study) return;
                        _narratedFilm = film;
                        var reduced = study.Mode == StudyWalkMode.Reading ||
                            CurrentMotion != AwA.Arc.ArcMotionLevel.Full;
                        film.Narrate(part.Scene, duration, reduced);
                    });
                }
                await DesktopAudio.PlayAsync(stream, ct).ConfigureAwait(false);
                if (part.Film is not null) DispatchUi(() =>
                {
                    if (_reading != session) return;
                    _narratedFilm?.EndNarration(true);
                    _narratedFilm = null;
                });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            DispatchUi(() =>
            {
                if (_reading == session) StopReading();
                session.Dispose();
            });
        }
    }

    private Task PreviewTtsAsync() =>
        SynthesizePreviewTextAsync(AppStrings.Get("app.tagline"));

    private async Task SynthesizePreviewTextAsync(string text)
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(DiagnosticLocalizer.Format("tts_disabled"));
            return;
        }

        var speed = _runtime.EnhancersConfig.Tts.Speed;
        foreach (var sentence in TtsService.SplitSentences(text))
        {
            await using var stream = await _runtime.Tts.SynthesizeAsync(sentence, string.Empty, speed);
            await DesktopAudio.PlayAsync(stream);
        }
    }

    private void UpdateEnhancer(string id, Func<EnhancerProviderCardPayload, EnhancerProviderCardPayload> update)
    {
        if (_runtime is null) return;
        var runtime = _runtime;
        RunUiAction(async () =>
        {
            await runtime.UpdateEnhancerAsync(id, update);
            DispatchUi(() => _workflowVersion.Value++);
        });
    }

    private void ToggleEnhancer(string id) => UpdateEnhancer(id, card => card with
    {
        Enabled = !card.Enabled,
        ProviderType = card.ProviderType == "disabled" ? (id == "tts" ? "local" : "online") : card.ProviderType
    });

    private void ToggleEnhancerConsent(string id) => UpdateEnhancer(id, card => card with { OnlineConsent = !card.OnlineConsent });

    private void SaveProvider(string id, string endpoint, string model, string key, string voice)
    {
        if (_runtime is null) return;
        var old = _runtime.EnhancersConfig.Card(id);
        var url = endpoint.Trim().TrimEnd('/');
        var local = id == "tts" && url.Length == 0;
        if (!local && (!LearnFast.Infrastructure.Llm.LlmEndpoint.TryValidatePublicHttpsUri(url, out var uri) ||
            uri is not { Query.Length: 0, Fragment.Length: 0 } || string.IsNullOrWhiteSpace(model)))
        {
            SetStatusAndRefresh(AppStrings.Get("settings.invalid_provider"));
            return;
        }
        var same = old.Endpoint?.TrimEnd('/') == url;
        if (!local && string.IsNullOrWhiteSpace(key) && (!same || string.IsNullOrWhiteSpace(old.ApiKey)))
        {
            SetStatusAndRefresh(AppStrings.Get("settings.replace_key"));
            return;
        }
        UpdateEnhancer(id, card => card with
        {
            Endpoint = local ? null : url, Model = model.Trim(), Voice = string.IsNullOrWhiteSpace(voice) ? null : voice.Trim(),
            ApiKey = local ? null : string.IsNullOrWhiteSpace(key) ? old.ApiKey : key.Trim(),
            ProviderType = local ? "local" : "online", OnlineConsent = !local && same && card.OnlineConsent &&
                card.Model == model.Trim() && string.IsNullOrWhiteSpace(key)
        });
    }

    private async Task GenerateIllustrationAsync(string description)
    {
        if (_runtime is null || !_runtime.BuildVisualCapabilities().ImageGenerationAvailable || string.IsNullOrWhiteSpace(description)) return;
        var path = await _runtime.FileDialogs.PickSaveFileAsync(AppStrings.Get("share.image_gen_title"), "illustration.png", "png");
        if (string.IsNullOrEmpty(path)) return;
        var image = await _runtime.Enhancers.GenerateArtworkAsync(description);
        if (image is null) throw new InvalidDataException(AppStrings.Get("cover.failed"));
        await _runtime.Exports.WriteBytesAsync(path, image.Png);
        SetStatusAndRefresh(AppStrings.Format("action.saved", Path.GetFileName(path)));
    }

    private async Task TranscribeAudioAsync()
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(DiagnosticLocalizer.Format("asr_disabled"));
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var path = await _runtime.FileDialogs.PickOpenFileAsync(
            AppStrings.Get("share.transcribe_audio"),
            AudioIngestTranscriber.Extensions);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        await PrepareCourseAudioAsync(courseId, path);
    }

    private async Task ExportLfpackAsync(LfpackExportOptions options)
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("share.export_lfpack"),
            $"{courseId}.lfpack",
            "lfpack");
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        if (_course is { } course && course.Manifest.Id == courseId && options.IncludeProgress)
            await course.FlushAsync();
        await _runtime.Lfpack.ExportAsync(courseId, path, options);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private async Task ImportLfpackAsync()
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var path = await _runtime.FileDialogs.PickOpenFileAsync(
            AppStrings.Get("share.import_lfpack"),
            ["lfpack"]);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var manifest = await _runtime.Lfpack.ImportAsync(path);
        await OpenCourseAsync(manifest.Id);
        SetStatusAndRefresh(AppStrings.Format("action.imported_pack", manifest.Title));
    }

    private async Task SyncLmsAsync(string platform, string fileUrl, bool interactive = false)
    {
        if (_runtime is not { } runtime) return;
        if (string.IsNullOrWhiteSpace(fileUrl)) { SetStatusAndRefresh(AppStrings.Get("action.lms_url")); return; }
        await ReadMaterialsAsync(async (id, ct) =>
        {
            var directory = Directory.CreateTempSubdirectory("learnfast-lms-");
            try
            {
                var granted = DateTimeOffset.UtcNow;
                var path = interactive
                    ? await DesktopSchoolBrowser.DownloadAsync(platform, fileUrl, directory.FullName, runtime.FileDialogs,
                        AppStrings.Get("phase3.pick_download"), ct)
                    : await LmsMaterialReader.DownloadAsync(fileUrl, directory.FullName, ct);
                if (path is null) return null;
                SourceManifestPayload source;
                if (Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
                {
                    var text = await File.ReadAllTextAsync(path, ct);
                    var result = await runtime.LmsSync.SyncFilesAsync(id, platform, new Uri(fileUrl).GetLeftPart(UriPartial.Authority),
                        granted, DateTimeOffset.UtcNow, [new("file", platform, fileUrl, "text/plain", text)], cancellationToken: ct);
                    if (result.SyncedSourceIds.Count != 1) throw new InvalidDataException(result.Message);
                    source = await runtime.CourseRepository.LoadSourceAsync(id, result.SyncedSourceIds[0], ct) ?? throw new InvalidDataException();
                }
                else
                {
                    var raw = await runtime.Ingest.IngestSourceAsync(id, $"lms_{platform}_file", path, title: platform, cancellationToken: ct);
                    source = raw with
                    {
                        TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted,
                        // 文件类型决定原件路径和引用定位。学校来源通过信任等级标记，保留真实格式。
                        Pages = raw.Pages.Select(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed
                            ? p with { Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck } : p).ToArray()
                    };
                    await runtime.CourseRepository.SaveSourceAsync(id, source, ct);
                }
                return new([source]);
            }
            finally { directory.Delete(true); }
        });
    }

    private async Task ExportIcsAsync()
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.calendar_export_ics"),
            "learnfast-calendar.ics",
            "ics");
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var ics = StudyCalendarBuilder.ExportIcs(CalendarEvents ?? [], DateTimeOffset.UtcNow);
        await _runtime.Exports.WriteTextAsync(path, ics);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private async Task ExportMarkdownAsync()
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        // 先在 UI/STA 线程弹出保存对话框，避免在后台异步续延的 MTA 线程上调用 Win32 GetSaveFileNameW。
        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.export_md"),
            $"{courseId}.md",
            "md");
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var manifest = await _runtime.CourseRepository.LoadManifestAsync(courseId);
        if (manifest is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var topics = new List<TopicFilePayload>();
        foreach (var summary in manifest.Topics)
        {
            var topic = await _runtime.CourseRepository.LoadTopicAsync(courseId, summary.Id);
            if (topic is not null) topics.Add(topic);
        }

        var labels = PrintLabels();
        var md = await Task.Run(() => CourseExporter.ExportCourseMarkdown(manifest, topics, labels));
        await _runtime.Exports.WriteTextAsync(path, md);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private static ExportLabels PrintLabels()
    {
        // 保存对话框和后台排版期间可能切换界面语言。标题、题型和出处使用同一个语言快照。
        var culture = AppStrings.CurrentCulture;
        string Label(string id) => AppStrings.GetForCulture(id, culture);
        return new ExportLabels
        {
            Key = Label("exam.key"), Exercises = Label("print.exercises"),
            FormulaSheet = Label("print.formulas"), Glossary = Label("print.glossary"),
            References = Label("print.sources"), ExamDate = Label("print.exam_date"),
            Language = Label("print.language"),
            ExerciseKind = type => Label("exercise.kind." + type),
            Summary = (count, total) => string.Format(System.Globalization.CultureInfo.InvariantCulture, Label("print.summary"), count, total),
            QuestionTitle = (number, points) => string.Format(System.Globalization.CultureInfo.InvariantCulture, Label("exam.question"), number, points),
            Location = locator =>
            {
                using var selected = AppStrings.PushScopedCulture(culture);
                return SourceLabel.Location(locator);
            }
        };
    }

    private async Task ExportExamHtmlAsync(bool answers)
    {
        // 对话框打开期间可以切换课程。题序、分值和题面来自点击当时同一张试卷。
        if (_runtime is null || _course is not { } course || course.PrintableExam is not { QuestionSnapshot: { } questions } paper
            || answers && !CourseExporter.CanExportAnswers(paper))
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_exam"));
            return;
        }
        var manifest = course.Manifest;
        var labels = PrintLabels();
        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get(answers ? "phase3.export_exam_key" : "phase3.export_exam"),
            paper.ExamId + (answers ? "-answers.html" : ".html"), "html");
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var html = await Task.Run(() => CourseExporter.ExportPrintableExamHtml(manifest, paper, questions, answers, labels));
        await _runtime.Exports.WriteTextAsync(path, html);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private async Task ExportCardsAsync(bool anki)
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var extension = anki ? "tsv" : "csv";
        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get(anki ? "phase3.export_anki" : "phase3.export_csv"),
            $"{courseId}-cards.{extension}", extension);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var manifest = await _runtime.CourseRepository.LoadManifestAsync(courseId);
        if (manifest is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var cards = new List<CardPayload>();
        foreach (var summary in manifest.Topics)
        {
            var topic = await _runtime.CourseRepository.LoadTopicAsync(courseId, summary.Id);
            if (topic is not null) cards.AddRange(topic.Cards);
        }

        var text = anki ? CourseExporter.ExportFlashcardsAnkiTsv(cards) : CourseExporter.ExportFlashcardsCsv(cards);
        await _runtime.Exports.WriteTextAsync(path, text);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private async Task ImportCsvAsync()
    {
        if (_runtime is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var path = await _runtime.FileDialogs.PickOpenFileAsync(
            AppStrings.Get("phase3.import_csv"),
            ["csv", "tsv"]);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var info = new FileInfo(path);
        if (info.Length > MaxImportCsvBytes)
        {
            SetStatusAndRefresh(AppStrings.Format("phase3.cards_limit", MaxImportCsvBytes / (1024 * 1024)));
            return;
        }

        var text = await File.ReadAllTextAsync(path, new UTF8Encoding(false, true));
        var title = Path.GetFileNameWithoutExtension(path);
        var importer = new FlashcardImportService(_runtime.CourseRepository, _runtime.Grading);
        var imported = Path.GetExtension(path).Equals(".tsv", StringComparison.OrdinalIgnoreCase)
            ? await importer.ImportAnkiAsync(title, text) : await importer.ImportAsync(title, text);
        await OpenCourseAsync(imported.Manifest.Id, TabReview);
        SetStatusAndRefresh(AppStrings.Format("action.imported_cards", imported.Count, Path.GetFileName(path)));
    }

    private int _fitVersion;

    private async Task FitFsrsWeightsAsync()
    {
        if (_course is not { } course)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var version = ++_fitVersion;
        var fit = await course.FitReviewsAsync();
        DispatchUi(() =>
        {
            // 迟到的计算结果不能覆盖恢复默认、再次拟合或切换课程后的选择。
            if (_course != course || version != _fitVersion) return;
            _liveFsrsFit = fit;
            if (fit.Succeeded)
                ApplyDecay(course, fit.UsedDefaultWeights ? null : fit.FittedWeights[20]);
            _workflowVersion.Value++;
        });
    }

    private void ResetFsrsWeights()
    {
        if (_course is not { } course) return;
        ++_fitVersion;
        _liveFsrsFit = null;
        ApplyDecay(course, null);
        _statusBanner.Value = AppStrings.Get("action.fsrs_reset");
        _workflowVersion.Value++;
    }

    private void ApplyDecay(CourseWorkspace course, double? value)
    {
        course.Review.SetPersonalDecay(value, DateTimeOffset.UtcNow);
        RunBackgroundSave(() => course.SaveReviewAsync());
    }

    private async Task CapturePhotoForCourseAsync()
    {
        if (_runtime is null || !_runtime.MediaCapture.IsCameraCaptureAvailable)
        {
            SetStatusAndRefresh(AppStrings.Get("action.camera_unavailable"));
            return;
        }

        var photoPath = await _runtime.MediaCapture.CapturePhotoAsync(AppStrings.Get("new_course.capture_photo"));
        if (string.IsNullOrWhiteSpace(photoPath))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        DispatchUi(() =>
        {
            _statusBanner.Value = AppStrings.Format("action.saved", Path.GetFileName(photoPath));
            AddFile(photoPath);
            _workflowVersion.Value++;
        });
    }
}
