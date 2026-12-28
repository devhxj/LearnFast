using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.UI.Pages;

/// <summary>新课、追加录音和学校资料共用同一个可取消的读取会话。写入课程需额外的人工确认。</summary>
public sealed partial class MainPage
{
    private sealed record PreparedSources(IReadOnlyList<SourceManifestPayload> Sources, CourseManifestPayload? Target = null,
        DateOnly? ExamDate = null);
    private sealed record Attachment(MaterialDraft Draft, CourseManifestPayload Course, IngestReviewState Review);
    private Attachment? _attachment;
    private string? ReviewCourseId => _attachment?.Draft.Id ?? _draftCourseId;
    /// <summary>进度只保留本次读取的最新值，快速解析几百页也不向 UI 投递几百个回调。</summary>
    private sealed class MaterialRead : IDisposable
    {
        private readonly CancellationTokenSource _cancellation = new();
        private string? _pending;
        public MaterialRead() => Token = _cancellation.Token;
        public CancellationToken Token { get; }
        public void Cancel() => _cancellation.Cancel();
        public void Dispose() => _cancellation.Dispose();
        public void Report(string text) => Interlocked.Exchange(ref _pending, text);
        public string? TakeProgress() => Interlocked.Exchange(ref _pending, null);
    }

    private volatile MaterialRead? _materialRead;
    private bool _savingAttachment;
    private string? _readProgress;
    private bool MaterialsBusy => _materialRead is not null || _savingAttachment || _discardingReview;

    /// <summary>可从进度页、离开页面和窗口卸载触发。已批准的资料提交是独立事务，不能在移动目录后中断。</summary>
    public void CancelMaterialRead()
    {
        if (_materialRead is not { } read) return;
        _materialRead = null;
        _readProgress = null;
        read.Cancel();
        _statusBanner.Value = AppStrings.Get("action.cancelled");
        _workflowVersion.Value++;
    }

    private Node BuildReadProgress(ThemePalette palette, AdaptiveLayoutProfile layout) =>
        UiPrimitives.PageHeader(palette, layout, AppStrings.Get(_savingAttachment || _discardingReview ? "ingest.saving" : "ingest.preparing"),
            _readProgress, _materialRead is null ? null : UiPrimitives.Button(palette, layout,
                AppStrings.Get("ingest.cancel_read"), UiButtonVariant.Secondary, CancelMaterialRead));

    private void ReportReadProgress(CancellationToken token, string file, int current, int total)
    {
        // 在本次操作对象上发布，切换资料后迟到的旧进度不会覆盖新任务。
        if (_materialRead is { } read && read.Token == token)
            read.Report(current > 0 && total > 0 ? $"{file} · {current}/{total}" : file);
    }

