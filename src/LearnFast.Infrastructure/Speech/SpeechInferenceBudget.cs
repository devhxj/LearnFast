namespace LearnFast.Infrastructure.Speech;

/// <summary>本地识别和朗读的资源预算。宿主决定是否提前加载，独立语音进程限制离线算子的并行度。</summary>
/// <remarks>只共享无依赖的计算规则，两端始终使用各自的 ONNX Runtime。</remarks>
public static class SpeechInferenceBudget
{
    // 12 逻辑核上离线识别从单线程提高到 4 线程，8 句中英文的推理时间缩短约三分之二。
    // 预留其余核给界面、资料读取与系统合成器。逐帧 Zipformer 仍使用单线程。
    public static int OfflineThreads(int processors) => Math.Clamp(processors / 3, 1, 4);

    /// <summary>只有能容纳两套模型且有余量时，才在收到首段预览后预加载本次口述的确认进程。</summary>
    public static bool CanPreload(int processors, long totalBytes, long pressureThreshold, long loadBytes)
    {
        // 固定的 int8 SenseVoice 在等待输入时占 345–365 MiB，按 512 MiB 预留加载峰值。
        // 单次预加载不超过整机或容器上限的 1/8。最近一次 GC 已接近高压线时保留两倍峰值余量。
        const long reserve = 512L * 1024 * 1024;
        if (processors < 4 || totalBytes < 8 * reserve) return false;
        var ceiling = pressureThreshold > 0 ? Math.Min(totalBytes, pressureThreshold) : totalBytes;
        return loadBytes >= 0 && loadBytes <= ceiling - 2 * reserve;
    }
}
