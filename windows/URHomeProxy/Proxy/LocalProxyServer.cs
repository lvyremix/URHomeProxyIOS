using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;
using URHomeProxy.Core;
using URHomeProxy.Models;

namespace URHomeProxy.Proxy;

/// <summary>
/// Mixed local HTTP/HTTPS CONNECT + SOCKS5 proxy server.
/// Transparently injects URnetwork's preemptive Proxy-Authorization header upstream so
/// Windows System Proxy, browsers, and LAN-connected iPhones never get auth popups.
/// </summary>
public sealed class LocalProxyServer : IAsyncDisposable
{
    private readonly SplitRouter _router;
    private readonly object _lock = new();
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private Task? _speedSamplerLoop;

    private volatile ProxyEndpoint? _upstream;
    private volatile string? _lockedIp;
    private volatile string? _lockedCountry;
    private volatile string _driftStatus = "idle";
    private DateTimeOffset? _lastDriftCheck;
    private volatile bool _killSwitchEnabled = true;
    private volatile bool _killSwitchTripped;
    private volatile string? _killSwitchReason;

    private int _port = 18790;
    private bool _lanShare;
    private bool _running;
    private int _activeConnections;
    private long _totalBytesUp;
    private long _totalBytesDown;
    private long _speedUpBps;
    private long _speedDownBps;

    public SplitRouter Router => _router;

    internal System.Security.Cryptography.X509Certificates.X509Certificate2? TestRoot { get; init; }

    public LocalProxyServer(SplitRouter router)
    {
        _router = router;
    }

    public bool IsRunning => _running;
    public int Port => _port;
    public bool LanShare => _lanShare;
    public string BindAddress => _lanShare ? "0.0.0.0" : "127.0.0.1";

    public void SetUpstream(ProxyEndpoint? proxy, string? lockedIp, string? lockedCountry)
    {
        _upstream = proxy;
        _lockedIp = lockedIp;
        _lockedCountry = lockedCountry;
        _driftStatus = proxy is null ? "idle" : "locked";
        if (proxy is not null)
        {
            _killSwitchTripped = false;
            _killSwitchReason = null;
        }
    }

    public void SetKillSwitchEnabled(bool enabled)
    {
        _killSwitchEnabled = enabled;
        if (!enabled)
        {
            _killSwitchTripped = false;
            _killSwitchReason = null;
        }
    }

    public void TripKillSwitch(string reason)
    {
        _killSwitchTripped = true;
        _killSwitchReason = reason;
    }

    public void ResetKillSwitch()
    {
        _killSwitchTripped = false;
        _killSwitchReason = null;
    }

    public bool IsKillSwitchTripped => _killSwitchEnabled && _killSwitchTripped;

    public void SetDriftStatus(string status)
    {
        _driftStatus = status;
        _lastDriftCheck = DateTimeOffset.UtcNow;
    }

    public LocalProxyStatus GetStatus(bool systemProxyEnabled) => new(
        _running,
        BindAddress,
        _port,
        _lanShare,
        _router.Mode,
        systemProxyEnabled,
        _lockedIp,
        _lockedCountry,
        Volatile.Read(ref _activeConnections),
        Interlocked.Read(ref _totalBytesUp),
        Interlocked.Read(ref _totalBytesDown),
        Interlocked.Read(ref _speedUpBps),
        Interlocked.Read(ref _speedDownBps),
        _driftStatus,
        _lastDriftCheck,
        _killSwitchEnabled,
        _killSwitchTripped,
        _killSwitchReason);

    public Task StartAsync(int port, bool lanShare)
    {
        lock (_lock)
        {
            if (_running && _port == port && _lanShare == lanShare)
                return Task.CompletedTask;
        }
        return RestartAsync(port, lanShare);
    }

