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

namespace LearnFast.App.UI.Pages;

/// <summary>
/// <see cref="MainPage"/> 的增强模型、分享包与三期工具动作接线（统一经 <see cref="DiagnosticLocalizer"/> 本地化诊断码）。
/// </summary>
public sealed partial class MainPage
{
    public string? ActiveCourseId { get; init; }

    private string? ResolveTargetCourseId() =>
        !string.IsNullOrWhiteSpace(ActiveCourseId)
            ? ActiveCourseId
            : StudyState?.Manifest.Id ?? ExamState?.Instance.CourseId;

    private async Task ReadAloudCurrentStepAsync()
    {
        if (_runtime is null || StudyState is null)
        {
            _statusBanner.Value = DiagnosticLocalizer.Format("tts_disabled");
            _workflowVersion.Value++;
            return;
        }

        var parts = StudyState.CurrentBlocks
            .Select(TtsService.BuildSpeakableTextForBlock)
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToList();
        var text = string.Join(" ", parts);
        await SynthesizePreviewTextAsync(text).ConfigureAwait(false);
    }

    private Task PreviewTtsAsync() =>
        SynthesizePreviewTextAsync(AppStrings.Get("app.tagline"));

    private async Task SynthesizePreviewTextAsync(string text)
    {
        if (_runtime is null)
        {
            _statusBanner.Value = DiagnosticLocalizer.Format("tts_disabled");
            _workflowVersion.Value++;
            return;
        }

        try
        {
            await using var stream = await _runtime.Tts.SynthesizeAsync(text, string.Empty).ConfigureAwait(false);
            _statusBanner.Value = AppStrings.Format("action.tts_ready", stream.Length);
        }
        catch (TtsUnavailableException ex)
        {
            _statusBanner.Value = DiagnosticLocalizer.Format(ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            _statusBanner.Value = ex.Message;
        }

        _workflowVersion.Value++;
    }

    private void ToggleEnhancer(string id)
    {
        if (_runtime is null)
        {
            return;
        }

        var cfg = _runtime.EnhancersConfig;
        var next = id switch
        {
            "vision" => cfg with { Vision = ToggleCardEnabled(cfg.Vision) },
            "image_gen" => cfg with { ImageGeneration = ToggleCardEnabled(cfg.ImageGeneration) },
            "online_asr" => cfg with { OnlineAsr = ToggleCardEnabled(cfg.OnlineAsr) },
            "tts" => cfg with { Tts = ToggleCardEnabled(cfg.Tts) },
            _ => cfg
        };
        _ = _runtime.SaveEnhancersConfigAsync(next);
        _workflowVersion.Value++;
    }

    private void ToggleEnhancerConsent(string id)
    {
        if (_runtime is null)
        {
            return;
        }

        var cfg = _runtime.EnhancersConfig;
        var next = id switch
        {
            "vision" => cfg with { Vision = cfg.Vision with { OnlineConsent = !cfg.Vision.OnlineConsent } },
            "image_gen" => cfg with { ImageGeneration = cfg.ImageGeneration with { OnlineConsent = !cfg.ImageGeneration.OnlineConsent } },
            "online_asr" => cfg with { OnlineAsr = cfg.OnlineAsr with { OnlineConsent = !cfg.OnlineAsr.OnlineConsent } },
            "tts" => cfg with { Tts = cfg.Tts with { OnlineConsent = !cfg.Tts.OnlineConsent } },
            _ => cfg
        };
        _ = _runtime.SaveEnhancersConfigAsync(next);
        _workflowVersion.Value++;
    }

    private static EnhancerProviderCardPayload ToggleCardEnabled(EnhancerProviderCardPayload card)
    {
        var enabled = !card.Enabled;
        var nextType = !enabled
            ? "disabled"
            : string.Equals(card.ProviderType, "disabled", StringComparison.OrdinalIgnoreCase)
                ? "local"
                : card.ProviderType;
        return card with { Enabled = enabled, ProviderType = nextType };
    }

    private async Task TranscribeAudioAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = DiagnosticLocalizer.Format("asr_disabled");
            _workflowVersion.Value++;
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickOpenFileAsync(
            AppStrings.Get("share.transcribe_audio"),
            ["wav", "mp3", "m4a", "flac"]).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        try
        {
            var sourceId = $"aud_{DateTimeOffset.UtcNow:yyyyMMddHHmmss}";
            var source = await _runtime.AudioTranscriber.TranscribeToSourceAsync(
                courseId,
                sourceId,
                path,
                Path.GetFileNameWithoutExtension(path)).ConfigureAwait(false);
            _statusBanner.Value = AppStrings.Format("action.saved", source.SourceId);
        }
        catch (SpeechUnavailableException ex)
        {
            _statusBanner.Value = DiagnosticLocalizer.Format(ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            _statusBanner.Value = ex.Message;
        }

        _workflowVersion.Value++;
    }

    private async Task ExportLfpackAsync(bool includeProgress)
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("share.export_lfpack"),
            $"{courseId}.lfpack",
            "lfpack").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        try
        {
            await _runtime.Lfpack.ExportAsync(courseId, path, includeProgress).ConfigureAwait(false);
            _statusBanner.Value = AppStrings.Format("action.saved", path);
        }
        catch (Exception ex)
        {
            _statusBanner.Value = ex.Message;
        }

