using System.Net;
using System.Net.Sockets;

namespace LearnFast.Core.Security;

/// <summary>
/// 公网 HTTPS 与 SSRF 防护统一地址策略（单一事实来源，供 <see cref="LmsActionSafetyClassifier"/>、
/// <c>LlmEndpoint</c> 与出站 HTTP <c>ConnectCallback</c> 共同调用）。
/// </summary>
public static class PublicNetworkAddressPolicy
{
    /// <summary>可存入资料清单的公开网页地址。只有用户主动提交的地址可用于首次下载，课程内容中的链接不会触发下载。</summary>
    public static bool IsPublicPage(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Scheme == Uri.UriSchemeHttps && uri.AbsoluteUri.Length <= 4096 &&
        uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 &&
        !IsDisallowedHostOrIp(uri.IdnHost);

    public static bool SameOrigin(Uri target, Uri origin) =>
        target.Scheme == origin.Scheme && target.Port == origin.Port &&
        target.IdnHost.TrimEnd('.').Equals(origin.IdnHost.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    /// <summary>校验主机名或字面量 IP 是否属于禁止访问的本机/私网/保留地址（自动去除 FQDN 尾点）。</summary>
    public static bool IsDisallowedHostOrIp(string? host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return true;
        }

        // 归一化去除首尾空白、方括号（IPv6 字面量）与 DNS FQDN 尾点（如 "localhost." / "foo.local."）。
        var normalized = host.Trim().Trim('[', ']').TrimEnd('.');
        if (normalized.Length == 0)
        {
            return true;
        }

        if (string.Equals(normalized, "localhost", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(".localdomain", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IPAddress.TryParse(normalized, out var ip))
        {
            return IsDisallowedAddress(ip);
        }

        return false;
    }

    /// <summary>
    /// 校验解析后的 <see cref="IPAddress"/> 是否位于回环、私网、CGNAT/云元数据、链路本地、组播或保留地址段。
    /// </summary>
    public static bool IsDisallowedAddress(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);

        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            Span<byte> b = stackalloc byte[4];
            if (!ip.TryWriteBytes(b, out var written) || written != 4)
            {
                return true;
            }

            return IsDisallowedIpv4Bytes(b);
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal || ip.IsIPv6Multicast)
            {
                return true;
            }

            Span<byte> b = stackalloc byte[16];
            if (!ip.TryWriteBytes(b, out var written) || written != 16)
            {
                return true;
            }

            // 未指定 (::) 与回环 (::1) 已由上方拦截；补充拦截：
            // 1) IPv4-compatible IPv6 (::w.x.y.z，前 12 字节全 0)
            var first12Zero = true;
            for (var i = 0; i < 12; i++)
            {
                if (b[i] != 0)
                {
                    first12Zero = false;
                    break;
                }
            }

            if (first12Zero)
            {
                return true;
            }

            // 2) NAT64 well-known prefix 64:ff9b::/96 (内嵌 IPv4 在末 4 字节) 与 local-use 64:ff9b:1::/48
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xff && b[3] == 0x9b)
            {
                if (b[4] == 0 && b[5] == 1)
                {
                    return true;
                }

                if (b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0 && b[8] == 0 && b[9] == 0 && b[10] == 0 && b[11] == 0)
                {
                    return IsDisallowedIpv4Bytes(b[12..16]);
                }
            }

            // 3) 6to4 (2002::/16，内嵌 IPv4 在 b[2..6])
            if (b[0] == 0x20 && b[1] == 0x02)
            {
                return IsDisallowedIpv4Bytes(b[2..6]);
            }

            // 4) Teredo (2001:0000::/32)、文档段 (2001:0db8::/32)、discard (0100::/64)
            if (b[0] == 0x20 && b[1] == 0x01 && ((b[2] == 0x00 && b[3] == 0x00) || (b[2] == 0x0d && b[3] == 0xb8)))
            {
                return true;
            }

            if (b[0] == 0x01 && b[1] == 0x00 && b[2] == 0 && b[3] == 0 && b[4] == 0 && b[5] == 0 && b[6] == 0 && b[7] == 0)
            {
                return true;
            }

            return false;
        }

        // 未知地址族默认拒绝。
        return true;
    }

    private static bool IsDisallowedIpv4Bytes(ReadOnlySpan<byte> b) =>
        b[0] == 0                                        // 0.0.0.0/8 ("this network")
        || b[0] == 10                                    // 10.0.0.0/8 (RFC 1918)
        || (b[0] == 100 && (b[1] & 0xC0) == 64)          // 100.64.0.0/10 (RFC 6598 CGNAT / 云元数据 100.100.100.200)
        || b[0] == 127                                   // 127.0.0.0/8 (loopback)
        || (b[0] == 169 && b[1] == 254)                  // 169.254.0.0/16 (link-local / AWS/Azure/GCP 元数据)
        || (b[0] == 172 && b[1] is >= 16 and <= 31)      // 172.16.0.0/12 (RFC 1918)
        || (b[0] == 192 && b[1] == 0 && b[2] is 0 or 2)  // 192.0.0.0/24 (IETF), 192.0.2.0/24 (TEST-NET-1)
        || (b[0] == 192 && b[1] == 168)                  // 192.168.0.0/16 (RFC 1918)
        || (b[0] == 198 && (b[1] is 18 or 19))           // 198.18.0.0/15 (benchmarking)
        || (b[0] == 198 && b[1] == 51 && b[2] == 100)    // 198.51.100.0/24 (TEST-NET-2)
        || (b[0] == 203 && b[1] == 0 && b[2] == 113)     // 203.0.113.0/24 (TEST-NET-3)
        || b[0] >= 224;                                  // 224.0.0.0/4 (multicast) & 240.0.0.0/4 (reserved/broadcast)
}
