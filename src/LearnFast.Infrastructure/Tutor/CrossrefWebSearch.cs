using System.Net.Http.Json;
using System.Text.Json.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Tutor;
using LearnFast.Infrastructure.Serialization;

namespace LearnFast.Infrastructure.Tutor;

/// <summary>显式搜索 Crossref 文献索引。生产客户端只连接经过公网 IP 校验的固定 HTTPS 站点，不跟随重定向。</summary>
/// <remarks>仅获取书目字段，不访问出版商网站或下载全文，不使用代理工具自动扩展关键词。</remarks>
public sealed class CrossrefWebSearch(HttpClient http) : ITutorWebSearch
{
    private const int ResponseLimit = 256 * 1024;

    public async Task<IReadOnlyList<TutorWebSourcePayload>> SearchAsync(string query, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        query = query.Trim();
        if (query.Length > TutorWebSources.MaxQueryLength || query.Any(char.IsControl))
            throw new ArgumentException(nameof(query));
        var address = "https://api.crossref.org/works?query.bibliographic=" + Uri.EscapeDataString(query)
            + $"&rows={TutorWebSources.MaxResults}&select=DOI,title,publisher";
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.UserAgent.ParseAdd("LearnFast/" + typeof(CrossrefWebSearch).Assembly.GetName().Version!.ToString(3)
            + " (https://github.com/devhxj/LearnFast)");
        request.Headers.Accept.ParseAdd("application/json");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > ResponseLimit ||
            !string.Equals(response.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Crossref response");
        await response.Content.LoadIntoBufferAsync(ResponseLimit, token).ConfigureAwait(false);
        var body = await response.Content.ReadFromJsonAsync(InfrastructureJsonContext.Default.CrossrefResponse, token).ConfigureAwait(false);
        if (body is not { Status: "ok", Message.Items: { } results }) throw new InvalidDataException("Crossref response");

        var list = new List<TutorWebSourcePayload>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in results)
        {
            if (item is not { Doi: { } doi, Title: [string title, ..] }) continue;
            var source = new TutorWebSourcePayload(title.Trim(), item.Publisher?.Trim() ?? "", doi.Trim());
            if (TutorWebSources.IsValid(source) && seen.Add(source.Doi)) list.Add(source);
            if (list.Count >= TutorWebSources.MaxResults) break;
        }
        return list;
    }
}

/// <summary>Crossref works REST 只读取选定字段，保持外部协议命名与内部课程契约分开。</summary>
public sealed record CrossrefResponse(string? Status, CrossrefResponse.MatchList? Message)
{
    public sealed record MatchList(Work?[]? Items);
    public sealed record Work([property: JsonPropertyName("DOI")] string? Doi, string?[]? Title, string? Publisher);
}
