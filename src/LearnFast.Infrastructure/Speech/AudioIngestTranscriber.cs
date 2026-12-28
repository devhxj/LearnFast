using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Speech;

/// <summary>
/// 录音/录像离线转写为带时间戳的资料页（二期 M2.4，复用 <see cref="ISpeechRecognizer.TranscribeAsync"/>）。
/// </summary>
/// <remarks>
/// 遵循不变量 3：所有转写生成的资料页状态一律为 <c>pending_check</c>，须在读取检查面板人工确认后才可进入规划与课程生成。
/// </remarks>
public sealed class AudioIngestTranscriber
{
    /// <summary>文件选择与导入分派共用的音视频格式。压缩格式由 Linux FFmpeg、Windows 媒体组件或已授权的在线转写处理。</summary>
    public static IReadOnlyList<string> Extensions { get; } = SourceFileFormats.ForKind(LearnFastDomainConstants.SourceKinds.Audio);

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
        CancellationToken cancellationToken = default) =>
        (await TranscribeSelectionAsync(courseId, sourceId, mediaFilePath, title, language, glossary, cancellationToken)
            .ConfigureAwait(false)).Source;

    /// <summary>只将实际使用的伴随字幕路径交给同批次选择器去重。路径不进入课程包或事件。</summary>
    internal async Task<(SourceManifestPayload Source, string? CompanionPath)> TranscribeSelectionAsync(
        string courseId, string sourceId, string mediaFilePath, string? title = null, string language = "auto",
        IReadOnlyList<GlossaryEntryPayload>? glossary = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(mediaFilePath))
        {
            throw new FileNotFoundException("音视频文件不存在。", mediaFilePath);
        }

        var hotwords = glossary?
            .SelectMany(g => g.Aliases is { Count: > 0 } ? g.Aliases.Prepend(g.Term) : [g.Term])
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var course = _repository.GetCourseDirectory(courseId);
        using var media = await SourceOriginalStore.StageAsync(course, sourceId, mediaFilePath,
            LearnFastDomainConstants.SourceKinds.Audio, cancellationToken).ConfigureAwait(false);
        var (pages, subtitle, path) = await ReadCompanionAsync(course, sourceId, mediaFilePath, cancellationToken).ConfigureAwait(false);
        if (pages.Count == 0)
        {
            try
            {
                var segments = await _recognizer.TranscribeAsync(media.FilePath, language, hotwords, cancellationToken).ConfigureAwait(false);
                pages = segments.Where(s => !string.IsNullOrWhiteSpace(s.Text)).Select((seg, idx) => new SourcePagePayload
                {
                    PageNumber = idx + 1,
                    Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                    Text = seg.Text,
                    StartSeconds = seg.StartSeconds,
                    EndSeconds = seg.EndSeconds
                }).ToList();
            }
            catch (SpeechUnavailableException)
            {
                // 无本地模型或未同意在线转写时，保留原件供手动补录。不会切换提供方或自动上传。
            }
        }

        // 空转写没有证据。提示由读取检查页展示，不能把诊断写入正文。
        if (pages.Count == 0) pages = [new() { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr }];

        var source = new SourceManifestPayload
        {
            SourceId = sourceId,
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(mediaFilePath) : title,
            SourceKind = LearnFastDomainConstants.SourceKinds.Audio,
            TrustLevel = LearnFastDomainConstants.TrustLevels.TrustedLocal,
            RawSha256 = media.Reference.Sha256,
            Original = media.Reference,
            CompanionSubtitle = subtitle,
            RawFileName = Path.GetFileName(mediaFilePath),
            Pages = pages
        };

        if (!SourceEvidence.IsReadable(source)) throw new InvalidDataException("语音分段或时间戳无效。");
        cancellationToken.ThrowIfCancellationRequested();
        media.Commit();
        await _repository.SaveSourceAsync(courseId, source, cancellationToken).ConfigureAwait(false);
        return (source, path);
    }

    // 仅配对同一目录下同名普通字幕文件。Linux 文件名区分大小写，扩展名允许大小写变化。
    internal static IEnumerable<string> CompanionPaths(string mediaPath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(mediaPath))!;
        var stem = Path.GetFileNameWithoutExtension(mediaPath);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Directory.EnumerateFiles(directory, "*", new EnumerationOptions
            { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true })
            .Where(path => Path.GetFileNameWithoutExtension(path).Equals(stem, comparison)
                && SourceFileFormats.Matches(SourceFileFormats.Extension(path), LearnFastDomainConstants.SourceKinds.Subtitle))
            .OrderBy(SourceFileFormats.Extension, StringComparer.Ordinal).ThenBy(path => path, StringComparer.Ordinal);
    }

    private static async Task<(IReadOnlyList<SourcePagePayload> Pages, SourceOriginalPayload? Subtitle, string? Path)> ReadCompanionAsync(
        string course, string sourceId, string mediaPath, CancellationToken ct)
    {
        foreach (var path in CompanionPaths(mediaPath))
        {
            if (new FileInfo(path).Length > SubtitleParser.MaxBytes) continue;
            using var file = await SourceOriginalStore.StageAsync(course, sourceId, path,
                LearnFastDomainConstants.SourceKinds.Subtitle, ct).ConfigureAwait(false);
            var pages = await SubtitleParser.ReadAsync(file.FilePath, ct).ConfigureAwait(false);
            if (pages.Count == 0) continue;
            file.Commit();
            return (pages, file.Reference, path);
        }
        return ([], null, null);
    }
}