    public async Task RestartAsync(int port, bool lanShare)
    {
        await StopAsync();

        var ip = lanShare ? IPAddress.Any : IPAddress.Loopback;
        var listener = new TcpListener(ip, port);
        listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        listener.Start();

        var cts = new CancellationTokenSource();
        lock (_lock)
        {
            _listener = listener;
            _cts = cts;
            _port = port;
            _lanShare = lanShare;
            _running = true;
            _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, cts.Token));
            _speedSamplerLoop = Task.Run(() => SampleSpeedLoopAsync(cts.Token));
        }
    }

    public async Task StopAsync()
    {
        TcpListener? listener;
        CancellationTokenSource? cts;
        Task? acceptLoop;
        Task? speedLoop;

        lock (_lock)
        {
            listener = _listener;
            cts = _cts;
            acceptLoop = _acceptLoop;
            speedLoop = _speedSamplerLoop;
            _listener = null;
            _cts = null;
            _acceptLoop = null;
            _speedSamplerLoop = null;
            _running = false;
        }

        try { cts?.Cancel(); } catch { }
        try { listener?.Stop(); } catch { }
        if (acceptLoop is not null) { try { await acceptLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        if (speedLoop is not null) { try { await speedLoop.WaitAsync(TimeSpan.FromSeconds(2)); } catch { } }
        cts?.Dispose();
        Interlocked.Exchange(ref _speedUpBps, 0);
        Interlocked.Exchange(ref _speedDownBps, 0);
    }

    private async Task SampleSpeedLoopAsync(CancellationToken ct)
    {
        long prevUp = Interlocked.Read(ref _totalBytesUp);
        long prevDown = Interlocked.Read(ref _totalBytesDown);
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(1000, ct); } catch { break; }
            var curUp = Interlocked.Read(ref _totalBytesUp);
            var curDown = Interlocked.Read(ref _totalBytesDown);
            Interlocked.Exchange(ref _speedUpBps, Math.Max(0, curUp - prevUp));
            Interlocked.Exchange(ref _speedDownBps, Math.Max(0, curDown - prevDown));
            prevUp = curUp;
            prevDown = curDown;
        }
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch
            {
                break;
            }
            _ = Task.Run(() => HandleClientAsync(client, ct), ct);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        Interlocked.Increment(ref _activeConnections);
        try
        {
            using (client)
            {
                client.NoDelay = true;
                using var stream = client.GetStream();
                var firstBuf = new byte[1];
                var read = await stream.ReadAsync(firstBuf, ct);
                if (read == 0) return;

                if (firstBuf[0] == 0x05)
                {
                    await HandleSocks5Async(stream, ct);
                }
                else
                {
                    await HandleHttpAsync(stream, firstBuf[0], ct);
                }
            }
        }
        catch
        {
            // Normal client disconnect / timeout
        }
        finally
        {
            Interlocked.Decrement(ref _activeConnections);
        }
    }

    // ---- SOCKS5 ----
    private async Task HandleSocks5Async(NetworkStream clientStream, CancellationToken ct)
    {
        var hdr = new byte[1];
        if (!await ReadExactAsync(clientStream, hdr, ct)) return;
        int nMethods = hdr[0];
        var methods = new byte[nMethods];
        if (nMethods > 0 && !await ReadExactAsync(clientStream, methods, ct)) return;

        // No-auth (0x00)
        await clientStream.WriteAsync(new byte[] { 0x05, 0x00 }, ct);

        var reqHdr = new byte[4];
        if (!await ReadExactAsync(clientStream, reqHdr, ct)) return;
        if (reqHdr[0] != 0x05 || reqHdr[1] != 0x01) // only CONNECT
        {
            await clientStream.WriteAsync(new byte[] { 0x05, 0x07, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, ct);
            return;
        }

        string host;
        switch (reqHdr[3])
        {
            case 0x01: // IPv4
                var ipv4 = new byte[4];
                if (!await ReadExactAsync(clientStream, ipv4, ct)) return;
                host = new IPAddress(ipv4).ToString();
                break;
            case 0x03: // Domain
                var lenBuf = new byte[1];
                if (!await ReadExactAsync(clientStream, lenBuf, ct)) return;
                var domBuf = new byte[lenBuf[0]];
                if (!await ReadExactAsync(clientStream, domBuf, ct)) return;
                host = Encoding.ASCII.GetString(domBuf);
                break;
            case 0x04: // IPv6
                var ipv6 = new byte[16];
                if (!await ReadExactAsync(clientStream, ipv6, ct)) return;
                host = new IPAddress(ipv6).ToString();
                break;
            default:
                await clientStream.WriteAsync(new byte[] { 0x05, 0x08, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, ct);
                return;
        }

        var portBuf = new byte[2];
        if (!await ReadExactAsync(clientStream, portBuf, ct)) return;
        int port = (portBuf[0] << 8) | portBuf[1];

        using var target = await DialTargetAsync(host, port, ct);
        if (target is null)
        {
            await clientStream.WriteAsync(new byte[] { 0x05, 0x05, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, ct);
            return;
        }

        await clientStream.WriteAsync(new byte[] { 0x05, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0 }, ct);
        await RelayBidirectionalAsync(clientStream, target, ct);
    }

    // ---- HTTP / HTTPS CONNECT ----
    private async Task HandleHttpAsync(NetworkStream clientStream, byte firstByte, CancellationToken ct)
    {
        var (headerBytes, leftover) = await ReadHttpRequestHeadersAsync(clientStream, firstByte, ct);
        if (headerBytes.Length == 0) return;

        var headerText = Encoding.Latin1.GetString(headerBytes);
        var lines = headerText.Split("\r\n");
        if (lines.Length == 0) return;
        var reqParts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (reqParts.Length < 3) return;

        var method = reqParts[0].ToUpperInvariant();
        var targetUri = reqParts[1];
        var version = reqParts[2];

        if (method == "CONNECT")
        {
            if (!TryParseHostPort(targetUri, 443, out var host, out var port))
            {
                await WriteHttpErrorAsync(clientStream, 400, "Bad Request", ct);
                return;
            }

            using var upstreamConn = await DialTargetAsync(host, port, ct);
            if (upstreamConn is null)
            {
                if (IsKillSwitchTripped && _router.Decide(host) == RouteAction.Proxy)
                    await WriteHttpErrorAsync(clientStream, 503, "Kill Switch Active - Residential Exit Protected", ct);
                else
                    await WriteHttpErrorAsync(clientStream, 502, "Bad Gateway - Residential Proxy Unavailable", ct);
                return;
            }

            await clientStream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), ct);
            var upStream = upstreamConn;
            if (leftover.Length > 0)
            {
                await upStream.WriteAsync(leftover, ct);
                Interlocked.Add(ref _totalBytesUp, leftover.Length);
            }
            await RelayBidirectionalAsync(clientStream, upStream, ct);
            return;
        }

        // Plain HTTP proxy request (e.g., GET http://example.com/path HTTP/1.1)
        if (!Uri.TryCreate(targetUri, UriKind.Absolute, out var uri) || uri.Scheme != "http")
        {
            await WriteHttpErrorAsync(clientStream, 400, "Use this port as an HTTP/SOCKS5 proxy", ct);
            return;
        }

        var action = _router.Decide(uri.Host);
        var upstream = _upstream;
        if (action == RouteAction.Proxy)
        {
            if (IsKillSwitchTripped)
            {
                await WriteHttpErrorAsync(clientStream, 503, "Kill Switch Active - Residential Exit Protected", ct);
                return;
            }
            if (upstream is null)
            {
                await WriteHttpErrorAsync(clientStream, 502, "Bad Gateway - Residential Proxy Unavailable", ct);
                return;
            }

            // Forward plain HTTP request directly to upstream HTTPS proxy with preemptive Proxy-Authorization
            using var dialCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dialCts.CancelAfter(TimeSpan.FromSeconds(15));
            using var upStream = await HttpsUpstream.ConnectAsync(upstream, dialCts.Token, TestRoot);

            var sb = new StringBuilder();
            sb.Append($"{method} {targetUri} {version}\r\n");
            sb.Append($"Proxy-Authorization: {ProxyTunnelProbe.BuildBasicProxyAuthHeader(upstream.AuthToken)}\r\n");
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("Proxy-Authorization:", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(line).Append("\r\n");
            }
            sb.Append("\r\n");
            var reqBytes = Encoding.Latin1.GetBytes(sb.ToString());
            await upStream.WriteAsync(reqBytes, ct);
            Interlocked.Add(ref _totalBytesUp, reqBytes.Length);
            if (leftover.Length > 0)
            {
                await upStream.WriteAsync(leftover, ct);
                Interlocked.Add(ref _totalBytesUp, leftover.Length);
            }
            await RelayBidirectionalAsync(clientStream, upStream, ct);
        }
        else
        {
            // Direct plain HTTP connection
            using var tcp = new TcpClient { NoDelay = true };
            using var dialCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            dialCts.CancelAfter(TimeSpan.FromSeconds(15));
            await tcp.ConnectAsync(uri.Host, uri.Port, dialCts.Token);
            var upStream = tcp.GetStream();

            var sb = new StringBuilder();
            sb.Append($"{method} {uri.PathAndQuery} {version}\r\n");
            for (var i = 1; i < lines.Length; i++)
            {
                var line = lines[i];
                if (string.IsNullOrEmpty(line)) continue;
                if (line.StartsWith("Proxy-", StringComparison.OrdinalIgnoreCase)) continue;
                sb.Append(line).Append("\r\n");
            }
            sb.Append("\r\n");
            var reqBytes = Encoding.Latin1.GetBytes(sb.ToString());
            await upStream.WriteAsync(reqBytes, ct);
            Interlocked.Add(ref _totalBytesUp, reqBytes.Length);
            if (leftover.Length > 0)
            {
                await upStream.WriteAsync(leftover, ct);
                Interlocked.Add(ref _totalBytesUp, leftover.Length);
            }
            await RelayBidirectionalAsync(clientStream, upStream, ct);
        }
    }

    private async Task<Stream?> DialTargetAsync(string targetHost, int targetPort, CancellationToken ct)
    {
        var action = _router.Decide(targetHost);
        var upstream = _upstream;

        using var dialCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        dialCts.CancelAfter(TimeSpan.FromSeconds(20));

        if (action == RouteAction.Direct)
        {
            var direct = new TcpClient { NoDelay = true };
            try
            {
                await direct.ConnectAsync(targetHost, targetPort, dialCts.Token);
                return direct.GetStream();
            }
            catch
            {
                direct.Dispose();
                return null;
            }
        }

        if (IsKillSwitchTripped || upstream is null) return null;

        Stream? s = null;
        try
        {
            s = await HttpsUpstream.ConnectAsync(upstream, dialCts.Token, TestRoot);
            var formattedHost = targetHost.Contains(':') && !targetHost.StartsWith('[') ? $"[{targetHost}]" : targetHost;
            var connectReq =
                $"CONNECT {formattedHost}:{targetPort} HTTP/1.1\r\n" +
                $"Host: {formattedHost}:{targetPort}\r\n" +
                $"Proxy-Authorization: {ProxyTunnelProbe.BuildBasicProxyAuthHeader(upstream.AuthToken)}\r\n" +
                "Proxy-Connection: keep-alive\r\n\r\n";

            await s.WriteAsync(Encoding.ASCII.GetBytes(connectReq), dialCts.Token);
            await s.FlushAsync(dialCts.Token);

            // Read upstream CONNECT status header
            using var ms = new MemoryStream();
            var one = new byte[1];
            while (ms.Length < 8192)
            {
                var n = await s.ReadAsync(one, dialCts.Token);
                if (n == 0) { s?.Dispose(); return null; }
                ms.WriteByte(one[0]);
                var buf = ms.GetBuffer();
                var len = (int)ms.Length;
                if (len >= 4 && buf[len - 4] == '\r' && buf[len - 3] == '\n' && buf[len - 2] == '\r' && buf[len - 1] == '\n')
                    break;
            }

            var statusLine = Encoding.Latin1.GetString(ms.ToArray()).Split("\r\n", 2)[0];
            if (!statusLine.Contains(" 200 ", StringComparison.Ordinal))
            {
                s?.Dispose();
                return null;
            }
            return s;
        }
        catch
        {
            s?.Dispose();
            return null;
        }
    }

    private async Task RelayBidirectionalAsync(NetworkStream clientStream, Stream upstreamStream, CancellationToken ct)
    {
        using var relayCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        async Task CopyOneWay(Stream src, Stream dst, bool isUpload)
        {
            var buf = ArrayPool<byte>.Shared.Rent(32768);
            try
            {
                while (!relayCts.IsCancellationRequested)
                {
                    var n = await src.ReadAsync(buf.AsMemory(0, buf.Length), relayCts.Token);
                    if (n <= 0) break;
                    await dst.WriteAsync(buf.AsMemory(0, n), relayCts.Token);
                    if (isUpload) Interlocked.Add(ref _totalBytesUp, n);
                    else Interlocked.Add(ref _totalBytesDown, n);
                }
            }
            catch { }
            finally
            {
                ArrayPool<byte>.Shared.Return(buf);
                try
                {
                    if (dst is NetworkStream socket) socket.Socket.Shutdown(SocketShutdown.Send);
                    else if (dst is System.Net.Security.SslStream tls) await tls.ShutdownAsync();
                }
                catch { relayCts.Cancel(); }
            }
        }

        var t1 = CopyOneWay(clientStream, upstreamStream, isUpload: true);
        var t2 = CopyOneWay(upstreamStream, clientStream, isUpload: false);
        await Task.WhenAll(t1, t2);
    }

    private static async Task<(byte[] Headers, byte[] Leftover)> ReadHttpRequestHeadersAsync(
        NetworkStream stream, byte firstByte, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        ms.WriteByte(firstByte);
        var buf = new byte[4096];
        while (ms.Length < 65536)
        {
            var arr = ms.GetBuffer();
            var len = (int)ms.Length;
            for (var i = 0; i <= len - 4; i++)
            {
                if (arr[i] == '\r' && arr[i + 1] == '\n' && arr[i + 2] == '\r' && arr[i + 3] == '\n')
                {
                    var headers = new byte[i];
                    Buffer.BlockCopy(arr, 0, headers, 0, i);
                    var leftoverLen = len - (i + 4);
                    var leftover = new byte[leftoverLen];
                    if (leftoverLen > 0) Buffer.BlockCopy(arr, i + 4, leftover, 0, leftoverLen);
                    return (headers, leftover);
                }
            }
            var n = await stream.ReadAsync(buf, ct);
            if (n <= 0) break;
            ms.Write(buf, 0, n);
        }
        return ([], []);
    }

    private static async Task<bool> ReadExactAsync(Stream s, byte[] buf, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buf.Length)
        {
            var n = await s.ReadAsync(buf.AsMemory(offset, buf.Length - offset), ct);
            if (n <= 0) return false;
            offset += n;
        }
        return true;
    }

    private static bool TryParseHostPort(string authority, int defaultPort, out string host, out int port)
    {
        host = "";
        port = defaultPort;
        if (string.IsNullOrWhiteSpace(authority)) return false;

        var s = authority.Trim();
        if (s.StartsWith('['))
        {
            var end = s.IndexOf(']');
            if (end < 0) return false;
            host = s[1..end];
            if (end + 1 < s.Length && s[end + 1] == ':')
                return int.TryParse(s[(end + 2)..], out port) && port > 0 && port <= 65535;
            return true;
        }

        var colon = s.LastIndexOf(':');
        if (colon > 0)
        {
            host = s[..colon];
            return int.TryParse(s[(colon + 1)..], out port) && port > 0 && port <= 65535;
        }
        host = s;
        return !string.IsNullOrEmpty(host);
    }

    private static Task WriteHttpErrorAsync(NetworkStream s, int code, string reason, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes($"{code} {reason}\n");
        var resp = Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        return Task.WhenAll(s.WriteAsync(resp, ct).AsTask(), s.WriteAsync(body, ct).AsTask());
    }

    public ValueTask DisposeAsync() => new(StopAsync());
}
