using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;
using URHomeProxy.Core;
using URHomeProxy.Data;
using URHomeProxy.Models;
using URHomeProxy.Platform;
using URHomeProxy.Proxy;

var passed = 0;
var failed = 0;

async Task RunTest(string name, Func<Task> body)
{
    try
    {
        await body();
        Console.WriteLine($"[PASS] {name}");
        passed++;
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[FAIL] {name}: {ex.Message}");
        failed++;
    }
}

void Assert(bool cond, string msg)
{
    if (!cond) throw new Exception(msg);
}

// 1. Country & ISP Catalog Tests
await RunTest("CountryCatalog pinning and sorting", () =>
{
    var list = CountryCatalog.SortCountries([
        new CountryOption("id-fr", "FR", "France", CountryCatalog.GetChineseName("FR"), 500, false),
        new CountryOption("id-jp", "JP", "Japan", CountryCatalog.GetChineseName("JP"), 300, true),
        new CountryOption("id-us", "US", "United States", CountryCatalog.GetChineseName("US"), 1200, true),
    ]);
    Assert(list[0].CountryCode == "US" && list[0].ChineseName == "美国", "US should be first pinned");
    Assert(list[1].CountryCode == "JP" && list[1].ChineseName == "日本", "JP should be second pinned");
    Assert(list[2].CountryCode == "FR" && list[2].ChineseName == "法国", "FR should follow pinned countries");
    return Task.CompletedTask;
});

await RunTest("IspCatalog datacenter keywords and ISP matching", () =>
{
    Assert(IspCatalog.FindDatacenterKeyword("Amazon Technologies Inc.", "AWS", "AS16509") == "amazon", "Should detect AWS");
    Assert(IspCatalog.FindDatacenterKeyword("AT&T Services, Inc.", "AT&T Internet", "AS7018") is null, "Should not flag AT&T");
    Assert(IspCatalog.MatchesSelectedIsps("Comcast Cable Communications", "Xfinity", "AS7922", ["Comcast Xfinity"], "US"), "Should match Comcast preset");
    Assert(!IspCatalog.MatchesSelectedIsps("Cox Communications", "Cox", "AS22773", ["AT&T"], "US"), "Should reject non-matching ISP");
    Assert(IspCatalog.IsAllowedHomeBusinessIsp("Charter Communications"), "Should allow Charter in business allowlist");
    return Task.CompletedTask;
});

// 2. ProxyTunnelProbe Auth & Chunked Decoding
await RunTest("ProxyTunnelProbe preemptive Basic auth and chunked decode", () =>
{
    var hdr = ProxyTunnelProbe.BuildBasicProxyAuthHeader("tok123");
    var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(hdr["Basic ".Length..]));
    Assert(decoded == "tok123:x", $"Unexpected auth value: {decoded}");

    var chunked = Encoding.ASCII.GetBytes("5\r\nHello\r\n7\r\n, World\r\n0\r\n\r\n");
    var plain = Encoding.UTF8.GetString(ProxyTunnelProbe.DecodeChunked(chunked));
    Assert(plain == "Hello, World", $"Chunk decode mismatch: {plain}");
    return Task.CompletedTask;
});

// 3. ProviderCache Bad-Batch & Sorting
await RunTest("ProviderCache filters bad batches, reputation, and sorts correctly", () =>
{
    var cache = new ProviderCache();
    var providers = new List<ProviderCandidate>
    {
        new("badrep01-aaa", 1, 9000, ["spamhaus"], "California", "LA", "US"),
        new("crowd01-001", 1, 9000, [], "Texas", "Dallas", "US"),
        new("crowd01-002", 1, 9000, [], "Texas", "Dallas", "US"),
        new("crowd01-003", 1, 9000, [], "Texas", "Dallas", "US"),
        new("crowd01-004", 1, 9000, [], "Texas", "Dallas", "US"),
        new("crowd01-005", 1, 9000, [], "Texas", "Dallas", "US"),
        new("crowd01-006", 1, 9000, [], "Texas", "Dallas", "US"),
        new("good001-aaa", 2, 5000, [], "California", "San Jose", "US"),
        new("good002-bbb", 1, 8000, [], "California", "San Jose", "US"),
        new("cached1-ccc", 1, 9999, [], "California", "LA", "US"),
    };
    cache.Record("cached1-ccc", "US", "datacenter", "aws");
    cache.MarkBadBatch("crowd01-001");
    cache.MarkBadBatch("crowd01-002");

    var filtered = cache.FilterAndSort(providers, "US", null, "AT&T", skipCached: true);
    Assert(filtered.Count == 2, $"Expected 2 providers after filtering, got {filtered.Count}");
    Assert(filtered[0].ClientId == "good002-bbb", "Lower tier & higher bandwidth should sort first");
    Assert(filtered[1].ClientId == "good001-aaa", "Second candidate mismatch");
    return Task.CompletedTask;
});

