using System.Net;
using System.Text.RegularExpressions;
using LearnFast.Contracts;
using LearnFast.Contracts.Phase3;

namespace LearnFast.Core.Security;

/// <summary>
/// 三期 M3.1 Moodle/Canvas 三层只读安全分类器与授权超时门禁（纯 Core 逻辑）。
/// </summary>
/// <remarks>
/// 1) 第一层：纯逻辑危险动作分类，仅允许同源公网 HTTPS <c>GET</c>/<c>HEAD</c> 只读课件请求；
///    拦截一切写请求、作业提交/考试作答/发帖/缴费动作、私网/回环/非 HTTPS 协议，以及验证码/反爬拦截墙（绝不绕过）；
/// 2) 第二层：页面内容包裹进 <see cref="PromptFenceBuilder"/> 随机编号围栏并标为 <c>external_untrusted</c>；
/// 3) 第三层：同步授权默认超时拒绝（默认 2 分钟）。
/// </remarks>
public static partial class LmsActionSafetyClassifier
{
    public static readonly TimeSpan DefaultAuthTimeout = TimeSpan.FromMinutes(2);

    public static LmsActionClassificationPayload Classify(
        string httpMethod,
        string rawUrl,
        string allowedOrigin,
        bool hasCaptchaOrWafSignal = false,
        string? actionLabel = null)
    {
        var method = (httpMethod ?? string.Empty).Trim().ToUpperInvariant();
        var safeUrl = rawUrl ?? string.Empty;
        if (hasCaptchaOrWafSignal)
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth,
                method,
                safeUrl,
                "anti_bot_or_auth_wall",
                "检测到验证码、登录挑战或反爬拦截墙，已立即停止同步（请由用户在可见界面手动完成）。");
        }

        if (!Uri.TryCreate(safeUrl.Trim(), UriKind.Absolute, out var target)
            || !Uri.TryCreate(allowedOrigin?.Trim(), UriKind.Absolute, out var origin))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl,
                method,
                safeUrl,
                "invalid_url",
                "目标地址或授权来源无效。");
        }

        if (!string.Equals(target.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl,
                method,
                safeUrl,
                "non_https_scheme",
                $"只允许 HTTPS 协议，已拦截 {target.Scheme}:。");
        }

        if (!string.IsNullOrEmpty(target.UserInfo))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl,
                method,
                safeUrl,
                "embedded_credentials",
                "禁止在地址中内嵌用户名或密码。");
        }

        if (IsDisallowedHostOrIp(target.DnsSafeHost))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl,
                method,
                safeUrl,
                "ssrf_private_or_loopback",
                $"已拦截回环、私网或本地主机地址：{target.Host}。");
        }

        if (!string.Equals(target.Scheme, origin.Scheme, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(target.DnsSafeHost.TrimEnd('.'), origin.DnsSafeHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)
            || target.Port != origin.Port)
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl,
                method,
                safeUrl,
                "cross_origin_blocked",
                $"仅允许访问已授权同源站点：{origin.GetLeftPart(UriPartial.Authority)}。");
        }

        if (method is not ("GET" or "HEAD"))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockMutating,
                method,
                safeUrl,
                "mutating_http_method",
                $"三期只读同步禁止 {method} 请求。");
        }

        var pathAndQuery = DecodePathAndQueryBounded(target.PathAndQuery);
        if (CaptchaPathRegex().IsMatch(pathAndQuery))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth,
                method,
                safeUrl,
                "auth_challenge_path",
                "目标路径疑似验证码或认证拦截页，已停止自动访问。");
        }

        if (MutatingRouteRegex().IsMatch(pathAndQuery)
            || (!string.IsNullOrWhiteSpace(actionLabel) && MutatingLabelRegex().IsMatch(actionLabel)))
        {
            return new LmsActionClassificationPayload(
                LearnFastDomainConstants.LmsActionVerdicts.BlockMutating,
                method,
                safeUrl,
                "mutating_lms_action",
                "已拦截提交作业、考试、发帖、选课、评分或支付类危险操作。");
        }

        return new LmsActionClassificationPayload(
            LearnFastDomainConstants.LmsActionVerdicts.AllowRead,
            method,
            safeUrl,
            "read_only_allowed",
            "同源只读课件请求已放行。");
    }

    /// <summary>交互窗口与自动同步共用只读边界。仅在可见窗口允许站点标准登录表单，不向自动同步开放 POST。</summary>
    public static bool AllowsBrowserRequest(string platform, string method, string address, string origin)
    {
        if (platform is not (LearnFastDomainConstants.LmsPlatforms.Moodle or LearnFastDomainConstants.LmsPlatforms.Canvas)) return false;
        if (Classify("GET", address, origin).Verdict != LearnFastDomainConstants.LmsActionVerdicts.AllowRead) return false;
        if (method is "GET" or "HEAD") return true;
        if (method != "POST") return false;
        var target = new Uri(address);
        return target.AbsolutePath == (platform == LearnFastDomainConstants.LmsPlatforms.Moodle ? "/login/index.php" : "/login/canvas")
            && target.Query.Length == 0;
    }

    public static bool IsDisallowedHostOrIp(string host) =>
        PublicNetworkAddressPolicy.IsDisallowedHostOrIp(host);

    public static bool IsDisallowedIp(IPAddress ip) =>
        PublicNetworkAddressPolicy.IsDisallowedAddress(ip);

    public static string WrapSyncedContent(string sourceLabel, string content) =>
        PromptFenceBuilder.WrapUntrustedData(content, sourceLabel);

    public static bool IsAuthorizationActive(DateTimeOffset grantedAtUtc, DateTimeOffset utcNow, TimeSpan? timeout = null) =>
        utcNow >= grantedAtUtc && utcNow <= grantedAtUtc.Add(timeout ?? DefaultAuthTimeout);

    /// <summary>对百分号编码路径最多解码两轮，防止 /%73ubmit 或双重编码绕过路由分类。</summary>
    private static string DecodePathAndQueryBounded(string raw)
    {
        var current = raw;
        for (var i = 0; i < 2; i++)
        {
            string decoded;
            try
            {
                decoded = Uri.UnescapeDataString(current);
            }
            catch (UriFormatException)
            {
                break;
            }

            if (string.Equals(decoded, current, StringComparison.Ordinal))
            {
                break;
            }

            current = decoded;
        }

        return current;
    }

    [GeneratedRegex(@"(?i)(captcha|turnstile|recaptcha|hcaptcha|cdn-cgi/challenge)", RegexOptions.CultureInvariant)]
    private static partial Regex CaptchaPathRegex();

    [GeneratedRegex(@"(?i)/(submit|submissions?|attempt|processattempt|finishattempt|posts?|replies?|reply|comments?|grades?|enroll|unenroll|delete|checkout|pay(ment)?|cart)(?=$|[/?&#\.])", RegexOptions.CultureInvariant)]
    private static partial Regex MutatingRouteRegex();

    [GeneratedRegex(@"(?i)\b(submit|turn\s+in|finish\s+attempt|post\s+reply|delete|checkout|pay\s+now|unenroll)\b|提交|交卷|发帖|删除|支付|退课", RegexOptions.CultureInvariant)]
    private static partial Regex MutatingLabelRegex();
}
