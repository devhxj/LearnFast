using System.Net;
using System.Net.Http.Headers;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;
using Artifact = LearnFast.Infrastructure.LocalModels.LocalModelPackage.Artifact;

namespace LearnFast.Infrastructure.LocalModels;

/// <summary>下载固定清单中的文件。调用者提供无 Cookie、无自动重定向且建连时校验全部 IP 的公共 HTTPS 客户端。</summary>
/// <remarks>只有模型站点和其对象存储之间允许跨源。临时签名地址不写入配置、事件或日志。</remarks>
internal static class LocalModelDownload
{
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(45);
    // ModelScope 的文件 CDN 拒绝缺少 User-Agent 的请求。跳转后也沿用本应用的产品标识。
    private static readonly ProductInfoHeaderValue Product =
        new("LearnFast", typeof(LocalModelDownload).Assembly.GetName().Version!.ToString(3));

    internal static async Task FetchAsync(HttpClient client, Artifact asset, string part, Action<long> progress, CancellationToken ct)
    {
        // 每次请求都从固定地址重新获取签名，续传只以磁盘上已落盘的前缀为准。
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await FetchOnceAsync(client, asset, part, progress, ct).ConfigureAwait(false);
                return;
            }
            catch (Exception error) when (attempt < 2 && !ct.IsCancellationRequested && IsTransient(error))
            {
                await Task.Delay(TimeSpan.FromSeconds(1 << attempt), ct).ConfigureAwait(false);
            }
        }
    }

    private static bool IsTransient(Exception error) => error is OperationCanceledException or HttpIOException or
        HttpRequestException { StatusCode: HttpStatusCode.RequestTimeout or HttpStatusCode.BadGateway or
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout } or
        HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError or HttpRequestError.ResponseEnded or
            HttpRequestError.NameResolutionError, InnerException: not HttpRequestException };

    private static async Task FetchOnceAsync(HttpClient client, Artifact asset, string part, Action<long> progress, CancellationToken ct)
    {
        if (File.Exists(part) && !LocalFile.IsRegular(part)) throw new InvalidDataException("Model file");
        var previous = File.Exists(part) ? new FileInfo(part).Length : 0;
        if (previous >= asset.Size)
        {
            if (previous == asset.Size && await LocalModelInstaller.MatchesAsync(part, asset, ct).ConfigureAwait(false))
            {
                progress(asset.Size);
                return;
            }
            File.Delete(part);
            previous = 0;
        }

        using var idle = CancellationTokenSource.CreateLinkedTokenSource(ct);
        idle.CancelAfter(IdleTimeout);
        using var response = await RequestAsync(client, asset.Url, previous, idle.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var headers = response.Content.Headers;
        var range = headers.ContentRange;
        if (response.StatusCode == HttpStatusCode.PartialContent && range is null ||
            range is not null && (range.Unit != "bytes" || range.From != previous ||
                range.To != asset.Size - 1 || range.Length != asset.Size))
            throw new InvalidDataException("Content-Range");

        // 一些小文件服务忽略 Range 并返回完整内容，另一些在返回 200 时仍附上有效的 Content-Range。
        var start = range?.From ?? 0;
        if (headers.ContentLength is long length && length != asset.Size - start)
            throw new InvalidDataException("Content-Length");
        await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        var temp = part + "." + Guid.NewGuid().ToString("N");
        long received = 0;
        var created = false;
        try
        {
            await using var output = StoragePaths.CreatePrivateFile(temp);
            created = true;
            if (start > 0)
            {
                // 复制断点前缀到本次独占的新文件，绝不以写模式打开先前留在磁盘上的文件。
                await using var existing = LocalFile.OpenRead(part);
                if (existing.Length != start) throw new IOException("Partial model changed");
                await existing.CopyToAsync(output, ct).ConfigureAwait(false);
                received = start;
            }
            progress(received);
            var buffer = new byte[128 * 1024];
            while (received < asset.Size)
            {
                idle.CancelAfter(IdleTimeout);
                var read = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException();
                if (read > asset.Size - received) throw new InvalidDataException("Model length");
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                received += read;
                progress(received);
            }
            idle.CancelAfter(IdleTimeout);
            if (await input.ReadAsync(buffer.AsMemory(0, 1), idle.Token).ConfigureAwait(false) != 0)
            {
                // 本次响应超长，不能让截断的前缀在下一次启动时被当作完整下载。
                received = 0;
                throw new InvalidDataException("Model length");
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
            output.Flush(flushToDisk: true);
        }
        finally
        {
            // 取消、超时和临时断网均可续传。断点文件在最终哈希复核前始终不参与模型发现。
            if (created)
            {
                if (received > previous) File.Move(temp, part, overwrite: true);
                else File.Delete(temp);
            }
        }
    }

    private static async Task<HttpResponseMessage> RequestAsync(HttpClient client, Uri source, long start, CancellationToken ct)
    {
        var url = source;
        for (var hop = 0; hop <= 5; hop++)
        {
            if (!Allowed(source, url)) throw new InvalidDataException("Model redirect");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.Add(Product);
            if (start > 0) request.Headers.Range = new RangeHeaderValue(start, null);
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if (response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or
                HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                return response;
            using (response)
            {
                if (response.Headers.Location is not { } location || !Uri.TryCreate(url, location, out var next))
                    throw new InvalidDataException("Model redirect");
                url = next;
            }
        }
        throw new InvalidDataException("Too many redirects");
    }

    private static bool Allowed(Uri source, Uri target)
    {
        if (target.Scheme != Uri.UriSchemeHttps || !target.IsDefaultPort || target.UserInfo.Length != 0 ||
            target.Fragment.Length != 0 || PublicNetworkAddressPolicy.IsDisallowedHostOrIp(target.IdnHost))
            return false;
        return PublicNetworkAddressPolicy.SameOrigin(source, target) || source.IdnHost switch
        {
            "github.com" => target.IdnHost is "release-assets.githubusercontent.com" or "objects.githubusercontent.com",
            "modelscope.cn" => target.IdnHost.StartsWith("cdn-lfs-", StringComparison.Ordinal) &&
                target.IdnHost.EndsWith(".modelscope.cn", StringComparison.Ordinal),
            _ => false
        };
    }
}