// 4. ResidentialAnalyzer Multi-Stage Pipeline (using Mock HTTP + Mock ProxyProbe)
await RunTest("ResidentialAnalyzer passes clean native residential IP and degrades gracefully on proxycheck 429", async () =>
{
    var fakeProxy = new ProxyEndpoint("c1", "proxy.ur.test", 7001, 7443, "secret-tok", "https://sni.test:443", null);
    var fakeProbe = new FakeProxyProbe(host =>
    {
        if (host == "my.ippure.com")
            return new ProxyProbeResponse(200, """{"ip":"73.162.10.55","isResidential":true,"isBroadcast":false,"fraudScore":8,"countryCode":"US","asOrganization":"Comcast Cable","asn":7922,"city":"San Jose","region":"California"}""", 180);
        return new ProxyProbeResponse(200, "73.162.10.55\n", 120);
    });

    var fakeDirect = new HttpClient(new FakeHttpHandler(url =>
    {
        if (url.Contains("ip-api.com"))
            return (HttpStatusCode.OK, """{"status":"success","countryCode":"US","regionName":"California","city":"San Jose","isp":"Comcast Cable","org":"Comcast","as":"AS7922 Comcast","hosting":false,"proxy":false,"mobile":false}""");
        if (url.Contains("proxycheck.io"))
            return (HttpStatusCode.TooManyRequests, """{"status":"denied"}""");
        if (url.Contains("scamalytics.com"))
            return (HttpStatusCode.OK, """<html><body>Fraud Score: 10 <table><tr><th>Spamhaus</th><td><div class="risk no">No</div></td></tr></table></body></html>""");
        if (url.Contains("rdap.arin.net"))
            return (HttpStatusCode.OK, """{"port43":"whois.arin.net","name":"COMCAST-7922","country":"US"}""");
        return (HttpStatusCode.NotFound, "");
    }));

    var analyzer = new ResidentialAnalyzer(fakeProbe, fakeDirect);
    var req = new HuntRequest { CountryCode = "US", RequireResidential = true, RequireNative = true, FraudMax = 25 };
    var eval = await analyzer.AnalyzeAsync(fakeProxy, req);

    Assert(eval.Passed, $"Expected residential IP to pass, failed: {eval.Reason}");
    Assert(eval.ExitIp == "73.162.10.55", "Locked IP mismatch");
    Assert(eval.IsResidential && eval.IsNative == true, "Should be native residential");
    Assert(eval.PurityScore == 90, $"Expected purity score 90 (100 - max(8,10)), got {eval.PurityScore}");
    Assert(eval.Stages["proxycheck"].Status == "degraded", "proxycheck 429 should degrade gracefully");
});

await RunTest("ResidentialAnalyzer rejects multi-exit drift and datacenter hosting", async () =>
{
    var fakeProxy = new ProxyEndpoint("c2", "proxy.ur.test", 7001, null, "tok", null, null);
    var call = 0;
    var driftProbe = new FakeProxyProbe(_ =>
    {
        var ip = Interlocked.Increment(ref call) % 2 == 0 ? "1.1.1.1" : "2.2.2.2";
        return new ProxyProbeResponse(200, ip, 100);
    });
    var analyzer = new ResidentialAnalyzer(driftProbe, new HttpClient(new FakeHttpHandler(_ => (HttpStatusCode.OK, "{}"))));
    var eval = await analyzer.AnalyzeAsync(fakeProxy, new HuntRequest { CountryCode = "US" });
    Assert(!eval.Passed && eval.Verdict == "unstable", $"Expected unstable drift rejection, got {eval.Verdict}");

    var dcProbe = new FakeProxyProbe(_ => new ProxyProbeResponse(200, "34.120.1.5", 90));
    var dcDirect = new HttpClient(new FakeHttpHandler(_ =>
        (HttpStatusCode.OK, """{"status":"success","countryCode":"US","isp":"Google Cloud","org":"Google LLC","as":"AS15169","hosting":true,"proxy":false,"mobile":false}""")));
    var dcAnalyzer = new ResidentialAnalyzer(dcProbe, dcDirect);
    var evalDc = await dcAnalyzer.AnalyzeAsync(fakeProxy, new HuntRequest { CountryCode = "US", RequireResidential = true });
    Assert(!evalDc.Passed && evalDc.Verdict == "datacenter", $"Expected datacenter rejection, got {evalDc.Verdict}");
});

