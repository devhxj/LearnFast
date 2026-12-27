using System.Text;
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
    private static readonly UTF8Encoding Utf8NoBom = new(false);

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
        catch (Exception ex)
        {
            SetStatusAndRefresh(ex.Message);
        }
    }

    private void RunBackgroundSave(Func<Task> saveAction)
    {
        _ = ExecuteBackgroundSaveAsync(saveAction);
    }

    private async Task ExecuteBackgroundSaveAsync(Func<Task> saveAction)
    {
        try
        {
            await saveAction();
        }
        catch (Exception ex)
        {
            SetStatusAndRefresh(ex.Message);
        }
    }

    private async Task ReadAloudCurrentStepAsync()
    {
        if (_runtime is null || StudyState is null)
        {
            SetStatusAndRefresh(DiagnosticLocalizer.Format("tts_disabled"));
            return;
        }

        var parts = StudyState.CurrentBlocks
            .Select(TtsService.BuildSpeakableTextForBlock)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        var text = string.Join(" ", parts);
        await SynthesizePreviewTextAsync(text);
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
        var config = _runtime.EnhancersConfig;
        var next = config.WithCard(id, update(config.Card(id)));
        RunBackgroundSave(() => _runtime.SaveEnhancersConfigAsync(next));
        _workflowVersion.Value++;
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
        if (!local && (!LearnFast.Infrastructure.Llm.LlmEndpoint.TryValidatePublicHttpsUri(url, out _) || string.IsNullOrWhiteSpace(model)))
        {
            SetStatusAndRefresh(AppStrings.Get("settings.replace_key"));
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
            ProviderType = local ? "local" : "online", OnlineConsent = !local && same && card.OnlineConsent
        });
    }

    private async Task GenerateIllustrationAsync(string description)
    {
        if (_runtime is null || !_runtime.BuildCapabilitySnapshot().ImageGenerationAvailable || string.IsNullOrWhiteSpace(description)) return;
        var path = await _runtime.FileDialogs.PickSaveFileAsync(AppStrings.Get("share.image_gen_title"), "illustration.png", "png");
        if (string.IsNullOrEmpty(path)) return;
        var image = await _runtime.Enhancers.GenerateImageAsync(description);
        if (image is null || !image.AsSpan().StartsWith([ (byte)137, (byte)80, (byte)78, (byte)71, (byte)13, (byte)10, (byte)26, (byte)10 ]))
            throw new InvalidDataException("PNG");
        await File.WriteAllBytesAsync(path, image);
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

        var sourceId = $"aud_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
        var source = await _runtime.AudioTranscriber.TranscribeToSourceAsync(
            courseId,
            sourceId,
            path,
            Path.GetFileNameWithoutExtension(path));
        SetStatusAndRefresh(AppStrings.Format("action.saved", source.SourceId));
    }

    private async Task ExportLfpackAsync(bool includeProgress)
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

        await _runtime.Lfpack.ExportAsync(courseId, path, includeProgress);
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
        if (_runtime is null || _reading || _cooking is not null) return;
        if (string.IsNullOrWhiteSpace(fileUrl)) { SetStatusAndRefresh(AppStrings.Get("action.lms_url")); return; }
        _reading = true;
        var directory = Directory.CreateTempSubdirectory("learnfast-lms-");
        try
        {
            var granted = DateTimeOffset.UtcNow;
            var path = interactive
                ? await DesktopSchoolBrowser.DownloadAsync(platform, fileUrl, directory.FullName, _runtime.FileDialogs,
                    AppStrings.Get("phase3.pick_download"), CancellationToken.None)
                : await LmsMaterialReader.DownloadAsync(fileUrl, directory.FullName, CancellationToken.None);
            if (path is null) { SetStatusAndRefresh(AppStrings.Get("action.cancelled")); return; }
            var id = $"c-{Guid.NewGuid():N}";
            SourceManifestPayload source;
            if (Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
            {
                var text = await File.ReadAllTextAsync(path);
                var result = await _runtime.LmsSync.SyncFilesAsync(id, platform, new Uri(fileUrl).GetLeftPart(UriPartial.Authority),
                    granted, DateTimeOffset.UtcNow, [new("file", platform, fileUrl, "text/plain", text)]);
                if (result.SyncedSourceIds.Count != 1) throw new InvalidDataException(result.Message);
                source = await _runtime.CourseRepository.LoadSourceAsync(id, result.SyncedSourceIds[0]) ?? throw new InvalidDataException();
            }
            else
            {
                var raw = await _runtime.Ingest.IngestSourceAsync(id, $"lms_{platform}_file", path, title: platform);
                source = raw with
                {
                    TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted,
                    SourceKind = LearnFastDomainConstants.SourceKinds.LmsFile,
                    Pages = raw.Pages.Select(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed
                        ? p with { Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck } : p).ToArray()
                };
                await _runtime.CourseRepository.SaveSourceAsync(id, source);
            }
            BeginReview(id, [source]);
        }
        finally { _reading = false; directory.Delete(true); }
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
        await File.WriteAllTextAsync(path, ics, Utf8NoBom);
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

        var md = CourseExporter.ExportCourseMarkdown(manifest, topics);
        await File.WriteAllTextAsync(path, md, Utf8NoBom);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private async Task ExportExamHtmlAsync()
    {
        if (_runtime is null || ExamState is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_exam"));
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.export_exam"),
            $"{ExamState.Instance.ExamId}.html",
            "html");
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var manifest = await _runtime.CourseRepository.LoadManifestAsync(ExamState.Instance.CourseId);
        if (manifest is null)
        {
            SetStatusAndRefresh(AppStrings.Get("action.no_course"));
            return;
        }

        var html = CourseExporter.ExportPrintableExamHtml(manifest, ExamState.Instance, ExamState.Exercises, includeAnswerKey: true);
        await File.WriteAllTextAsync(path, html, Utf8NoBom);
        SetStatusAndRefresh(AppStrings.Format("action.saved", path));
    }

    private async Task ExportAnkiCsvAsync()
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
            AppStrings.Get("phase3.export_anki"),
            $"{courseId}-cards.csv",
            "csv");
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

        var csv = CourseExporter.ExportFlashcardsCsv(cards);
        await File.WriteAllTextAsync(path, csv, Utf8NoBom);
        var tsvPath = Path.ChangeExtension(path, ".tsv");
        await File.WriteAllTextAsync(tsvPath, CourseExporter.ExportFlashcardsAnkiTsv(cards), Utf8NoBom);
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
            ["csv"]);
        if (string.IsNullOrWhiteSpace(path))
        {
            SetStatusAndRefresh(AppStrings.Get("action.cancelled"));
            return;
        }

        var info = new FileInfo(path);
        if (info.Length > MaxImportCsvBytes)
        {
            SetStatusAndRefresh($"CSV file exceeds limit ({MaxImportCsvBytes / (1024 * 1024)} MB).");
            return;
        }

        var text = await File.ReadAllTextAsync(path, Encoding.UTF8);
        var imported = await new FlashcardImportService(_runtime.CourseRepository, _runtime.Grading)
            .ImportAsync(Path.GetFileNameWithoutExtension(path), text);
        await OpenCourseAsync(imported.Manifest.Id, TabReview);
        SetStatusAndRefresh(AppStrings.Format("action.imported_cards", imported.Count, Path.GetFileName(path)));
    }

    private async Task FitFsrsWeightsAsync()
    {
        if (_runtime is null)
        {
            DispatchUi(() =>
            {
                _liveFsrsFit = FsrsParameterFitter.Fit([]);
                _workflowVersion.Value++;
            });
            return;
        }

        var courseId = ResolveTargetCourseId();
        var logs = new List<ReviewLogEntryPayload>();
        if (!string.IsNullOrWhiteSpace(courseId))
        {
            var logPath = Path.Combine(_runtime.CourseRepository.GetCourseDirectory(courseId), "reviews.jsonl");
            if (File.Exists(logPath))
            {
                foreach (var line in await File.ReadAllLinesAsync(logPath))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        var entry = System.Text.Json.JsonSerializer.Deserialize(line, LearnFast.Contracts.Serialization.ContractsJsonContext.Default.ReviewLogEntryPayload);
                        if (entry is not null) logs.Add(entry);
                    }
                    catch (System.Text.Json.JsonException)
                    {
                        // 跳过损坏日志行而不中断拟合。
                    }
                }
            }
        }

        var fit = FsrsParameterFitter.Fit(logs);
        DispatchUi(() =>
        {
            _liveFsrsFit = fit;
            _workflowVersion.Value++;
        });
    }

    private void ResetFsrsWeights()
    {
        DispatchUi(() =>
        {
            _liveFsrsFit = new FsrsFitResultPayload(
                true,
                0,
                30,
                0.0,
                0.0,
                true,
                Fsrs6Scheduler.DefaultWeights.ToArray(),
                AppStrings.Get("action.fsrs_reset"));
            _statusBanner.Value = AppStrings.Get("action.fsrs_reset");
            _workflowVersion.Value++;
        });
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
