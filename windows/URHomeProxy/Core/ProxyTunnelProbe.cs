using System.Diagnostics;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public sealed record ProxyProbeResponse(int StatusCode, string Body, double ElapsedMs);

public interface IProxyProbe
{
    Task<ProxyProbeResponse> HttpsGetViaProxyAsync(
        ProxyEndpoint proxy,
        string targetHost,
        string path,
        TimeSpan timeout,
        Dictionary<string, string>? extraHeaders = null,
        CancellationToken ct = default);

    Task<(int StatusCode, long BytesRead, double TransferSeconds)> HttpsDownloadBenchmarkViaProxyAsync(
        ProxyEndpoint proxy,
        string targetHost,
        string path,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken ct = default) =>
        Task.FromResult((0, 0L, 0.0));
}

/// <summary>
/// Preemptive HTTP CONNECT + TLS tunnel prober.
/// URnetwork proxies drop unauthenticated CONNECT requests immediately without sending HTTP 407,
/// so Proxy-Authorization: Basic base64(auth_token:x) MUST be sent on the first CONNECT frame.
/// </summary>
public sealed class ProxyTunnelProbe : IProxyProbe
{
    public static string BuildBasicProxyAuthHeader(string authToken)
    {
        var raw = Encoding.UTF8.GetBytes($"{authToken}:x");
        return "Basic " + Convert.ToBase64String(raw);
    }

    public async Task<ProxyProbeResponse> HttpsGetViaProxyAsync(
        ProxyEndpoint proxy,
        string targetHost,
        string path,
        TimeSpan timeout,
        Dictionary<string, string>? extraHeaders = null,
        CancellationToken ct = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout);
        var token = linkedCts.Token;

        var sw = Stopwatch.StartNew();
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(proxy.ProxyHost, proxy.HttpProxyPort, token);

        using var netStream = tcp.GetStream();
        var connectReq = new StringBuilder()
            .Append($"CONNECT {targetHost}:443 HTTP/1.1\r\n")
            .Append($"Host: {targetHost}:443\r\n")
            .Append($"Proxy-Authorization: {BuildBasicProxyAuthHeader(proxy.AuthToken)}\r\n")
            .Append("Proxy-Connection: keep-alive\r\n\r\n")
            .ToString();

        var connectBytes = Encoding.ASCII.GetBytes(connectReq);
        await netStream.WriteAsync(connectBytes, token);
        await netStream.FlushAsync(token);

        var headBytes = await ReadUntilHeaderEndAsync(netStream, token);
        var statusLine = Encoding.Latin1.GetString(headBytes).Split("\r\n", 2)[0];
        if (!statusLine.Contains(" 200 ", StringComparison.Ordinal))
            throw new IOException($"Proxy CONNECT rejected: {statusLine}");

        using var ssl = new SslStream(netStream, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
        {
            TargetHost = targetHost
        }, token);

        var hasCustomUa = extraHeaders is not null &&
            extraHeaders.Keys.Any(k => k.Equals("User-Agent", StringComparison.OrdinalIgnoreCase));

        var httpReq = new StringBuilder()
            .Append($"GET {path} HTTP/1.1\r\n")
            .Append($"Host: {targetHost}\r\n");

        if (!hasCustomUa)
            httpReq.Append("User-Agent: curl/8.7.1\r\n");

        httpReq
            .Append("Accept-Encoding: identity\r\n")
            .Append("Connection: close\r\n");

        if (extraHeaders is not null)
        {
            foreach (var kv in extraHeaders)
                httpReq.Append($"{kv.Key}: {kv.Value}\r\n");
        }
        httpReq.Append("\r\n");

        await ssl.WriteAsync(Encoding.ASCII.GetBytes(httpReq.ToString()), token);
        await ssl.FlushAsync(token);

        using var ms = new MemoryStream();
        var buf = new byte[16384];
        while (ms.Length < 2 * 1024 * 1024)
        {
            int n;
            try
            {
                n = await ssl.ReadAsync(buf, token);
            }
            catch (IOException) when (ms.Length > 0)
            {
                break;
            }
            if (n <= 0) break;
            ms.Write(buf, 0, n);
        }

        sw.Stop();
        var rawBytes = ms.ToArray();
        var sepIdx = IndexOfHeaderSeparator(rawBytes);
        if (sepIdx < 0)
            throw new IOException("Malformed HTTP response from proxied target");

        var headerText = Encoding.Latin1.GetString(rawBytes, 0, sepIdx);
        var bodyBytes = rawBytes[(sepIdx + 4)..];

        var firstLine = headerText.Split("\r\n", 2)[0];
        var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var statusCode = parts.Length >= 2 && int.TryParse(parts[1], out var sc) ? sc : 0;

        if (headerText.Contains("transfer-encoding: chunked", StringComparison.OrdinalIgnoreCase))
            bodyBytes = DecodeChunked(bodyBytes);