// 5. HuntEngine Full Simulation (slot cleanup -> datacenter reject -> residential lock -> callback)
await RunTest("HuntEngine replaces old slot, skips datacenter, locks residential IP and invokes OnLockedAsync", async () =>
{
    var fakeUr = new FakeURClient();
    var fakeAnalyzer = new FakeAnalyzer();
    var cache = new ProviderCache();
    var engine = new HuntEngine(fakeUr, fakeAnalyzer, cache);

    LockedResidentialResult? callbackResult = null;
    engine.OnLockedAsync = (res, _) => { callbackResult = res; return Task.CompletedTask; };

    await engine.StartHuntAsync("fake-token", false, new HuntRequest
    {
        CountryLocationId = "loc-us",
        CountryCode = "US",
        CountryName = "美国",
        Mode = "fixed",
        MaxAttempts = 5,
        WarmupSeconds = 0,
        ConfirmWaitSec = 0,
        ReplaceExistingProxy = true,
        AutoConnectProxy = true
    });

    // Wait for hunt to finish
    var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while (engine.IsRunning && DateTimeOffset.UtcNow < deadline)
        await Task.Delay(50);

    Assert(!engine.IsRunning, "Hunt should have finished");
    Assert(fakeUr.RemovedClientIds.Contains("old-slot-1"), "Should have deleted pre-existing free-tier proxy");
    Assert(fakeUr.RemovedClientIds.Contains("created-1"), "Should have deleted rejected datacenter proxy");
    Assert(engine.LockedResult is not null && engine.LockedResult.Ip == "73.162.10.55", "Should lock second candidate residential IP");
    Assert(callbackResult is not null && callbackResult.Proxy.ClientId == "created-2", "OnLockedAsync should fire with locked proxy");
});

// 6. SplitRouter Tests
await RunTest("SplitRouter smart vs global routing and LAN/URnetwork protection", () =>
{
    var router = new SplitRouter();
    router.Configure("smart", ["mycompany.internal"]);
    Assert(router.Decide("127.0.0.1") == RouteAction.Direct, "Loopback direct");
    Assert(router.Decide("192.168.1.50") == RouteAction.Direct, "LAN direct");
    Assert(router.Decide("api.bringyour.com") == RouteAction.Direct, "URnetwork API must stay direct");
    Assert(router.Decide("www.baidu.com") == RouteAction.Direct, "CN domain direct in smart mode");
    Assert(router.Decide("sub.mycompany.internal") == RouteAction.Direct, "Custom bypass domain direct");
    Assert(router.Decide("my.ippure.com") == RouteAction.Proxy, "Overseas target must go via residential proxy");

    router.Configure("global", []);
    Assert(router.Decide("www.baidu.com") == RouteAction.Proxy, "CN domain should use proxy in global mode");
    Assert(router.Decide("10.0.0.5") == RouteAction.Direct, "Private IP stays direct in global mode");
    return Task.CompletedTask;
});

