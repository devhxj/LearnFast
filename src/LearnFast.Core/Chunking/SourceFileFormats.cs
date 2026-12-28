using System.Collections.Frozen;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;

namespace LearnFast.Core.Chunking;

/// <summary>本地资料的格式与导入分派。文件选择器、原件存储和分享包只接受这里声明的扩展名。</summary>
public static class SourceFileFormats
{
    private static readonly FrozenDictionary<string, string> Formats = new Dictionary<string, string>
    {
        ["pdf"] = Kinds.Pdf, ["pptx"] = Kinds.Pptx, ["docx"] = Kinds.Docx,
        ["txt"] = Kinds.Text, ["md"] = Kinds.Text,
        ["jpg"] = Kinds.Image, ["jpeg"] = Kinds.Image, ["png"] = Kinds.Image, ["webp"] = Kinds.Image, ["bmp"] = Kinds.Image,
        ["srt"] = Kinds.Subtitle, ["vtt"] = Kinds.Subtitle,
        ["wav"] = Kinds.Audio, ["mp3"] = Kinds.Audio, ["m4a"] = Kinds.Audio, ["flac"] = Kinds.Audio,
        ["mp4"] = Kinds.Audio, ["wma"] = Kinds.Audio, ["wmv"] = Kinds.Audio, ["aac"] = Kinds.Audio, ["mov"] = Kinds.Audio
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static IReadOnlyList<string> Extensions { get; } = Formats.Keys.Order(StringComparer.Ordinal).ToArray();
    public static IReadOnlyList<string> ForKind(string kind) => Extensions.Where(ext => Formats[ext] == kind).ToArray();

    public static bool Matches(string? extension, string kind) =>
        extension is not null && Formats.TryGetValue(extension, out var value) && value == kind;

    public static string Extension(string path) => Path.GetExtension(path).TrimStart('.').ToLowerInvariant();

    public static bool SupportsPath(string path) => Formats.ContainsKey(Extension(path));

    public static string KindForPath(string path) => Formats.TryGetValue(Extension(path), out var kind)
        ? kind : throw new NotSupportedException($"暂不支持的资料格式：{Path.GetExtension(path)}");
}
