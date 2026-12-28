using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.App.Composition;

public sealed partial class DesktopAppRuntime
{
    /// <summary>首次运行时可编辑的文本模型预设，不含凭据。</summary>
    public static LlmProviderConfigPayload DefaultLlm { get; } = new()
    {
        ProviderKey = "deepseek", Protocol = "chat_completions",
        Endpoint = "https://api.deepseek.com", Model = "deepseek-flash"
    };

    public TutorModelSelection TutorModel { get; private set; }
    public LlmProviderConfigPayload EffectiveTutorModel => TutorModel.Override ?? LlmConfig;

    /// <summary>独立保存导师设置。恢复共用时写入空选择，重启后继续跟随课程模型。</summary>
    public Task SaveTutorModelAsync(LlmProviderConfigPayload? config, CancellationToken cancellationToken = default) =>
        SaveProviderAsync("tutor_model", new TutorModelSelection { Override = config },
            ContractsJsonContext.Default.TutorModelSelection, saved => TutorModel = saved, cancellationToken);

    /// <summary>探测仅使用草稿快照，不向运行中的任务发布配置，不影响已有模型拒绝参数记录。</summary>
    public StandardChatCompletionClient CreateModelProbe(LlmProviderConfigPayload draft)
    {
        if (UseFakeAi) throw new InvalidOperationException("离线演示已禁用联网检测。");
        return new StandardChatCompletionClient(() => draft, pacer: _llmPacer, httpClient: _sharedHttpClient);
    }
}