// 7. LocalProxyServer Live Loopback Test (HTTP CONNECT + SOCKS5 with Upstream Auth Verification!)
await RunTest("LocalProxyServer injects upstream Proxy-Authorization for both HTTP CONNECT and SOCKS5", async () =>
{
    // Start a mock target echo server
    var echoListener = new TcpListener(IPAddress.Loopback, 0);
    echoListener.Start();
    var echoPort = ((IPEndPoint)echoListener.LocalEndpoint).Port;
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

    _ = Task.Run(async () =>
    {
        while (!cts.IsCancellationRequested)
        {
            var c = await echoListener.AcceptTcpClientAsync(cts.Token);
            _ = Task.Run(async () =>
            {
                using (c)
                {
                    var s = c.GetStream();
                    var b = new byte[1024];
                    var n = await s.ReadAsync(b, cts.Token);
                    if (n > 0) await s.WriteAsync(Encoding.UTF8.GetBytes("ECHO:" + Encoding.UTF8.GetString(b, 0, n)), cts.Token);
                }
            }, cts.Token);
        }
    });

    // Start a mock URnetwork authenticated HTTP CONNECT upstream proxy
    var upListener = new TcpListener(IPAddress.Loopback, 0);
    upListener.Start();
    var upPort = ((IPEndPoint)upListener.LocalEndpoint).Port;
    var expectedAuth = ProxyTunnelProbe.BuildBasicProxyAuthHeader("ur-live-token");
    var authVerifiedCount = 0;

    _ = Task.Run(async () =>
    {
        while (!cts.IsCancellationRequested)
        {
            var c = await upListener.AcceptTcpClientAsync(cts.Token);
            _ = Task.Run(async () =>
            {
                using (c)
                {
                    var s = c.GetStream();
                    var buf = new byte[4096];
                    var n = await s.ReadAsync(buf, cts.Token);
                    var req = Encoding.ASCII.GetString(buf, 0, n);
                    if (!req.Contains($"Proxy-Authorization: {expectedAuth}", StringComparison.Ordinal))
                    {
                        await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Auth Required\r\n\r\n"), cts.Token);
                        return;
                    }
                    Interlocked.Increment(ref authVerifiedCount);
                    using var dst = new TcpClient();
                    await dst.ConnectAsync(IPAddress.Loopback, echoPort, cts.Token);
                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), cts.Token);
                    var ds = dst.GetStream();
                    await Task.WhenAny(s.CopyToAsync(ds, cts.Token), ds.CopyToAsync(s, cts.Token));
                }
            }, cts.Token);
        }
    });

    var router = new SplitRouter();
    router.Configure("global");
    await using var localProxy = new LocalProxyServer(router);
    // Point upstream at mock URnetwork proxy, and test using a non-private domain target ("echo.residential.test")
    // Wait: SplitRouter keeps loopback direct, so connecting to target "echo.residential.test:443" forces Proxy route!
    localProxy.SetUpstream(new ProxyEndpoint("c-live", "127.0.0.1", upPort, null, "ur-live-token", null, null), "73.1.2.3", "美国");
    var localPort = GetFreeTcpPort();
    await localProxy.StartAsync(localPort, lanShare: false);

    // Test A: HTTP CONNECT through LocalProxyServer
    using (var cli = new TcpClient())
    {
        await cli.ConnectAsync(IPAddress.Loopback, localPort, cts.Token);
        var s = cli.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes("CONNECT echo.residential.test:443 HTTP/1.1\r\nHost: echo.residential.test:443\r\n\r\n"), cts.Token);
        var hdr = new byte[256];
        var hn = await s.ReadAsync(hdr, cts.Token);
        var hs = Encoding.ASCII.GetString(hdr, 0, hn);
        Assert(hs.Contains("200 Connection Established"), $"HTTP CONNECT failed: {hs}");
        await s.WriteAsync(Encoding.UTF8.GetBytes("PING-HTTP"), cts.Token);
        var resp = new byte[256];
        var rn = await s.ReadAsync(resp, cts.Token);
        Assert(Encoding.UTF8.GetString(resp, 0, rn) == "ECHO:PING-HTTP", "HTTP CONNECT echo mismatch");
    }

    // Test B: SOCKS5 through LocalProxyServer
    using (var cli = new TcpClient())
    {
        await cli.ConnectAsync(IPAddress.Loopback, localPort, cts.Token);
        var s = cli.GetStream();
        await s.WriteAsync(new byte[] { 0x05, 0x01, 0x00 }, cts.Token);
        var greet = new byte[2];
        await s.ReadExactlyAsync(greet, cts.Token);
        Assert(greet[0] == 0x05 && greet[1] == 0x00, "SOCKS5 greeting failed");

        var dom = Encoding.ASCII.GetBytes("echo.residential.test");
        var req = new List<byte> { 0x05, 0x01, 0x00, 0x03, (byte)dom.Length };
        req.AddRange(dom);
        req.Add(0x01); req.Add(0xBB); // port 443
        await s.WriteAsync(req.ToArray(), cts.Token);

        var rep = new byte[10];
        await s.ReadExactlyAsync(rep, cts.Token);
        Assert(rep[0] == 0x05 && rep[1] == 0x00, "SOCKS5 CONNECT failed");

        await s.WriteAsync(Encoding.UTF8.GetBytes("PING-SOCKS5"), cts.Token);
        var resp = new byte[256];
        var rn = await s.ReadAsync(resp, cts.Token);
        Assert(Encoding.UTF8.GetString(resp, 0, rn) == "ECHO:PING-SOCKS5", "SOCKS5 echo mismatch");
    }

    Assert(authVerifiedCount == 2, $"Expected upstream to verify preemptive Basic auth twice, got {authVerifiedCount}");
    var st = localProxy.GetStatus(false);
    Assert(st.TotalBytesUp > 0 && st.TotalBytesDown > 0, "Traffic counters should record bytes");

    echoListener.Stop();
    upListener.Stop();
});

