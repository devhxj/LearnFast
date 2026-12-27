using System.Security.Cryptography;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Speech;

/// <summary>
/// 录音/录像离线转写为带时间戳的资料页（二期 M2.4，复用 <see cref="ISpeechRecognizer.TranscribeAsync"/>）。
/// </summary>
/// <remarks>
/// 遵循不变量 3：所有转写生成的资料页状态一律为 <c>pending_check</c>，须在读取检查面板人工确认后才可进入规划与做熟。
/// </remarks>
public sealed class AudioIngestTranscriber
{
    /// <summary>文件选择与导入分派共用的音视频格式。压缩格式由 Linux FFmpeg、Windows 媒体组件或已授权的在线转写处理。</summary>
    public static IReadOnlyList<string> Extensions { get; } = ["wav", "mp3", "m4a", "flac", "mp4", "wma", "wmv", "aac", "mov"];

    private readonly ISpeechRecognizer _recognizer;
    private readonly ICourseRepository _repository;

    public AudioIngestTranscriber(ISpeechRecognizer recognizer, ICourseRepository repository)
    {
        ArgumentNullException.ThrowIfNull(recognizer);
        ArgumentNullException.ThrowIfNull(repository);
        _recognizer = recognizer;
        _repository = repository;
    }

    public async Task<SourceManifestPayload> TranscribeToSourceAsync(
        string courseId,
        string sourceId,
        string mediaFilePath,
        string? title = null,
        string language = "auto",
        IReadOnlyList<GlossaryEntryPayload>? glossary = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(mediaFilePath))
        {
            throw new FileNotFoundException("音视频文件不存在。", mediaFilePath);
        }

        var hotwords = glossary?
            .SelectMany(g => g.Aliases is { Count: > 0 } ? g.Aliases.Prepend(g.Term) : [g.Term])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var segments = await _recognizer.TranscribeAsync(mediaFilePath, language, hotwords, cancellationToken).ConfigureAwait(false);
        string sha;
        await using (var mediaStream = new FileStream(mediaFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
        {
            var hash = await SHA256.HashDataAsync(mediaStream, cancellationToken).ConfigureAwait(false);
            sha = $"sha256:{Convert.ToHexStringLower(hash)}";
        }

        var pages = segments.Count == 0
            ? new List<SourcePagePayload>
            {
                new()
                {
                    PageNumber = 1,
                    Status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr,
                    Text = "（未识别出有效语音片段，请检查录音质量或改用字幕文件。）"
                }
            }
            : segments.Select((seg, idx) => new SourcePagePayload
            {
                PageNumber = idx + 1,
                Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                Text = seg.Text,
                StartSeconds = seg.StartSeconds,
                EndSeconds = seg.EndSeconds
            }).ToList();

        var source = new SourceManifestPayload
        {
            SourceId = sourceId,
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(mediaFilePath) : title,
            SourceKind = LearnFastDomainConstants.SourceKinds.Audio,
            TrustLevel = LearnFastDomainConstants.TrustLevels.TrustedLocal,
            RawSha256 = sha,
            RawFileName = Path.GetFileName(mediaFilePath),
            Pages = pages
        };

        await _repository.SaveSourceAsync(courseId, source, cancellationToken).ConfigureAwait(false);
        return source;
    }
}
