using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Speech;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>按选择顺序准备资料。字幕延迟到媒体读取完毕后处理，只移除实际已使用的伴随文件。</summary>
public sealed class MaterialBatchReader(IIngestService ingest, AudioIngestTranscriber audio)
{
    public async Task<IReadOnlyList<SourceManifestPayload>> ReadAsync(string courseId, IReadOnlyList<string> paths,
        int firstNumber = 1, Action<string, int, int>? progress = null, CancellationToken cancellationToken = default)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var selected = paths.Select(Path.GetFullPath).Distinct(comparison)
            .Select((path, i) => (Path: path, Kind: SourceFileFormats.KindForPath(path), Index: i)).ToArray();
        var used = new HashSet<string>(comparison);
        var result = new SourceManifestPayload?[selected.Length];
        foreach (var file in selected.OrderBy(f => f.Kind == Kinds.Subtitle))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (used.Contains(file.Path)) continue;
            var sourceId = $"s{firstNumber + file.Index}";
            var name = Path.GetFileName(file.Path);
            progress?.Invoke(name, 0, 1);
            if (file.Kind == Kinds.Audio)
            {
                var media = await audio.TranscribeSelectionAsync(courseId, sourceId, file.Path, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
                result[file.Index] = media.Source;
                if (media.CompanionPath is { } companion) used.Add(companion);
            }
            else
            {
                result[file.Index] = await ingest.IngestSourceAsync(courseId, sourceId, file.Path,
                    onProgress: (page, total, _) => progress?.Invoke(name, page, total), cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        return result.OfType<SourceManifestPayload>().ToArray();
    }
}
