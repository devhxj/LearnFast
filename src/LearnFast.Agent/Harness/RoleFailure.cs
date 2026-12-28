using System.Net;
using LearnFast.Core.Abstractions;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.Agent.Harness;

/// <summary>统一处理直接调用和 Harness 包装的 HTTP 异常。供应商正文可能包含请求内容，不能写进运行记录。</summary>
internal readonly record struct RoleFailure(string EndReason, string Message, TimeSpan? RetryAfter = null)
{
    internal static RoleFailure FromException(Exception error)
    {
        // 包装异常只在单一因果链上展开，多路失败不能当作一次安全的限流重试。
        for (Exception? current = error; current is not null; current = current.InnerException)
        {
            if (current is AggregateException { InnerExceptions.Count: > 1 }) break;
            if (current is not HttpRequestException http) continue;
            var provider = http as IModelRequestFailure;
            if (provider?.IsRateLimit ?? http.StatusCode == HttpStatusCode.TooManyRequests)
                return new(EndReasons.RateLimited, "HTTP 429", provider?.RetryAfter);
            if (provider is not null) return new(EndReasons.Paused, http.Message);
            if (http.StatusCode is { } status) return new(EndReasons.Failed, $"HTTP {(int)status}");
            // 连接错误可能附带请求 URI 和查询参数，运行记录只需要稳定的网络错误分类。
            return new(EndReasons.Failed, $"HTTP {http.HttpRequestError}");
        }
        return new(EndReasons.Failed, error.Message);
    }
}