        _workflowVersion.Value++;
    }

    private async Task ImportLfpackAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickOpenFileAsync(
            AppStrings.Get("share.import_lfpack"),
            ["lfpack"]).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        try
        {
            var manifest = await _runtime.Lfpack.ImportAsync(path).ConfigureAwait(false);
            _statusBanner.Value = AppStrings.Format("action.imported_pack", manifest.Title);
        }
        catch (Exception ex)
        {
            _statusBanner.Value = ex.Message;
        }

        _workflowVersion.Value++;
    }

    private void SyncLmsNotice(string platform)
    {
        _statusBanner.Value = AppStrings.Format("action.lms_deferred", platform);
        _workflowVersion.Value++;
    }

    private async Task ExportIcsAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.calendar_export_ics"),
            "learnfast-calendar.ics",
            "ics").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        var ics = StudyCalendarBuilder.ExportIcs(CalendarEvents ?? [], DateTimeOffset.UtcNow);
        await File.WriteAllTextAsync(path, ics, new UTF8Encoding(false)).ConfigureAwait(false);
        _statusBanner.Value = AppStrings.Format("action.saved", path);
        _workflowVersion.Value++;
    }

    private async Task ExportMarkdownAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var manifest = await _runtime.CourseRepository.LoadManifestAsync(courseId).ConfigureAwait(false);
        if (manifest is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.export_md"),
            $"{courseId}.md",
            "md").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        var topics = new List<TopicFilePayload>();
        foreach (var summary in manifest.Topics)
        {
            var topic = await _runtime.CourseRepository.LoadTopicAsync(courseId, summary.Id).ConfigureAwait(false);
            if (topic is not null) topics.Add(topic);
        }

        var md = CourseExporter.ExportCourseMarkdown(manifest, topics);
        await File.WriteAllTextAsync(path, md, new UTF8Encoding(false)).ConfigureAwait(false);
        _statusBanner.Value = AppStrings.Format("action.saved", path);
        _workflowVersion.Value++;
    }

    private async Task ExportExamHtmlAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_exam");
            _workflowVersion.Value++;
            return;
        }

        if (ExamState is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_exam");
            _workflowVersion.Value++;
            return;
        }

        var manifest = await _runtime.CourseRepository.LoadManifestAsync(ExamState.Instance.CourseId).ConfigureAwait(false);
        if (manifest is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.export_exam"),
            $"{ExamState.Instance.ExamId}.html",
            "html").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        var html = CourseExporter.ExportPrintableExamHtml(manifest, ExamState.Instance, ExamState.Exercises, includeAnswerKey: true);
        await File.WriteAllTextAsync(path, html, new UTF8Encoding(false)).ConfigureAwait(false);
        _statusBanner.Value = AppStrings.Format("action.saved", path);
        _workflowVersion.Value++;
    }

    private async Task ExportAnkiCsvAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var courseId = ResolveTargetCourseId();
        if (string.IsNullOrWhiteSpace(courseId))
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var manifest = await _runtime.CourseRepository.LoadManifestAsync(courseId).ConfigureAwait(false);
        if (manifest is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickSaveFileAsync(
            AppStrings.Get("phase3.export_anki"),
            $"{courseId}-cards.csv",
            "csv").ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        var cards = new List<CardPayload>();
        foreach (var summary in manifest.Topics)
        {
            var topic = await _runtime.CourseRepository.LoadTopicAsync(courseId, summary.Id).ConfigureAwait(false);
            if (topic is not null) cards.AddRange(topic.Cards);
        }

        var csv = CourseExporter.ExportFlashcardsCsv(cards);
        await File.WriteAllTextAsync(path, csv, new UTF8Encoding(false)).ConfigureAwait(false);
        var tsvPath = Path.ChangeExtension(path, ".tsv");
        await File.WriteAllTextAsync(tsvPath, CourseExporter.ExportFlashcardsAnkiTsv(cards), new UTF8Encoding(false)).ConfigureAwait(false);
        _statusBanner.Value = AppStrings.Format("action.saved", path);
        _workflowVersion.Value++;
    }

    private async Task ImportCsvAsync()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("action.no_course");
            _workflowVersion.Value++;
            return;
        }

        var path = await _runtime.FileDialogs.PickOpenFileAsync(
            AppStrings.Get("phase3.import_csv"),
            ["csv"]).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(path))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        var text = await File.ReadAllTextAsync(path, Encoding.UTF8).ConfigureAwait(false);
        var cards = CourseExporter.ImportFlashcardsCsv(text);
        _statusBanner.Value = AppStrings.Format("action.imported_cards", cards.Count, Path.GetFileName(path));
        _workflowVersion.Value++;
    }

    private async Task FitFsrsWeightsAsync()
    {
        if (_runtime is null)
        {
            _liveFsrsFit = FsrsParameterFitter.Fit([]);
            _workflowVersion.Value++;
            return;
        }

        var courseId = ResolveTargetCourseId();
        var logs = new List<ReviewLogEntryPayload>();
        if (!string.IsNullOrWhiteSpace(courseId))
        {
            var logPath = Path.Combine(_runtime.CourseRepository.GetCourseDirectory(courseId), "reviews.jsonl");
            if (File.Exists(logPath))
            {
                foreach (var line in await File.ReadAllLinesAsync(logPath).ConfigureAwait(false))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    var entry = System.Text.Json.JsonSerializer.Deserialize(line, LearnFast.Contracts.Serialization.ContractsJsonContext.Default.ReviewLogEntryPayload);
                    if (entry is not null) logs.Add(entry);
                }
            }
        }

        _liveFsrsFit = FsrsParameterFitter.Fit(logs);
        _workflowVersion.Value++;
    }

    private void ResetFsrsWeights()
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
    }

    private async Task CapturePhotoForCourseAsync()
    {
        if (_runtime is null || !_runtime.MediaCapture.IsCameraCaptureAvailable)
        {
            _statusBanner.Value = AppStrings.Get("action.camera_unavailable");
            _workflowVersion.Value++;
            return;
        }

        var photoPath = await _runtime.MediaCapture.CapturePhotoAsync(AppStrings.Get("new_course.capture_photo")).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(photoPath))
        {
            _statusBanner.Value = AppStrings.Get("action.cancelled");
            _workflowVersion.Value++;
            return;
        }

        _statusBanner.Value = AppStrings.Format("action.saved", Path.GetFileName(photoPath));
        NavigateTo(TabIngestReview);
        _workflowVersion.Value++;
    }
}