        return new ProxyProbeResponse(statusCode, Encoding.UTF8.GetString(bodyBytes), sw.Elapsed.TotalMilliseconds);
    }

    public async Task<(int StatusCode, long BytesRead, double TransferSeconds)> HttpsDownloadBenchmarkViaProxyAsync(
        ProxyEndpoint proxy,
        string targetHost,
        string path,
        int maxBytes,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        linkedCts.CancelAfter(timeout);
        var token = linkedCts.Token;

        using var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(proxy.ProxyHost, proxy.HttpProxyPort, token);

        using var netStream = tcp.GetStream();
        var connectReq =
            $"CONNECT {targetHost}:443 HTTP/1.1\r\n" +
            $"Host: {targetHost}:443\r\n" +
            $"Proxy-Authorization: {BuildBasicProxyAuthHeader(proxy.AuthToken)}\r\n" +
            "Proxy-Connection: keep-alive\r\n\r\n";
        await netStream.WriteAsync(Encoding.ASCII.GetBytes(connectReq), token);
        await netStream.FlushAsync(token);

        var headBytes = await ReadUntilHeaderEndAsync(netStream, token);
        var statusLine = Encoding.Latin1.GetString(headBytes).Split("\r\n", 2)[0];
        if (!statusLine.Contains(" 200 ", StringComparison.Ordinal))
            return (0, 0L, 0.0);

        using var ssl = new SslStream(netStream, leaveInnerStreamOpen: false);
        await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = targetHost }, token);

        var httpReq =
            $"GET {path} HTTP/1.1\r\n" +
            $"Host: {targetHost}\r\n" +
            "User-Agent: curl/8.7.1\r\n" +
            "Accept-Encoding: identity\r\n" +
            "Connection: close\r\n\r\n";
        await ssl.WriteAsync(Encoding.ASCII.GetBytes(httpReq), token);
        await ssl.FlushAsync(token);

        var buf = new byte[32768];
        using var hdrBuf = new MemoryStream();
        var headerEnd = -1;
        long bytesRead = 0;

        while (hdrBuf.Length < 16384 && headerEnd < 0)
        {
            var n = await ssl.ReadAsync(buf, token);
            if (n <= 0) return (0, 0L, 0.0);
            hdrBuf.Write(buf, 0, n);
            var arr = hdrBuf.ToArray();
            headerEnd = IndexOfHeaderSeparator(arr);
            if (headerEnd >= 0)
            {
                var headerText = Encoding.Latin1.GetString(arr, 0, headerEnd);
                var firstLine = headerText.Split("\r\n", 2)[0];
                var parts = firstLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                var statusCode = parts.Length >= 2 && int.TryParse(parts[1], out var sc) ? sc : 0;
                if (statusCode != 200)
                    return (statusCode, 0L, 0.0);

                var initialBodyLen = arr.Length - (headerEnd + 4);
                var transferSw = Stopwatch.StartNew();
                if (initialBodyLen > 0)
                    bytesRead = Math.Min(initialBodyLen, maxBytes);

                while (bytesRead < maxBytes)
                {
                    int readN;
                    try
                    {
                        readN = await ssl.ReadAsync(buf, token);
                    }
                    catch (OperationCanceledException) when (bytesRead > 0)
                    {
                        break;
                    }
                    catch (IOException) when (bytesRead > 0)
                    {
                        break;
                    }
                    if (readN <= 0) break;
                    bytesRead += Math.Min(readN, maxBytes - bytesRead);
                }

                transferSw.Stop();
                return (200, bytesRead, Math.Max(0.05, transferSw.Elapsed.TotalSeconds));
            }
        }

        return (0, 0L, 0.0);
    }

    private static async Task<byte[]> ReadUntilHeaderEndAsync(Stream stream, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var one = new byte[1];
        while (ms.Length < 16384)
        {
            var n = await stream.ReadAsync(one, ct);
            if (n == 0)
                throw new IOException("Proxy closed connection during CONNECT handshake (auth rejected or dead node)");
            ms.WriteByte(one[0]);
            var arr = ms.GetBuffer();
            var len = (int)ms.Length;
            if (len >= 4 && arr[len - 4] == '\r' && arr[len - 3] == '\n' && arr[len - 2] == '\r' && arr[len - 1] == '\n')
                return ms.ToArray();
        }
        throw new IOException("Proxy CONNECT response header exceeded limit");
    }

    private static int IndexOfHeaderSeparator(byte[] data)
    {
        for (var i = 0; i <= data.Length - 4; i++)
        {
            if (data[i] == '\r' && data[i + 1] == '\n' && data[i + 2] == '\r' && data[i + 3] == '\n')
                return i;
        }
        return -1;
    }

    public static byte[] DecodeChunked(byte[] data)
    {
        using var output = new MemoryStream();
        var pos = 0;
        while (pos < data.Length)
        {
            var lineEnd = -1;
            for (var i = pos; i < data.Length - 1; i++)
            {
                if (data[i] == '\r' && data[i + 1] == '\n')
                {
                    lineEnd = i;
                    break;
                }
            }
            if (lineEnd < 0) break;

            var sizeHex = Encoding.ASCII.GetString(data, pos, lineEnd - pos).Split(';', 2)[0].Trim();
            if (!int.TryParse(sizeHex, System.Globalization.NumberStyles.HexNumber, null, out var chunkSize))
                break;
            if (chunkSize <= 0) break;

            pos = lineEnd + 2;
            if (pos + chunkSize > data.Length)
            {
                output.Write(data, pos, data.Length - pos);
                break;
            }
            output.Write(data, pos, chunkSize);
            pos += chunkSize + 2;
        }
        return output.ToArray();
    }
}
