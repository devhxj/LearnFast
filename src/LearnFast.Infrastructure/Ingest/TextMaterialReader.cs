using System.Security.Cryptography;
using System.Text;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>粘贴正文、文本文件和网页共享段落切分与确认门禁。Markdown 作为纯文本资料，不渲染或跟随其中的链接。</summary>
public sealed class TextMaterialReader(ICourseRepository repository)
{
    public const int MaxBytes = 2 * 1024 * 1024;
    private const int MaxPages = 1000;
    private const int PageCharacters = 4000;
    private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

    internal static IReadOnlyList<SourcePagePayload> ReadFile(string path)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("资料文本过长。");
        // StreamReader 默认接受其他 BOM 并替换非法字节。这里与网页和粘贴文本使用相同的严格 UTF-8 边界。
        return Pages(Utf8.GetString(File.ReadAllBytes(path)), byParagraph: false);
    }

    private static IReadOnlyList<SourcePagePayload> Pages(string text, bool byParagraph)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0') || Utf8.GetByteCount(text) > MaxBytes)
            throw new InvalidDataException("资料文本为空、包含二进制数据或过长。");
        var pages = new List<SourcePagePayload>();
        var normalized = text.TrimStart('\uFEFF').ReplaceLineEndings("\n");
        void Add(string paragraph)
        {
            foreach (var chunk in DocumentChunker.SplitIntoParagraphChunks(paragraph, PageCharacters))
            {
                if (pages.Count >= MaxPages) throw new InvalidDataException("资料段落过多。");
                pages.Add(new() { PageNumber = pages.Count + 1, Text = chunk });
            }
        }
        if (!byParagraph) Add(normalized);
        else
        {
            // 不先按换行数分配数组，达到段数上限时可以立即停止。
            foreach (var range in normalized.AsSpan().Split("\n\n"))
            {
                var paragraph = normalized.AsSpan(range).Trim();
                if (!paragraph.IsEmpty) Add(paragraph.ToString());
            }
        }
        if (pages.Count == 0) throw new InvalidDataException("未能提取正文。");
        return pages;
    }

    /// <summary>粘贴的原始文字不同于零资料主题目标，必须逐页确认，按外部资料处理。</summary>
    public Task<SourceManifestPayload> PasteAsync(string courseId, string sourceId, string text, string title,
        CancellationToken cancellationToken = default) =>
        SaveAsync(courseId, sourceId, text, title, null, cancellationToken);

    internal async Task<SourceManifestPayload> SaveAsync(string courseId, string sourceId, string text, string title,
        Uri? page, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pages = Pages(text, byParagraph: page is not null);
        // 网页只保存用户将要审阅的可见正文。忽略脚本和页面广告的变化，来源定位参与指纹。
        var digest = SHA256.HashData(Utf8.GetBytes(page is null ? text : $"{page.AbsoluteUri}\n{text}"));
        var source = new SourceManifestPayload
        {
            SourceId = sourceId, Title = title, SourceKind = page is null ? Kinds.Text : Kinds.Web,
            TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted,
            RawSha256 = $"sha256:{Convert.ToHexStringLower(digest)}", SourceUrl = page?.AbsoluteUri, Pages = pages
        };
        await repository.SaveSourceAsync(courseId, source, ct).ConfigureAwait(false);
        return source;
    }
}