// 8. ProxyExporters Format Verification
await RunTest("ProxyExporters generates valid Shadowrocket, Clash, Surge, Loon, QX, Sing-box, PAC, and .mobileconfig", () =>
{
    var sample = new LockedResidentialResult(
        "res1", DateTimeOffset.UtcNow, "73.162.10.55", "US", "美国", "California", "San Jose",
        "Comcast Cable", "Comcast", "AS7922", 160, 92, true, true, "5/5",
        new ExitDiagnostics(false, false, false, true, false, 8, "Residential", "no", 5, 8, [], false, "whois.arin.net", "COMCAST"),
        new(),
        new ProxyEndpoint("c1", "proxy1.bringyour.com", 7001, 7443, "tok_abc123", "https://tok_abc123.proxy1.bringyour.com:443", null));

    var exports = ProxyExporters.BuildAllExports(sample, "192.168.1.10", 18790);
    Assert(exports["shadowrocket_deeplink"].StartsWith("shadowrocket://add/http://"), "Shadowrocket deep link format invalid");
    Assert(exports["clash_yaml"].Contains("tls: false") && exports["clash_yaml"].Contains("port: 7001"), "Clash YAML must include tls: false");
    Assert(exports["surge_line"].Contains("= http, proxy1.bringyour.com, 7001"), "Surge format invalid");
    Assert(exports["loon_line"].Contains("proxy1.bringyour.com, 7001, tok_abc123, x"), "Loon format invalid");
    Assert(exports["qx_line"].StartsWith("http=proxy1.bringyour.com:7001"), "QX format invalid");
    Assert(exports["singbox_json"].Contains("\"server_port\": 7001"), "Sing-box format invalid");

    var pac = ProxyExporters.BuildPacScript("192.168.1.10", 18790, true);
    Assert(pac.Contains("PROXY 192.168.1.10:18790"), "PAC should reference LAN proxy");

    var mobileConfig = ProxyExporters.BuildAppleMobileConfig("http://192.168.1.10:18789/sub/tok/proxy.pac", sample);
    var xml = XDocument.Parse(mobileConfig);
    Assert(xml.Root?.Name == "plist", ".mobileconfig must be valid Apple plist XML");
    return Task.CompletedTask;
});

// 9. Windows DPAPI Round-Trip Test
await RunTest("DpapiSecretStore round-trip encrypts and decrypts credentials", () =>
{
    var tmpPath = Path.Combine(Path.GetTempPath(), $"urhomeproxy-test-{Guid.NewGuid():N}.dpapi");
    try
    {
        var store = new DpapiSecretStore(tmpPath);
        store.Save(new SavedCredentials { AuthMode = "api_key", Token = "super-secret-api-key", EmailMasked = "ab***@test.com", PlanPro = false });
        var rawBytes = File.ReadAllBytes(tmpPath);
        Assert(!Encoding.UTF8.GetString(rawBytes).Contains("super-secret-api-key"), "Credential must not be plaintext on disk");

        var loaded = store.Load();
        Assert(loaded is not null && loaded.Token == "super-secret-api-key", "Decrypted credential mismatch");
        store.Clear();
        Assert(!File.Exists(tmpPath), "Clear should remove file");
    }
    finally
    {
        try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
    }
    return Task.CompletedTask;
});

