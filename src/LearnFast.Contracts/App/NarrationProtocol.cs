namespace LearnFast.Contracts.App;

/// <summary>本地 Kokoro 朗读进程与宿主共用的运行文件及连续朗读管道边界。</summary>
/// <remarks>每行请求是单段 UTF-8 文字的 Base64。每次回复为一个完整的 RIFF/WAVE，以 RIFF 长度分隔。</remarks>
public static class NarrationProtocol
{
    public const string Command = "narrate";
    public static IReadOnlyList<string> Lexicons { get; } =
        Array.AsReadOnly(["lexicon-gb-en.txt", "lexicon-us-en.txt", "lexicon-zh.txt"]);

    // 读取子进程提供的长度前设限。64 MiB 可容纳超过 20 分钟的 24 kHz 单声道 PCM16，
    // 远大于单句或一幕旁白，避免损坏的长度字段触发无界分配。
    public const int MaxSegmentBytes = 64 * 1024 * 1024;
}