    /// <summary>后台完成和 UI 接收之间仍可能切页。只有持有当前令牌的回调能交付文件和发起导航。</summary>
    private async Task ReadMaterialsAsync(Func<string, CancellationToken, Task<PreparedSources?>> prepare)
    {
        if (_runtime is not { } runtime || MaterialsBusy || _cooking is not null) return;
        _restoreVersion++;
        var scale = _scaleTier.Value;
        var draft = new MaterialDraft(runtime.CourseRepository);
        var read = _materialRead = new MaterialRead();
        LeaveInput();
        _statusBanner.Value = string.Empty;
        _workflowVersion.Value++;
        PreparedSources? result = null;
        CookRunRecordPayload? checkpoint = null;
        try
        {
            await SaveCourseDraft();
            var prepared = await prepare(draft.Id, read.Token);
            if (prepared is { Target: null, Sources.Count: > 0 })
                checkpoint = await Task.Run(() => draft.PrepareReviewAsync(prepared.Sources, scale, prepared.ExamDate, read.Token), read.Token);
            // 只有检查入口和原件都写入后才转交目录。取消或落盘失败仍由 finally 清理。
            result = prepared;
        }
        catch (OperationCanceledException) when (read.Token.IsCancellationRequested) { }
        finally
        {
            // 关窗后调度器可能不再取回调。到此时后台已停止写入，取消令牌可以安全接管目录清理。
            var cleanup = read.Token.Register(draft.Dispose);
            DispatchUi(() =>
            {
                cleanup.Dispose();
                read.Dispose();
                if (read != _materialRead)
                {
                    draft.Dispose();
                    return;
                }
                _materialRead = null;
                _readProgress = null;
                _workflowVersion.Value++;
                if (result is null || result.Sources.Count == 0)
                {
                    draft.Dispose();
                    _statusBanner.Value = AppStrings.Get("action.cancelled");
                    return;
                }

                var review = new IngestReviewState(result.Sources);
                if (result.Target is { } course)
                {
                    DiscardAttachment();
                    _attachment = new(draft, course, review);
                }
                else
                {
                    try { draft.KeepAsNewCourse(); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
                    {
                        draft.Dispose();
                        SetStatusAndRefresh(ex.Message);
                        return;
                    }
                    DiscardAttachment();
                    TrackReview(checkpoint!, review);
                    // 首次课程库枚举可能早于检查点发布。重新取带版本的快照，保留期间创建的其他草稿。
                    if (Root is not null) RunUiAction(LoadLibraryAsync);
                    _review = review;
                    _draftCourseId = draft.Id;
                    _draftExamDate = result.ExamDate;
                    OutlineEditor = null;
                    _outlineSession = null;
                    _outlineApproved = false;
                    _concurrency = runtime.Settings.MaxTopicConcurrency;
                    _panel = new CookPanelState { RunId = checkpoint!.RunId, MaxWriteConcurrency = _concurrency };
                    runtime.Lifecycle.ActiveCookPanel = _panel;
                }
                NavigateTo(TabIngestReview);
            });
        }
    }

    /// <summary>给已有课程添加录音。检查与预览独立于正在编辑的课程草稿，不会替换原有主题。</summary>
    public Task PrepareCourseAudioAsync(string courseId, string path)
    {
        EnsureInitializedFromProps();
        if (_runtime is not { } runtime) return Task.CompletedTask;
        return ReadMaterialsAsync(async (id, ct) =>
        {
            var course = await runtime.CourseRepository.LoadManifestAsync(courseId, ct) ?? throw new FileNotFoundException(courseId);
            var source = await runtime.AudioTranscriber.TranscribeToSourceAsync(id, $"aud_{Guid.NewGuid():N}",
                path, glossary: course.Glossary, cancellationToken: ct);
            return new([source], course);
        });
    }

    private void DiscardAttachment()
    {
        if (_savingAttachment || _attachment is not { } attachment) return;
        attachment.Review.DiscardRecognition();
        attachment.Draft.Dispose();
        _attachment = null;
    }

    /// <summary>把人工确认的转写纳入本课检索。原件失效时保留编辑，返回待确认状态。</summary>
    public async Task SaveCourseAudioAsync()
    {
        if (_runtime is not { } runtime || MaterialsBusy || _attachment is not { } attachment ||
            !attachment.Review.CanEnterPlanning() || ActiveTabId != TabIngestReview) return;
        var source = attachment.Review.Sources.Single();
        LeaveInput();
        _savingAttachment = true;
        _workflowVersion.Value++;
        var attached = false;
        try
        {
            await attachment.Draft.AttachAsync(attachment.Course.Id, source);
            attached = true;
            await runtime.IndexSourcesAsync(attachment.Course);
            SetStatusAndRefresh(AppStrings.Format("action.saved", attachment.Course.Title));
        }
        catch (SourceOriginalChangedException ex)
        {
            DispatchUi(() => attachment.Review.MarkOriginalUnavailable(ex.SourceId));
        }
        finally
        {
            DispatchUi(() =>
            {
                _savingAttachment = false;
                _workflowVersion.Value++;
                // 资料目录移动即代表提交成功。即使重建索引失败，也不能让用户重复提交同一份资料。
                if (!attached || _attachment != attachment) return;
                _attachment = null;
                if (ActiveTabId == TabIngestReview) NavigateTo(TabShare);
            });
        }
    }
}
