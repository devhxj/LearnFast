using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.Infrastructure.LocalModels;

/// <summary>安装目录和在线来源由程序内的版本清单决定，不接收用户文字、课程包、模型输出或网页中的下载指令。</summary>
public sealed class LocalModelPackage
{
    internal sealed record Artifact(string Name, Uri Url, long Size, string Sha256);

    private LocalModelPackage(string id, string name, string directory, string license, string licenseSource,
        params Artifact[] files)
    {
        Id = id;
        Name = name;
        DirectoryName = directory;
        License = license;
        LicenseSource = licenseSource;
        Files = files;
    }

    public string Id { get; }
    public string Name { get; }
    public string DirectoryName { get; }
    public string License { get; }
    public string LicenseSource { get; }
    public string Source => Files[0].Url.IdnHost;
    public long DownloadBytes => Files.Sum(item => item.Size);
    internal IReadOnlyList<Artifact> Files { get; }

    private static Artifact ModelScope(string repository, string revision, string path, long size, string hash,
        string? destination = null) =>
        new(destination ?? path, new Uri($"https://modelscope.cn/models/{repository}/resolve/{revision}/{path}"), size, hash);

    private static Artifact Sherpa(string category, string name, long size, string hash) =>
        new(name, new Uri($"https://github.com/k2-fsa/sherpa-onnx/releases/download/{category}/{name}"), size, hash);

    private const string ZipformerRepo = "pkufool/" + LocalSpeechWorker.Streaming;
    private const string ZipformerRevision = "fe4123ca09cd7efaef00fe0ed88219211bc5b77e";
    private const string SenseVoiceRepo = "WEAAEW/" + LocalSpeechWorker.Offline;
    private const string EmbeddingRevision = "08d7186b7de51be7c12444137221ad96825593d6";
    private const string RerankRevision = "74ab3f01e5063880e3e840c243239fe7c67ff668";

    /// <summary>四个文件与上游 Zipformer 双语流式模型的 INT8 权重及词表逐一对拍。</summary>
    public static LocalModelPackage Dictation { get; } = new("dictation", "Zipformer", LocalSpeechWorker.Streaming,
        "Apache-2.0", "https://huggingface.co/csukuangfj/" + LocalSpeechWorker.Streaming,
        ModelScope(ZipformerRepo, ZipformerRevision, "encoder-epoch-99-avg-1.int8.onnx", 181895032, "8fa764187a261844f859d7143ebaa563af5d10adfece4c18a8f414c88cba2a9b"),
        ModelScope(ZipformerRepo, ZipformerRevision, "decoder-epoch-99-avg-1.int8.onnx", 13091040, "1a70c593d71e53f023f5f55b0b4cfff5055abb786ee3992e5f63dc2e273cc4fa"),
        ModelScope(ZipformerRepo, ZipformerRevision, "joiner-epoch-99-avg-1.int8.onnx", 3228404, "1ed689c5ed19dbaa725d9d191bb4822b5f4855a39e1ffd28cbc1f340d25b2ee0"),
        ModelScope(ZipformerRepo, ZipformerRevision, "tokens.txt", 56317, "a8e0e4ec53810e433789b54a5c0134a7eaa2ffca595a6334d54c00da858841d3"));

    public static LocalModelPackage Transcription { get; } = new("transcription", "SenseVoiceSmall", LocalSpeechWorker.Offline,
        "FunASR Model Open Source License v1.1", "https://huggingface.co/FunAudioLLM/SenseVoiceSmall",
        ModelScope(SenseVoiceRepo, "860e3f03644fb4d979bfd93c4ef345c93c0feaf8", "model.int8.onnx", 239233841, "c71f0ce00bec95b07744e116345e33d8cbbe08cef896382cf907bf4b51a2cd51"),
        ModelScope(SenseVoiceRepo, "6652fb804909a130d070d533690dd578e983784d", "tokens.txt", 315894, "f449eb28dc567533d7fa59be34e2abca8784f771850c78a47fb731a31429a1dc"));

    public static LocalModelPackage Vad { get; } = new("vad", "Silero VAD", LocalModelLocator.DefaultVadDirName,
        "MIT", "https://github.com/snakers4/silero-vad/blob/master/LICENSE",
        Sherpa("asr-models", "silero_vad.onnx", 643854, "9e2449e1087496d8d4caba907f23e0bd3f78d91fa552479bb9c23ac09cbb1fd6"));

    public static LocalModelPackage Embedding { get; } = new("embedding", "BGE Small zh v1.5", LocalModelLocator.DefaultEmbeddingDirName,
        "BAAI · MIT", "https://huggingface.co/BAAI/bge-small-zh-v1.5",
        ModelScope("Xenova/bge-small-zh-v1.5", EmbeddingRevision, "onnx/model_quantized.onnx", 24010842,
            "15b717c382bcb518ba457b93ea6850ede7f4f1cd8937454aa06972366cd19bcc", "model.onnx"),
        ModelScope("Xenova/bge-small-zh-v1.5", EmbeddingRevision, "vocab.txt", 109540, "45bbac6b341c319adc98a532532882e91a9cefc0329aa57bac9ae761c27b291c"));

    public static LocalModelPackage Rerank { get; } = new("rerank", "BGE Reranker Base", LocalModelLocator.DefaultRerankerDirName,
        "BAAI · MIT", "https://huggingface.co/BAAI/bge-reranker-base",
        ModelScope("Xenova/bge-reranker-base", RerankRevision, "onnx/model_quantized.onnx", 279301077,
            "dd98f3e67837d23210a6b7550c08cced4f61845b940ac45be3565840a10f3244", "model.onnx"),
        ModelScope("Xenova/bge-reranker-base", RerankRevision, "sentencepiece.bpe.model", 5069051,
            "cfc8146abe2a0488e9e2a0c56de7952f7c11ab059eca145a0a727afce0db2865"));

    public static LocalModelPackage Narration { get; } = new("narration", "Kokoro v1.1", LocalSpeechWorker.Kokoro,
        "Apache-2.0 · espeak-ng-data GPL-3.0", "https://github.com/k2-fsa/sherpa-onnx/releases/tag/tts-models",
        Sherpa("tts-models", "kokoro-int8-multi-lang-v1_1.tar.bz2", 147082503,
            "6ea79a9e7384721688b715d0fd4075a057559ca98e82b17760ead993918c777c"));

    public static IReadOnlyList<LocalModelPackage> All { get; } =
        [Dictation, Transcription, Vad, Embedding, Rerank, Narration];
}
