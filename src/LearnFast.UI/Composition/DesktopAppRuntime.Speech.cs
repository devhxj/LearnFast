using LearnFast.Contracts.App;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.Composition;

public sealed partial class DesktopAppRuntime
{
    /// <summary>试录和日常口述使用同一采集接口，只有用户主动启动录音才创建设备会话。</summary>
    public Func<IDictationCapture> StartCapture { get; init; } = DesktopAudio.Start;

    /// <summary>仅绑定当前试录草稿。释放时保留共享的受限 HTTP 连接池。</summary>
    public HybridSpeechRecognizer CreateSpeechProbe(AsrConfigPayload config) =>
        new(() => config, _sharedHttpClient, DataDirectory, vad: VadService);

    /// <summary>只朗读测试短句，使用当前草稿而非上次保存的模型路径和音色。</summary>
    public TtsService CreateNarrationProbe(EnhancerProviderCardPayload config) =>
        new(() => config, DataDirectory, new LocalSpeechWorker(() => config.LocalModelDir, DataDirectory), _sharedHttpClient);
}
