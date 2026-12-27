using LearnFast.Contracts;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.Infrastructure.Lms;

/// <summary>仅从用户显式提供的 HTTPS 地址获取课件。每次授权仅用于该来源，不共享登录状态或浏览器凭据。</summary>
public static class LmsMaterialReader
{
    public const long MaxBytes = 64L * 1024 * 1024;

    internal static IReadOnlyList<string> Extensions { get; } = [".srt", ".vtt", ".pdf", ".docx", ".pptx", ".png", ".jpeg", ".jpg", ".txt"];
    internal static bool Supported(string name) => Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);

    public static async Task<string> DownloadAsync(string url, string directory, CancellationToken ct)
    {
        using var client = SafeHttpClientFactory.CreatePublicHttpsClient();
        return await DownloadAsync(client, url, directory, ct).ConfigureAwait(false);
    }

    internal static async Task<string> DownloadAsync(HttpClient client, string url, string directory, CancellationToken ct)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var target)) throw new InvalidDataException("HTTPS");
        var origin = target.GetLeftPart(UriPartial.Authority);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(LmsActionSafetyClassifier.DefaultAuthTimeout);
        for (var hop = 0; hop <= 5; hop++)
        {
            var decision = LmsActionSafetyClassifier.Classify("GET", target.AbsoluteUri, origin);
            if (decision.Verdict != LearnFastDomainConstants.LmsActionVerdicts.AllowRead)
                throw new InvalidDataException(decision.ReasonCode);
            using var response = await client.GetAsync(target, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            if (response.StatusCode is System.Net.HttpStatusCode.Redirect or System.Net.HttpStatusCode.MovedPermanently
                or System.Net.HttpStatusCode.SeeOther or System.Net.HttpStatusCode.TemporaryRedirect or System.Net.HttpStatusCode.PermanentRedirect
                && response.Headers.Location is { } location)
            {
                target = new Uri(target, location);
                continue;
            }
            response.EnsureSuccessStatusCode();
            var headers = response.Content.Headers;
            if (headers.ContentLength > MaxBytes || headers.ContentType?.MediaType is "text/html" or "application/xhtml+xml")
                throw new InvalidDataException("LMS · auth_required_or_too_large");
            var name = headers.ContentDisposition?.FileNameStar ?? headers.ContentDisposition?.FileName?.Trim('"') ?? target.AbsolutePath;
            var ext = Path.GetExtension(name).ToLowerInvariant();
            if (!Supported(name))
                throw new InvalidDataException("LMS · unsupported_media");
            await using var input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            return await SaveAsync(input, ext, directory, timeout.Token).ConfigureAwait(false);
        }
        throw new InvalidDataException("LMS · redirects");
    }

    internal static async Task<string> SaveAsync(Stream input, string ext, string directory, CancellationToken ct)
    {
        var path = Path.Combine(directory, $"material{ext}");
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);

        var buffer = new byte[65536];
        while (await input.ReadAsync(buffer, ct).ConfigureAwait(false) is var count && count != 0)
        {
            if (output.Length + count > MaxBytes) throw new InvalidDataException("LMS · size");
            await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
        }
        if (output.Length == 0) throw new InvalidDataException("LMS · empty");
        return path;
    }
}
