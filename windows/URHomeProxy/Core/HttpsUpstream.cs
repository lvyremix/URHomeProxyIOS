using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using URHomeProxy.Models;

[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("URHomeProxy.Tests")]

namespace URHomeProxy.Core;

internal static class HttpsUpstream
{
    // The issued name may include a signed identifier required for SNI.
    internal static Uri Address(this ProxyEndpoint proxy)
    {
        if (Uri.TryCreate(proxy.HttpsProxyUrl, UriKind.Absolute, out var uri)
            && uri.Scheme == Uri.UriSchemeHttps && uri.Port > 0
            && uri.UserInfo.Length == 0 && uri.AbsolutePath == "/"
            && uri.Query.Length == 0 && uri.Fragment.Length == 0
            && (uri.IdnHost.Equals(proxy.ProxyHost, StringComparison.OrdinalIgnoreCase)
                || uri.IdnHost.EndsWith("." + proxy.ProxyHost, StringComparison.OrdinalIgnoreCase)))
            return uri;
        if (string.IsNullOrWhiteSpace(proxy.HttpsProxyUrl)
            && proxy.HttpsProxyPort is > 0 and <= 65535
            && Uri.CheckHostName(proxy.ProxyHost) != UriHostNameType.Unknown)
            return new UriBuilder("https", proxy.ProxyHost, proxy.HttpsProxyPort.Value).Uri;
        throw new InvalidOperationException("节点缺少有效的 HTTPS 代理地址，已阻止 HTTP 降级，请更换节点。");
    }

    internal static async Task<SslStream> ConnectAsync(ProxyEndpoint proxy, CancellationToken ct,
        X509Certificate2? testRoot = null)
    {
        var uri = proxy.Address();
        var tcp = new TcpClient { NoDelay = true };
        SslStream? tls = null;
        try
        {
            await tcp.ConnectAsync(uri.IdnHost, uri.Port, ct);
            tls = new SslStream(tcp.GetStream(), leaveInnerStreamOpen: false);
            var options = new SslClientAuthenticationOptions { TargetHost = uri.IdnHost };
            if (testRoot != null)
                options.CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust,
                    CustomTrustStore = { testRoot },
                    RevocationMode = X509RevocationMode.NoCheck
                };
            await tls.AuthenticateAsClientAsync(options, ct);
            return tls;
        }
        catch
        {
            tls?.Dispose();
            tcp.Dispose();
            throw;
        }
    }
}