Console.WriteLine($"\nSummary: {passed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

static int GetFreeTcpPort()
{
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    var p = ((IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return p;
}

sealed class FakeProxyProbe(Func<string, ProxyProbeResponse> responder) : IProxyProbe
{
    public Task<ProxyProbeResponse> HttpsGetViaProxyAsync(ProxyEndpoint proxy, string targetHost, string path, TimeSpan timeout, Dictionary<string, string>? extraHeaders = null, CancellationToken ct = default) =>
        Task.FromResult(responder(targetHost));
}

sealed class FakeHttpHandler(Func<string, (HttpStatusCode Code, string Body)> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (code, body) = responder(request.RequestUri?.ToString() ?? "");
        return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}

sealed class FakeURClient : IURNetworkClient
{
    public List<string> RemovedClientIds { get; } = [];
    private int _createCount;
    private readonly List<ProxyEndpoint> _active = [new("old-slot-1", "old.proxy", 7000, null, "oldtok", null, null)];

    public Task<List<CountryOption>> GetLocationsAsync(CancellationToken ct = default) =>
        Task.FromResult(new List<CountryOption> { new("loc-us", "US", "United States", "美国", 100, true) });
    public Task<(string ByJwt, string? SessionId)> RedeemAuthCodeAsync(string authCode, CancellationToken ct = default) =>
        Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<string> CreateApiKeyAsync(string byJwt, string name = "URHomeProxy", CancellationToken ct = default) =>
        Task.FromResult("apikey");
    public Task<string> CreateGuestJwtAsync(CancellationToken ct = default) => Task.FromResult("guest-jwt");
    public Task<bool> RevokeSessionAsync(string token, string? sessionId = null, CancellationToken ct = default) => Task.FromResult(true);
    public Task<(string? Email, string? NetworkName)> GetUserAsync(string token, CancellationToken ct = default) => Task.FromResult<(string?, string?)>(("u@t.com", "net"));
    public Task<(List<ProxyEndpoint> Proxies, bool PlanPro)> ListProxiesAsync(string token, CancellationToken ct = default) =>
        Task.FromResult((_active.ToList(), false));
    public Task<List<ProviderCandidate>> FindProvidersAsync(string token, string locationId, IReadOnlyCollection<string>? excludeClientIds = null, int count = 200, CancellationToken ct = default)
    {
        if (excludeClientIds is { Count: > 0 }) return Task.FromResult(new List<ProviderCandidate>());
        return Task.FromResult(new List<ProviderCandidate>
        {
            new("prov-dc-1", 1, 9000, [], "California", "LA", "US"),
            new("prov-home-2", 1, 5000, [], "California", "SJ", "US"),
        });
    }
    public Task<ProxyEndpoint> CreateProxyAsync(string token, string? locationId, string? providerClientId, string description, CancellationToken ct = default)
    {
        var n = Interlocked.Increment(ref _createCount);
        var ep = new ProxyEndpoint($"created-{n}", "proxy.test", 7000 + n, 7443, $"tok-{n}", $"https://tok-{n}.proxy.test:443", null, description, providerClientId);
        _active.Add(ep);
        return Task.FromResult(ep);
    }
    public Task RemoveClientAsync(string token, string clientId, CancellationToken ct = default)
    {
        RemovedClientIds.Add(clientId);
        _active.RemoveAll(p => p.ClientId == clientId);
        return Task.CompletedTask;
    }
}

sealed class FakeAnalyzer : IResidentialAnalyzer
{
    public Task<DetectorEvaluationResult> AnalyzeAsync(ProxyEndpoint proxy, HuntRequest criteria, bool runAllDiagnostics = false, Func<StageOutcome, Task>? onStage = null, CancellationToken ct = default)
    {
        if (proxy.ProviderClientId == "prov-dc-1")
        {
            return Task.FromResult(new DetectorEvaluationResult(false, "datacenter", "AWS 机房", "34.1.2.3", "US", null, null, "Amazon", "AWS", "AS16509", 90, 0, false, false, "5/5",
                new ExitDiagnostics(true, false, false, false, true, 90, "Hosting", "no", 80, 80, [], true, null, null), new()));
        }
        return Task.FromResult(new DetectorEvaluationResult(true, "qualified", "通过", "73.162.10.55", "US", "California", "San Jose", "Comcast", "Comcast", "AS7922", 145, 92, true, true, "5/5",
            new ExitDiagnostics(false, false, false, true, false, 8, "Residential", "no", 5, 8, [], false, "whois.arin.net", "COMCAST"), new()));
    }
    public Task<(string? Ip, double LatencyMs)> QuickExitProbeAsync(ProxyEndpoint proxy, CancellationToken ct = default) =>
        Task.FromResult<(string?, double)>(("73.162.10.55", 130));
}
