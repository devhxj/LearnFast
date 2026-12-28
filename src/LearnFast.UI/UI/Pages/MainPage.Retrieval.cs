using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>检索设置的异步操作。探测不修改配置，重建时锁定课程编号，切页取消尚未完成的操作。</summary>
public sealed partial class MainPage
{
    private RetrievalEditor? _embeddingDraft;
    private RetrievalEditor? _rerankDraft;
    private CancellationTokenSource? _retrievalRequest;
    private string? _retrievalFeedback;

    private Node BuildRetrievalSettings(ThemePalette p, AdaptiveLayoutProfile layout) => new RetrievalSettingsView
    {
        Palette = p, Layout = layout, CourseTitle = _course?.Manifest.Title,
        Embedding = _embeddingDraft ??= new RetrievalEditor(_runtime?.EmbeddingConfig ?? new EmbeddingConfigPayload()),
        Rerank = _rerankDraft ??= new RetrievalEditor(_runtime?.RerankConfig ?? new RerankConfigPayload()),
        Busy = _retrievalRequest is not null, Feedback = _retrievalFeedback,
        OnApply = (draft, probe) => RunUiAction(() => ConfigureRetrievalAsync(draft, probe)),
        OnRebuild = () => RunUiAction(() => ConfigureRetrievalAsync(null, false))
    };

    private async Task ConfigureRetrievalAsync(RetrievalEditor? draft, bool probe)
    {
        if (_runtime is not { } runtime || _retrievalRequest is not null) return;
        var request = _retrievalRequest = new CancellationTokenSource();
        var ct = request.Token;
        string? result = null;
        _workflowVersion.Value++;
        try
        {
            if (draft is null)
            {
                if (_course is not { } course) return;
                var id = course.Manifest.Id;
                var (count, vectors) = await Task.Run(() => runtime.RebuildIndexAsync(id, ct), ct);
                result = AppStrings.Format(vectors ? "settings.rebuilt" : "settings.rebuilt_lexical", count);
                return;
            }

            var vector = draft == _embeddingDraft;
            if (!vector && draft != _rerankDraft) return;
            var ok = true;
            if (vector)
            {
                var config = draft.Embedding(runtime.EmbeddingConfig);
                if (probe) ok = await runtime.ProbeEmbeddingAsync(config, ct);
                else await runtime.SaveEmbeddingConfigAsync(config, ct);
            }
            else
            {
                var config = draft.Rerank(runtime.RerankConfig);
                if (probe) ok = await runtime.ProbeRerankAsync(config, ct);
                else await runtime.SaveRerankConfigAsync(config, ct);
            }
            result = AppStrings.Get(probe ? ok ? "settings.probe_ok" : "settings.probe_failed" :
                draft.Mode == "local" && !(vector ? runtime.IsEmbeddingActive : runtime.IsRerankActive)
                    ? "settings.retrieval.model_missing_notice" : "settings.model_saved");
            if (!probe) DispatchUi(() =>
            {
                if (_embeddingDraft == draft) _embeddingDraft = new(runtime.EmbeddingConfig);
                if (_rerankDraft == draft) _rerankDraft = new(runtime.RerankConfig);
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (FormatException ex) { result = ex.Message; }
        finally
        {
            DispatchUi(() =>
            {
                if (!ct.IsCancellationRequested) _retrievalFeedback = result;
                _retrievalRequest = null;
                request.Dispose();
                _workflowVersion.Value++;
            });
        }
    }
}
