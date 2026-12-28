using System.Net;
using System.Net.Sockets;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Llm;

/// <summary>
/// 统一出站公网 HTTPS <see cref="HttpClient"/> 工厂（单一事实来源）。
/// </summary>
/// <remarks>
/// 遵循安全边界约定：
/// 1) 始终禁用自动重定向（<c>AllowAutoRedirect = false</c>），防止经 301/302 跳转至内网或云元数据地址；
/// 2) 统一设置 <c>PooledConnectionLifetime = 5 min</c>，复用连接池并响应 DNS 轮换；
/// 3) 通过 <c>SocketsHttpHandler.ConnectCallback</c> 在建连前解析 DNS 并用 <see cref="PublicNetworkAddressPolicy.IsDisallowedAddress"/>
///    核验全部解析出的 IP，随后直连已核验的 <see cref="IPAddress"/>，消除 DNS 重绑定（DNS Rebinding）与 TOCTOU SSRF 绕过。
/// </remarks>
public static class SafeHttpClientFactory
{
    public static HttpClient CreatePublicHttpsClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            // 不继承进程代理或站点 Cookie。连接检查的主机必须是实际请求主机，网页导入也不能沿用先前授权。
            UseProxy = false,
            UseCookies = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = ConnectToVerifiedPublicHostAsync
        };
        return new HttpClient(handler, disposeHandler: true);
    }

    internal static async ValueTask<Stream> ConnectToVerifiedPublicHostAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        var host = context.DnsEndPoint.Host;
        if (PublicNetworkAddressPolicy.IsDisallowedHostOrIp(host))
        {
            throw new HttpRequestException($"已拦截不安全的出站目标主机：{host}");
        }

        IPAddress[] addresses;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literalIp))
        {
            addresses = [literalIp];
        }
        else
        {
            addresses = await Dns.GetHostAddressesAsync(host, cancellationToken).ConfigureAwait(false);
        }

        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"无法解析出站目标主机地址：{host}");
        }

        // 若任一解析出的地址落在回环/私网/CGNAT/云元数据/组播/保留段，整体拒绝建连，防止双记录 DNS 重绑定绕过。
        foreach (var addr in addresses)
        {
            if (PublicNetworkAddressPolicy.IsDisallowedAddress(addr))
            {
                throw new HttpRequestException($"出站目标 {host} 解析到受禁内部地址 {addr}，已拒绝连接（SSRF 防护）。");
            }
        }

        Exception? lastException = null;
        foreach (var addr in addresses)
        {
            var socket = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
            {
                NoDelay = true
            };
            try
            {
                await socket.ConnectAsync(addr, context.DnsEndPoint.Port, cancellationToken).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                socket.Dispose();
                lastException = ex;
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }

        throw new HttpRequestException($"无法连接已校验的公网主机 {host}。", lastException);
    }
}
