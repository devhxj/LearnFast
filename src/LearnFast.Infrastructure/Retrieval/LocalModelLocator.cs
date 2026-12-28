using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Retrieval;

/// <summary>
/// 本地 ONNX 模型目录与文件的单一事实定位器（嵌入、重排、静音检测共用）。
/// </summary>
/// <remarks>
/// 搜索优先级：1) 用户显式配置目录；2) 数据目录下 <c>models/</c>；3) 程序输出目录下 <c>models/</c>；
/// 4) Debug 开发场景向上最多 6 层，在包含 <c>LearnFast.slnx</c> 的仓库根目录查找 <c>models/</c>。
/// 找不到时返回 <see langword="null"/>，上层自动保持 G7 基线纯词法/键盘路径，绝不抛异常。
/// </remarks>
public static class LocalModelLocator
{
    public const string DefaultEmbeddingDirName = "bge-small-zh-v1.5-int8";
    public const string DefaultRerankerDirName = "bge-reranker-base-int8";
    public const string DefaultVadDirName = "silero-vad";

    /// <summary>定位本地 BGE Small INT8 嵌入模型目录（需同时存在 <c>model.onnx</c> 与 <c>vocab.txt</c>）。</summary>
    public static string? ResolveEmbeddingModelDir(string? configuredDir, string? dataDirectory = null) =>
        ResolveModelDirectory(
            configuredDir,
            DefaultEmbeddingDirName,
            static dir => LocalFile.IsRegular(Path.Combine(dir, "model.onnx")) && LocalFile.IsRegular(Path.Combine(dir, "vocab.txt")),
            dataDirectory);

    /// <summary>定位本地 BGE Reranker Base INT8 模型目录（需同时存在 <c>model.onnx</c> 与 <c>sentencepiece.bpe.model</c>）。</summary>
    public static string? ResolveRerankerModelDir(string? configuredDir, string? dataDirectory = null) =>
        ResolveModelDirectory(
            configuredDir,
            DefaultRerankerDirName,
            static dir => LocalFile.IsRegular(Path.Combine(dir, "model.onnx")) && LocalFile.IsRegular(Path.Combine(dir, "sentencepiece.bpe.model")),
            dataDirectory);

    /// <summary>定位本地 Silero VAD 模型文件（<c>silero_vad.onnx</c>）。</summary>
    public static string? ResolveSileroVadModelPath(string? configuredPathOrDir, string? dataDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(configuredPathOrDir))
        {
            if (LocalFile.IsRegular(configuredPathOrDir))
            {
                return configuredPathOrDir;
            }

            var inConfiguredDir = Path.Combine(configuredPathOrDir, "silero_vad.onnx");
            return LocalFile.IsRegular(inConfiguredDir) ? inConfiguredDir : null;
        }

        var dir = ResolveModelDirectory(
            configuredDir: null,
            DefaultVadDirName,
            static candidate => LocalFile.IsRegular(Path.Combine(candidate, "silero_vad.onnx")),
            dataDirectory);

        return dir is not null ? Path.Combine(dir, "silero_vad.onnx") : null;
    }

    /// <summary>口述依赖完整的编码器、解码器、连接器和词表。</summary>
    public static string? ResolveStreamingModelDir(string? configuredDir, string? dataDirectory) =>
        Speech.LocalSpeechWorker.Locate(configuredDir, Speech.LocalSpeechWorker.Streaming, dataDirectory);

    internal static string? ResolveModelDirectory(
        string? configuredDir,
        string defaultSubdir,
        Func<string, bool> isValidDirectory,
        string? dataDirectory)
    {
        // 指定路径是显式选择，拼写错误时不能悄悄加载另一套同名权重。留空才启用自动发现。
        if (!string.IsNullOrWhiteSpace(configuredDir))
            return Directory.Exists(configuredDir) && isValidDirectory(configuredDir) ? configuredDir : null;

        bool Managed(string candidate) => Directory.Exists(candidate) &&
            new DirectoryInfo(candidate).Parent?.LinkTarget is null && new DirectoryInfo(candidate).LinkTarget is null &&
            isValidDirectory(candidate);
        if (!string.IsNullOrWhiteSpace(dataDirectory))
        {
            var dataCandidate = Path.Combine(dataDirectory, "models", defaultSubdir);
            if (Managed(dataCandidate))
            {
                return dataCandidate;
            }
        }

        var baseCandidate = Path.Combine(AppContext.BaseDirectory, "models", defaultSubdir);
        if (Managed(baseCandidate))
        {
            return baseCandidate;
        }

#if DEBUG
        // 发布后的图形程序可能从任意下载目录启动，绝不按工作目录自动加载模型。
        if (TryProbeAncestorModelsDir(AppContext.BaseDirectory, defaultSubdir, Managed, out var fromBase))
        {
            return fromBase;
        }
#endif

        return null;
    }

    private static bool TryProbeAncestorModelsDir(
        string startDir,
        string defaultSubdir,
        Func<string, bool> isValidDirectory,
        out string? resolved)
    {
        resolved = null;
        if (string.IsNullOrWhiteSpace(startDir))
        {
            return false;
        }

        try
        {
            var current = new DirectoryInfo(startDir);
            for (var depth = 0; depth < 6 && current is not null; depth++, current = current.Parent)
            {
                var candidate = Path.Combine(current.FullName, "models", defaultSubdir);
                if (File.Exists(Path.Join(current.FullName, "LearnFast.slnx")) && isValidDirectory(candidate))
                {
                    resolved = candidate;
                    return true;
                }
            }
        }
        catch
        {
            // 忽略无权限或非法祖先路径，保持静默降级。
        }

        return false;
    }
}
