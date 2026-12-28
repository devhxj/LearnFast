using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>
/// <c>.srt</c> 与 <c>.vtt</c> 字幕解析器（纯托管）：剥离简单标签并按时间窗聚合为可引用的资料段。
/// </summary>
public static partial class SubtitleParser
{
    public const double DefaultSegmentTargetSeconds = 30.0;
    public const int MaxBytes = 16 * 1024 * 1024;

    /// <summary>伴随字幕在主进程读取，单独选择的字幕在读取进程读取。两条路径共享同一输入限制。</summary>
    public static async Task<IReadOnlyList<SourcePagePayload>> ReadAsync(string path, CancellationToken cancellationToken)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("字幕文件过大。");
        var text = await File.ReadAllTextAsync(path, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return Parse(text);
    }

    public static IReadOnlyList<SourcePagePayload> Parse(string rawContent, double segmentTargetSeconds = DefaultSegmentTargetSeconds)
    {
        if (string.IsNullOrWhiteSpace(rawContent))
        {
            return [];
        }

        var normalized = rawContent.TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var blocks = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var cues = new List<(double Start, double End, string Text)>();
        foreach (var block in blocks)
        {
            if (block.StartsWith("WEBVTT", StringComparison.OrdinalIgnoreCase)
                || block.StartsWith("NOTE", StringComparison.OrdinalIgnoreCase)
                || block.StartsWith("STYLE", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lines = block.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var timeIdx = Array.FindIndex(lines, l => l.Contains("-->", StringComparison.Ordinal));
            if (timeIdx < 0 || timeIdx >= lines.Length)
            {
                continue;
            }

            if (!TryParseTimeRange(lines[timeIdx], out var start, out var end))
            {
                continue;
            }

            var textLines = lines[(timeIdx + 1)..]
                .Select(StripCueTags)
                .Where(s => !string.IsNullOrWhiteSpace(s));
            var cueText = string.Join(' ', textLines);
            if (cueText.Length == 0)
            {
                continue;
            }

            cues.Add((start, end, cueText));
        }

        if (cues.Count == 0)
        {
            return [];
        }

        // 个别导出工具的字幕块乱序。同一起点仍保留文件中出现的先后顺序。
        cues = cues.OrderBy(cue => cue.Start).ToList();
        // 将相邻短字幕合并到约 segmentTargetSeconds 的自然引用段，保留精确起止秒数。
        var segments = new List<SourcePagePayload>();
        var segStart = cues[0].Start;
        var segEnd = cues[0].End;
        var sb = new StringBuilder(cues[0].Text);
        var segNo = 1;

        for (var i = 1; i < cues.Count; i++)
        {
            var cue = cues[i];
            if (cue.End - segStart > segmentTargetSeconds && sb.Length > 0)
            {
                segments.Add(new SourcePagePayload
                {
                    PageNumber = segNo++,
                    Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                    Text = sb.ToString().Trim(),
                    StartSeconds = Math.Round(segStart, 3),
                    EndSeconds = Math.Round(segEnd, 3)
                });
                segStart = cue.Start;
                segEnd = cue.End;
                sb.Clear();
            }
            else if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(cue.Text);
            segEnd = Math.Max(segEnd, cue.End);
        }

        if (sb.Length > 0)
        {
            segments.Add(new SourcePagePayload
            {
                PageNumber = segNo,
                Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                Text = sb.ToString().Trim(),
                StartSeconds = Math.Round(segStart, 3),
                EndSeconds = Math.Round(segEnd, 3)
            });
        }

        return segments;
    }

    private static bool TryParseTimeRange(string line, out double start, out double end)
    {
        start = end = 0;
        var match = TimeRangeRegex().Match(line);
        if (!match.Success)
        {
            return false;
        }

        return TryParseTimestamp(match.Groups[1].Value, out start)
            && TryParseTimestamp(match.Groups[2].Value, out end)
            && end >= start;
    }

    private static bool TryParseTimestamp(string raw, out double seconds)
    {
        seconds = 0;
        var clean = raw.Trim().Replace(',', '.');
        var parts = clean.Split(':');
        if (parts.Length == 3)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)
                && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
                && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            {
                seconds = h * 3600 + m * 60 + s;
                return double.IsFinite(seconds) && seconds >= 0;
            }
        }
        else if (parts.Length == 2)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var m)
                && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            {
                seconds = m * 60 + s;
                return double.IsFinite(seconds) && seconds >= 0;
            }
        }

        return false;
    }

    private static string StripCueTags(string line) =>
        MultiSpaceRegex().Replace(CueTagRegex().Replace(line, ""), " ").Trim();

    [GeneratedRegex(@"((?:\d{1,2}:)?\d{2}:\d{2}[,.]\d{3})\s*-->\s*((?:\d{1,2}:)?\d{2}:\d{2}[,.]\d{3})", RegexOptions.CultureInvariant)]
    private static partial Regex TimeRangeRegex();

    [GeneratedRegex(@"<[^>]+>", RegexOptions.CultureInvariant)]
    private static partial Regex CueTagRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}
