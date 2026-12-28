using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.App.UI.Pages;

public sealed partial class MainPage
{
    private TextModelEditor? _courseModelDraft;
    private TextModelEditor? _tutorModelDraft;
    private bool _editingTutor;
    private string? _modelFeedback;
    private CancellationTokenSource? _modelRequest;

    private void LeaveModels()
    {
        _modelRequest?.Cancel();
        _modelRequest = null;
        _courseModelDraft = _tutorModelDraft = null;
        _editingTutor = false;
        _modelFeedback = null;
    }

    private Node BuildModelEditor(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var runtime = _runtime;
        var tutor = _editingTutor && _activeTab.Value == TabSettings;
        var draft = tutor
            ? _tutorModelDraft ??= new(runtime?.EffectiveTutorModel ?? DesktopAppRuntime.DefaultLlm)
            : _courseModelDraft ??= new(runtime?.LlmConfig ?? DesktopAppRuntime.DefaultLlm);
        return new TextModelSettingsView
        {
            Key = draft, Palette = p, Layout = layout, Draft = draft, Tutor = tutor, Shared = runtime?.TutorModel.Override is null,
            Busy = _modelRequest is not null, Feedback = _modelFeedback,
            OnSelectRole = _activeTab.Value != TabSettings ? null : value =>
            {
                _editingTutor = value;
                _modelFeedback = null;
                _workflowVersion.Value++;
            },
            OnApply = action => RunUiAction(() => ApplyTextModelAsync(draft, tutor, action))
        };
    }

    private async Task ApplyTextModelAsync(TextModelEditor draft, bool tutor, TextModelAction action)
    {
        if (_runtime is not { } runtime || _modelRequest is not null) return;
        var request = _modelRequest = new CancellationTokenSource();
        var ct = request.Token;
        var persist = action is TextModelAction.Save or TextModelAction.UsePrimary;
        var saved = false;
        bool? tools = null;
        ModelLimits? limits = null;
        string? feedback = null;
        _workflowVersion.Value++;
        try
        {
            if (persist)
            {
                if (tutor)
                    await runtime.SaveTutorModelAsync(action == TextModelAction.UsePrimary ? null : draft.ReadConfiguration(), ct);
                else await runtime.SaveLlmConfigAsync(draft.ReadConfiguration(), ct);
                saved = true;
                feedback = AppStrings.Get("settings.model_saved");
                return;
            }
            if (runtime.UseFakeAi)
            {
                feedback = AppStrings.Get("settings.offline_probe");
                return;
            }
            using var client = runtime.CreateModelProbe(draft.ReadConnection());
            switch (action)
            {
                case TextModelAction.Test:
                    feedback = AppStrings.Get(await client.ProbeConnectionAsync(ct) ? "settings.probe_ok" : "settings.probe_failed");
                    break;
                case TextModelAction.ProbeTools:
                    tools = await client.ProbeToolSupportAsync(ct);
                    feedback = AppStrings.Get(tools.Value ? "settings.tools_found" : "settings.tools_unconfirmed");
                    break;
                case TextModelAction.ReadLimits:
                    limits = await client.GetModelLimitsAsync(ct);
                    feedback = AppStrings.Get(limits is { ContextTokens: null, OutputTokens: null }
                        ? "settings.limits_unknown" : "settings.limits_found");
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (FormatException ex) when (persist) { feedback = ex.Message; }
        catch (Exception)
        {
            // 供应商、HTTP 头和网关异常都可能带出凭据或请求内容，界面只回显本地诊断。
            feedback = AppStrings.Get(persist ? "settings.save_failed" : "settings.probe_failed");
        }
        finally
        {
            DispatchUi(() =>
            {
                request.Dispose();
                if (_modelRequest != request) return;
                _modelRequest = null;
                if (tools.HasValue) draft.SupportsTools = tools.Value;
                if (limits.HasValue) draft.ApplyLimits(limits.Value);
                if (saved)
                {
                    if (tutor) _tutorModelDraft = null;
                    else
                    {
                        _courseModelDraft = null;
                        if (runtime.TutorModel.Override is null) _tutorModelDraft = null;
                    }
                }
                _modelFeedback = feedback;
                _workflowVersion.Value++;
            });
        }
    }
}
