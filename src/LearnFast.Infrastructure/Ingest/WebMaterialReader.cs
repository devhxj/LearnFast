using System.Net;
using System.Text;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>仅在用户提交公开网页地址时执行一次只读请求。每次跳转复核同源策略，连接层再检查真实 IP。</summary>
/// <remarks>桌面端使用 SafeHttpClientFactory 创建无凭据、无 Cookie、无自动跳转的客户端。
/// 解析器只接收有长度上限的文本，不会访问正文中的资源或执行脚本。</remarks>
public sealed class WebMaterialReader(TextMaterialReader text, HttpClient client)
{
    private const int MaxRedirects = 5;
    private const int MaxBytes = 4 * 1024 * 1024;
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static Uri? PublicPage(string? address)
    {
        if (!Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var url)) return null;
        if (url.Fragment.Length > 0) url = new Uri(url.GetLeftPart(UriPartial.Query));
        return PublicNetworkAddressPolicy.IsPublicPage(url) ? url : null;
    }

    public async Task<SourceManifestPayload> ReadAsync(string courseId, string sourceId, string address,
        CancellationToken cancellationToken = default)
    {
        var origin = PublicPage(address) ?? throw new InvalidDataException("HTTPS");
        var page = origin;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        var ct = timeout.Token;
        for (var i = 0; i <= MaxRedirects; i++)
        {
            ct.ThrowIfCancellationRequested();
            using var response = await client.GetAsync(page, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(page, location, out var target) ||
                    PublicPage(target.AbsoluteUri) is not { } next || !PublicNetworkAddressPolicy.SameOrigin(next, origin))
                    throw new InvalidDataException("Redirect");
                page = next;
                continue;
            }

            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            var type = headers.ContentType?.MediaType?.ToLowerInvariant();
            if (headers.ContentLength > MaxBytes || type is not ("text/html" or "text/plain" or "application/xhtml+xml"))
                throw new InvalidDataException("Content-Type");
            var charset = headers.ContentType?.CharSet?.Trim('"', ' ').ToLowerInvariant();
            Encoding encoding = charset switch
            {
                null or "" or "utf8" or "utf-8" or "us-ascii" => Utf8,
                "iso-8859-1" => Encoding.Latin1,
                _ => throw new InvalidDataException("Charset")
            };
            await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var block = new byte[64 * 1024];
            while (true)
            {
                var count = await stream.ReadAsync(block, ct).ConfigureAwait(false);
                if (count == 0) break;
                if (buffer.Length + count > MaxBytes) throw new InvalidDataException("Content-Length");
                buffer.Write(block, 0, count);
            }
            ct.ThrowIfCancellationRequested();
            var bytes = buffer.GetBuffer().AsSpan(0, checked((int)buffer.Length));
            if (charset == "us-ascii" && bytes.ContainsAnyInRange((byte)128, byte.MaxValue))
                throw new InvalidDataException("Charset");
            string value;
            try { value = encoding.GetString(bytes).TrimStart('\uFEFF'); }
            catch (DecoderFallbackException ex) { throw new InvalidDataException("Charset", ex); }
            var body = type == "text/plain" ? value : WebPageText.Extract(value, ct);
            return await text.SaveAsync(courseId, sourceId, body, page.IdnHost, page, ct).ConfigureAwait(false);
        }
        throw new InvalidDataException("Redirects");
    }
}
