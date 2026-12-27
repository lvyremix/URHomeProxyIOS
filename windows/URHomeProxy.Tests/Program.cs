using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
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

    // Ephemeral loopback trust only. No changes to the Windows certificate store.
    using var key = RSA.Create(2048);
    var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    var san = new SubjectAlternativeNameBuilder();
    san.AddIpAddress(IPAddress.Loopback);
    request.CertificateExtensions.Add(san.Build());
    request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
    using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
    using var cert = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), (string?)null);
    // Start a mock URnetwork authenticated HTTPS CONNECT upstream proxy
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
                    using var s = new SslStream(c.GetStream());
                    await s.AuthenticateAsServerAsync(cert);
                    var buf = new byte[4096];
                    var n = await s.ReadAsync(buf, cts.Token);
                    var req = Encoding.ASCII.GetString(buf, 0, n);
                    if (!req.Contains($"Proxy-Authorization: {expectedAuth}", StringComparison.Ordinal))
                    {
                        await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 407 Proxy Auth Required\r\n\r\n"), cts.Token);
                        return;
                    }
                    Interlocked.Increment(ref authVerifiedCount);
                    if (req.StartsWith("GET http://echo.residential.test/ "))
                    {
                        await s.WriteAsync("HTTP/1.1 204 No Content\r\n\r\n"u8.ToArray(), cts.Token);
                        return;
                    }
                    using var dst = new TcpClient();
                    await dst.ConnectAsync(IPAddress.Loopback, echoPort, cts.Token);
                    await s.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 Connection Established\r\n\r\n"), cts.Token);
                    var ds = dst.GetStream();
                    await Task.WhenAny(s.CopyToAsync(ds, cts.Token), ds.CopyToAsync(s, cts.Token));
                }
            }, cts.Token);
        }
    });

    var endpoint = new ProxyEndpoint("c-live", "127.0.0.1", 1, upPort, "ur-live-token", null, null);
    try
    {
        using var untrusted = await HttpsUpstream.ConnectAsync(endpoint, cts.Token);
        throw new Exception("Untrusted upstream certificate accepted");
    }
    catch (System.Security.Authentication.AuthenticationException) { }
    var router = new SplitRouter();
    router.Configure("global");
    await using var localProxy = new LocalProxyServer(router) { TestRoot = cert };
    // Point upstream at mock URnetwork proxy, and test using a non-private domain target ("echo.residential.test")
    // Wait: SplitRouter keeps loopback direct, so connecting to target "echo.residential.test:443" forces Proxy route!
    localProxy.SetUpstream(endpoint, "73.1.2.3", "美国");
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

    using (var cli = new TcpClient())
    {
        await cli.ConnectAsync(IPAddress.Loopback, localPort, cts.Token);
        var stream = cli.GetStream();
        await stream.WriteAsync("GET http://echo.residential.test/ HTTP/1.1\r\nHost: echo.residential.test\r\n\r\n"u8.ToArray(), cts.Token);
        var response = new byte[12];
        await stream.ReadExactlyAsync(response, cts.Token);
        Assert(Encoding.ASCII.GetString(response) == "HTTP/1.1 204", "HTTP over TLS failed");
    }
    Assert(authVerifiedCount == 3, $"Expected three authenticated TLS requests, got {authVerifiedCount}");
    var st = localProxy.GetStatus(false);
    Assert(st.TotalBytesUp > 0 && st.TotalBytesDown > 0, "Traffic counters should record bytes");

    echoListener.Stop();
    upListener.Stop();
});

// 8. ProxyExporters Format Verification
await RunTest("ProxyExporters generates valid Shadowrocket URL-Safe URI, Clash, Surge, Loon, QX, Sing-box, PAC, and .mobileconfig", () =>
{
    // Use a token specifically crafted to produce '+', '/', and '=' in standard Base64
    var sample = new LockedResidentialResult(
        "res1", DateTimeOffset.UtcNow, "73.162.10.55", "US", "美国", "California", "San Jose",
        "Comcast Cable", "Comcast", "AS7922", 160, 92, true, true, "5/5",
        new ExitDiagnostics(false, false, false, true, false, 8, "Residential", "no", 5, 8, [], false, "whois.arin.net", "COMCAST"),
        new(),
        new ProxyEndpoint("c1", "proxy1.bringyour.com", 7001, 7443, "tok??>>~abc", "https://tok.proxy1.bringyour.com:443", null));

    var exports = ProxyExporters.BuildAllExports(sample, "192.168.1.10", 18790, "http://192.168.1.10:18789/sub/tok123");
    var srUri = exports["shadowrocket_uri"];
    Assert(srUri.StartsWith("https://") && srUri.Contains("?remarks=UR-US-"), $"Shadowrocket URI format invalid: {srUri}");
    var b64Part = srUri["https://".Length..srUri.IndexOf('?')];
    Assert(!b64Part.Contains('+') && !b64Part.Contains('/') && !b64Part.Contains('='), $"Shadowrocket Base64 must be URL-safe without padding: {b64Part}");
    Assert(exports["shadowrocket_deeplink"] == "shadowrocket://add/" + srUri, "Shadowrocket deep link format invalid");
    Assert(exports["shadowrocket_sub_qr"].StartsWith("sub://"), "Shadowrocket sub QR format invalid");
    Assert(exports["stash_deeplink"].StartsWith("stash://install-config?url="), "Stash deep link format invalid");
    Assert(exports["clash_yaml"].Contains("tls: true") && exports["clash_yaml"].Contains("port: 443"), "Clash YAML must include tls: true");
    Assert(exports["surge_line"].Contains("= https, tok.proxy1.bringyour.com, 443"), "Surge format invalid");
    Assert(exports["loon_line"].Contains("proxy1.bringyour.com, 443, tok??>>~abc, \"x\""), "Loon format must quote password");
    Assert(exports["qx_line"].StartsWith("http=tok.proxy1.bringyour.com:443") && exports["qx_line"].Contains("over-tls=true"), "QX format invalid");
    Assert(exports["singbox_json"].Contains("\"server_port\": 443"), "Sing-box format invalid");

    Assert(exports["https_url"] == "https://tok%3F%3F%3E%3E~abc:x@tok.proxy1.bringyour.com", "Signed HTTPS address not preserved");
    Assert(exports["http_url"].StartsWith("http://") && exports["http_url"].EndsWith(":7001"), "Explicit HTTP export missing");
    Assert(exports["singbox_json"].Contains("\"enabled\": true"), "Sing-box TLS missing");
    Assert(Encoding.UTF8.GetString(Convert.FromBase64String(ProxyExporters.BuildBase64Subscription(sample))) == srUri, "Subscription differs from QR");
    var noTls = sample with { Proxy = sample.Proxy with { HttpsProxyUrl = null, HttpsProxyPort = null } };
    try { ProxyExporters.FormatHttpsUrl(noTls); throw new Exception("Unexpected HTTP fallback"); }
    catch (InvalidOperationException) { }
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

// 10. v1.1.0: ProviderCache keeps qualified nodes first and deprioritizes DC hotspot cities
await RunTest("ProviderCache preserves qualified residential nodes first and deprioritizes DC hotspot cities", () =>
{
    var cache = new ProviderCache();
    cache.Record("qual-01", "US", "qualified", "purity 95");
    cache.Record("dc-bad1", "US", "datacenter", "aws");
    var providers = new List<ProviderCandidate>
    {
        new("dc-bad1", 1, 9999, [], "California", "San Jose", "US"),
        new("hot-01", 1, 9999, [], "California", "Fremont", "US"),
        new("norm-01", 1, 5000, [], "Texas", "Austin", "US"),
        new("qual-01", 2, 3000, [], "Oregon", "Portland", "US"),
    };
    var filtered = cache.FilterAndSort(providers, "US", null, null, skipCached: true);
    Assert(filtered.Count == 3, $"Should skip dc-bad1 only and keep qual-01, got {filtered.Count}");
    Assert(filtered[0].ClientId == "qual-01", $"Qualified node should sort first, got {filtered[0].ClientId}");
    Assert(filtered[1].ClientId == "norm-01", $"Normal city should precede DC hotspot Fremont, got {filtered[1].ClientId}");
    Assert(filtered[2].ClientId == "hot-01", $"Fremont should sort last, got {filtered[2].ClientId}");
    return Task.CompletedTask;
});

// 11. v1.1.0: ResidentialAnalyzer rejects when ALL residential detectors fail, and falls back to ipwho.is when ip-api fails
await RunTest("ResidentialAnalyzer blocks when all detectors fail and uses ipwho.is fallback", async () =>
{
    var fakeProxy = new ProxyEndpoint("c3", "proxy.ur.test", 7001, null, "tok", null, null);
    var okProbe = new FakeProxyProbe(_ => new ProxyProbeResponse(200, "73.162.10.55\n", 120));
    var allFailHttp = new HttpClient(new FakeHttpHandler(_ => (HttpStatusCode.InternalServerError, "")));
    var allFailAnalyzer = new ResidentialAnalyzer(okProbe, allFailHttp);
    var resFail = await allFailAnalyzer.AnalyzeAsync(fakeProxy, new HuntRequest { CountryCode = "US", RequireResidential = true });
    Assert(!resFail.Passed && resFail.Verdict == "detector_failed", $"Expected detector_failed when all detectors fail, got {resFail.Verdict}");

    var fallbackProbe = new FakeProxyProbe(host =>
    {
        if (host == "my.ippure.com")
            return new ProxyProbeResponse(200, """{"ip":"73.162.10.55","isResidential":true,"isBroadcast":false,"fraudScore":5,"countryCode":"US"}""", 150);
        return new ProxyProbeResponse(200, "73.162.10.55\n", 100);
    });
    var fallbackHttp = new HttpClient(new FakeHttpHandler(url =>
    {
        if (url.Contains("ip-api.com")) return (HttpStatusCode.TooManyRequests, "");
        if (url.Contains("ipwho.is"))
            return (HttpStatusCode.OK, """{"success":true,"country_code":"US","region":"California","city":"Los Angeles","connection":{"isp":"AT&T Internet","org":"AT&T","asn":7018}}""");
        return (HttpStatusCode.NotFound, "");
    }));
    var fbAnalyzer = new ResidentialAnalyzer(fallbackProbe, fallbackHttp);
    var resFb = await fbAnalyzer.AnalyzeAsync(fakeProxy, new HuntRequest { CountryCode = "US", RequireResidential = true, FraudMax = 25 });
    Assert(resFb.Passed && resFb.Isp == "AT&T Internet", $"ipwho.is fallback should pass with AT&T Internet, got {resFb.Reason}");
});

// 12. v1.1.0: HuntEngine streaming pagination beyond 5 pages
await RunTest("HuntEngine streams additional provider pages when initial pages fail", async () =>
{
    var pagingClient = new PagingURClient();
    var analyzer = new FakeAnalyzer();
    var cache = new ProviderCache();
    var engine = new HuntEngine(pagingClient, analyzer, cache);

    await engine.StartHuntAsync("tok", false, new HuntRequest
    {
        CountryLocationId = "loc-us",
        CountryCode = "US",
        CountryName = "美国",
        Mode = "fixed",
        MaxAttempts = 12,
        WarmupSeconds = 0,
        ConfirmWaitSec = 0,
        AutoConnectProxy = false
    });
    var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while (engine.IsRunning && DateTimeOffset.UtcNow < deadline) await Task.Delay(50);

    Assert(pagingClient.PagesRequested >= 2, $"Expected multiple streaming pages fetched, got {pagingClient.PagesRequested}");
    Assert(engine.LockedResult is not null, "Should lock residential IP after streaming pagination");
});

// 13. v1.1.0: LocalProxyServer Fail-Closed Kill Switch blocks both CONNECT and plain HTTP
await RunTest("LocalProxyServer Kill Switch blocks CONNECT and plain HTTP without leaking direct", async () =>
{
    var router = new SplitRouter();
    router.Configure("global");
    await using var localProxy = new LocalProxyServer(router);
    localProxy.SetKillSwitchEnabled(true);
    localProxy.SetUpstream(new ProxyEndpoint("c-ks", "127.0.0.1", 65001, null, "tok", null, null), "73.1.2.3", "美国");
    localProxy.TripKillSwitch("exit drifted");
    var port = GetFreeTcpPort();
    await localProxy.StartAsync(port, lanShare: false);

    using (var cli = new TcpClient())
    {
        await cli.ConnectAsync(IPAddress.Loopback, port);
        var s = cli.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes("CONNECT example.com:443 HTTP/1.1\r\nHost: example.com:443\r\n\r\n"));
        var buf = new byte[256];
        var n = await s.ReadAsync(buf);
        var resp = Encoding.ASCII.GetString(buf, 0, n);
        Assert(resp.StartsWith("HTTP/1.1 503 "), $"Expected 503 on CONNECT during Kill Switch, got: {resp}");
    }

    using (var cli = new TcpClient())
    {
        await cli.ConnectAsync(IPAddress.Loopback, port);
        var s = cli.GetStream();
        await s.WriteAsync(Encoding.ASCII.GetBytes("GET http://example.com/ HTTP/1.1\r\nHost: example.com\r\n\r\n"));
        var buf = new byte[256];
        var n = await s.ReadAsync(buf);
        var resp = Encoding.ASCII.GetString(buf, 0, n);
        Assert(resp.StartsWith("HTTP/1.1 503 "), $"Expected 503 on plain HTTP during Kill Switch, got: {resp}");
    }
});

// 14. v1.1.0: FavoriteStore & Multi-Node Aggregate Clash/Base64 Exports
await RunTest("FavoriteStore deduplicates and ProxyExporters builds multi-node aggregate subscriptions", () =>
{
    var tmpFav = Path.Combine(Path.GetTempPath(), $"ur-fav-{Guid.NewGuid():N}.json");
    try
    {
        var store = new FavoriteStore(tmpFav);
        store.Upsert(new FavoriteNode("p1", "loc-us", "US", "美国", "CA", "LA", "AT&T", "AS7018", "12.1.1.1", 90, "💎 珍藏级家宽", true, 120, 850, DateTimeOffset.UtcNow));
        store.Upsert(new FavoriteNode("p1", "loc-us", "US", "美国", "CA", "LA", "AT&T", "AS7018", "12.1.1.2", 95, "💎 珍藏级家宽", true, 110, 920, DateTimeOffset.UtcNow));
        Assert(store.List().Count == 1 && store.List()[0].LastIp == "12.1.1.2", "FavoriteStore should deduplicate and keep latest");

        var n1 = new LockedResidentialResult("id1", DateTimeOffset.UtcNow, "12.1.1.2", "US", "美国", "CA", "LA", "AT&T", "AT&T", "AS7018", 120, 95, true, true, "5/5",
            new ExitDiagnostics(false, false, false, true, false, 5, "Residential", "no", 5, 5, [], false, "whois.arin.net", "ATT"), new(),
            new ProxyEndpoint("c1", "p1.ur.test", 7001, 7443, "tok1", null, null));
        var n2 = n1 with { Id = "id2", Ip = "133.1.2.3", CountryCode = "JP", CountryName = "日本", Isp = "NTT", Proxy = new ProxyEndpoint("c2", "p2.ur.test", 7002, 7444, "tok2", null, null) };

        var clashPool = ProxyExporters.BuildClashYaml([n1, n2]);
        Assert(clashPool.Contains("UR-家宽自动优选") && clashPool.Contains("p1.ur.test") && clashPool.Contains("p2.ur.test"), "Aggregate Clash YAML missing nodes or url-test group");
        var b64Pool = Encoding.UTF8.GetString(Convert.FromBase64String(ProxyExporters.BuildBase64Subscription([n1, n2])));
        Assert(b64Pool.Split('\n').Length == 2, "Aggregate Base64 subscription must contain 2 node lines");
    }
    finally
    {
        try { if (File.Exists(tmpFav)) File.Delete(tmpFav); } catch { }
    }
    return Task.CompletedTask;
});

// 15. v1.1.0: HuntEngine multi-account parallel hunting
await RunTest("HuntEngine hunts concurrently across multiple accounts and locks first residential winner", async () =>
{
    var fakeUr = new FakeURClient();
    var fakeAnalyzer = new FakeAnalyzer();
    var cache = new ProviderCache();
    var engine = new HuntEngine(fakeUr, fakeAnalyzer, cache);
    var accounts = new List<AccountPoolItem>
    {
        new() { Id = "acc-1", Name = "A1", Token = "tok-1", PlanPro = true },
        new() { Id = "acc-2", Name = "A2", Token = "tok-2", PlanPro = true }
    };

    await engine.StartHuntWithAccountsAsync(accounts, new HuntRequest
    {
        CountryLocationId = "loc-us",
        CountryCode = "US",
        CountryName = "美国",
        Mode = "fixed",
        MaxAttempts = 6,
        WarmupSeconds = 0,
        ConfirmWaitSec = 0,
        ParallelMultiAccount = true,
        AutoConnectProxy = false
    });
    var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
    while (engine.IsRunning && DateTimeOffset.UtcNow < deadline) await Task.Delay(50);

    Assert(engine.LockedResult is not null && engine.LockedResult.Ip == "73.162.10.55",
        $"Multi-account hunt should lock residential winner (locked={engine.LockedResult?.Ip ?? "null"}, attempts={engine.Stats.Attempts}, logs={string.Join(" | ", engine.GetRecentEvents().Select(e => e.Message))})");
});

// 16. v1.1.1: API DTO snake_case JSON deserialization test
await RunTest("API request DTOs deserialize snake_case JSON payloads accurately", () =>
{
    var opts = new System.Text.Json.JsonSerializerOptions { PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower };
    var codeDto = System.Text.Json.JsonSerializer.Deserialize<URHomeProxy.Program.CodeLoginDto>("""{"auth_code":"abc123","persist_as_api_key":false}""", opts);
    Assert(codeDto is { AuthCode: "abc123", PersistAsApiKey: false }, "CodeLoginDto snake_case deserialization failed");

    var pwDto = System.Text.Json.JsonSerializer.Deserialize<URHomeProxy.Program.PasswordLoginDto>("""{"user_auth":"me@ur.io","password":"secret","persist_as_api_key":true}""", opts);
    Assert(pwDto is { UserAuth: "me@ur.io", Password: "secret", PersistAsApiKey: true }, "PasswordLoginDto snake_case deserialization failed");

    var keyDto = System.Text.Json.JsonSerializer.Deserialize<URHomeProxy.Program.ApiKeyLoginDto>("""{"api_key":"urn_xyz","persist":false}""", opts);
    Assert(keyDto is { ApiKey: "urn_xyz", Persist: false }, "ApiKeyLoginDto snake_case deserialization failed");

    var favDto = System.Text.Json.JsonSerializer.Deserialize<URHomeProxy.Program.FavoriteReconnectDto>("""{"provider_client_id":"prov-1"}""", opts);
    Assert(favDto is { ProviderClientId: "prov-1" }, "FavoriteReconnectDto snake_case deserialization failed");

    var sysDto = System.Text.Json.JsonSerializer.Deserialize<URHomeProxy.Program.SystemProxyDto>("""{"enabled":true,"force_takeover":true}""", opts);
    Assert(sysDto is { Enabled: true, ForceTakeover: true }, "SystemProxyDto snake_case deserialization failed");

    var togDto = System.Text.Json.JsonSerializer.Deserialize<URHomeProxy.Program.ProxyToggleDto>("""{"enable_system_proxy":true,"force_takeover":true}""", opts);
    Assert(togDto is { EnableSystemProxy: true, ForceTakeover: true }, "ProxyToggleDto snake_case deserialization failed");
    return Task.CompletedTask;
});

// 17. v1.1.1: URNetworkClient handles both top-level and nested by_jwt and api_key responses
await RunTest("URNetworkClient parses top-level and nested auth/api-key responses", async () =>
{
    var client = new URNetworkClient(new HttpClient(new FakeHttpHandler(url =>
    {
        if (url.EndsWith("/auth/code-login"))
            return (HttpStatusCode.OK, """{"network":{"by_jwt":"jwt-nested-code"}}""");
        if (url.EndsWith("/auth/login-with-password"))
            return (HttpStatusCode.OK, """{"network":{"by_jwt":"jwt-from-pw"}}""");
        if (url.EndsWith("/account/api-key"))
            return (HttpStatusCode.OK, """{"api_key":{"api_key":"urn_nested_key"}}""");
        if (url.EndsWith("/network/sessions"))
            return (HttpStatusCode.OK, """{"current_session_id":"sid-1"}""");
        return (HttpStatusCode.NotFound, "{}");
    })));

    var (jwtCode, sidCode) = await client.RedeemAuthCodeAsync("code-123");
    Assert(jwtCode == "jwt-nested-code" && sidCode == "sid-1", $"RedeemAuthCode nested mismatch: {jwtCode}");

    var (jwtPw, sidPw) = await client.LoginWithPasswordAsync("me@ur.io", "pw");
    Assert(jwtPw == "jwt-from-pw" && sidPw == "sid-1", $"LoginWithPassword mismatch: {jwtPw}");

    var key = await client.CreateApiKeyAsync(jwtPw, "test");
    Assert(key == "urn_nested_key", $"CreateApiKey nested mismatch: {key}");
});

// 18. v1.2.0: HuntEngine batch checkpoint pauses, preserves candidate pool, relaxes and locks in batch 2
await RunTest("HuntEngine batch checkpoint pauses at limit, relaxes criteria, and locks winner in batch 2", async () =>
{
    var fakeUr = new CheckpointURClient();
    var analyzer = new CheckpointAnalyzer();
    var cache = new ProviderCache();
    var engine = new HuntEngine(fakeUr, analyzer, cache);

    await engine.StartHuntAsync("tok", false, new HuntRequest
    {
        CountryLocationId = "loc-us",
        CountryCode = "US",
        CountryName = "美国",
        Mode = "fixed",
        MaxAttempts = 2,
        FraudMax = 20,
        RequireNative = true,
        MinSpeedKbps = 500,
        LatencyMaxMs = 2000,
        WarmupSeconds = 0,
        ConfirmWaitSec = 0,
        OnBatchExhausted = "ask",
        AutoConnectProxy = false
    });

    var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
    while (!engine.AwaitingContinue && engine.IsRunning && DateTimeOffset.UtcNow < deadline)
        await Task.Delay(30);

    Assert(engine.AwaitingContinue && engine.PendingCheckpoint is not null, "Should pause at batch limit 2 awaiting continue");
    Assert(engine.PendingCheckpoint!.Attempts == 2, $"Expected 2 attempts before pause, got {engine.PendingCheckpoint.Attempts}");
    Assert(engine.PendingCheckpoint.CanRelax, "Should offer smart relax option when criteria are strict");
    var pagesBeforeContinue = fakeUr.FindCalls;

    var accepted = engine.SubmitContinueDecision(new ContinueDecision(Continue: true, ExtraRounds: 5, Unlimited: false, RelaxCriteria: true));
    Assert(accepted, "Continue decision should be accepted");

    deadline = DateTimeOffset.UtcNow.AddSeconds(10);
    while (engine.IsRunning && DateTimeOffset.UtcNow < deadline)
        await Task.Delay(30);

    Assert(!engine.IsRunning, "Hunt should finish after locking winner in batch 2");
    Assert(engine.LockedResult is not null && engine.LockedResult.Ip == "73.162.10.99", $"Expected batch 2 winner, got {engine.LockedResult?.Ip ?? "null"}");
    Assert(fakeUr.FindCalls == pagesBeforeContinue, "Should reuse existing candidate pool without re-scanning batch 1");
});

// 19. v1.2.0: HuntEngine exits promptly on Stop decision or StopHuntAsync while paused
await RunTest("HuntEngine stops cleanly on continue=false or StopHuntAsync while paused", async () =>
{
    var engine1 = new HuntEngine(new CheckpointURClient(), new CheckpointAnalyzer(), new ProviderCache());
    await engine1.StartHuntAsync("tok", false, new HuntRequest
    {
        CountryLocationId = "loc-us", CountryCode = "US", CountryName = "美国",
        Mode = "fixed", MaxAttempts = 1, WarmupSeconds = 0, ConfirmWaitSec = 0, OnBatchExhausted = "ask", AutoConnectProxy = false
    });
    var d1 = DateTimeOffset.UtcNow.AddSeconds(5);
    while (!engine1.AwaitingContinue && DateTimeOffset.UtcNow < d1) await Task.Delay(20);
    Assert(engine1.AwaitingContinue, "engine1 should pause");
    engine1.SubmitContinueDecision(new ContinueDecision(false));
    while (engine1.IsRunning && DateTimeOffset.UtcNow < d1) await Task.Delay(20);
    Assert(!engine1.IsRunning && !engine1.AwaitingContinue, "engine1 should exit after continue=false");

    var engine2 = new HuntEngine(new CheckpointURClient(), new CheckpointAnalyzer(), new ProviderCache());
    await engine2.StartHuntAsync("tok", false, new HuntRequest
    {
        CountryLocationId = "loc-us", CountryCode = "US", CountryName = "美国",
        Mode = "fixed", MaxAttempts = 1, WarmupSeconds = 0, ConfirmWaitSec = 0, OnBatchExhausted = "ask", AutoConnectProxy = false
    });
    var d2 = DateTimeOffset.UtcNow.AddSeconds(5);
    while (!engine2.AwaitingContinue && DateTimeOffset.UtcNow < d2) await Task.Delay(20);
    Assert(engine2.AwaitingContinue, "engine2 should pause");
    var sw = System.Diagnostics.Stopwatch.StartNew();
    await engine2.StopHuntAsync("tok");
    sw.Stop();
    Assert(!engine2.IsRunning && sw.Elapsed.TotalSeconds < 2, $"StopHuntAsync while paused took {sw.Elapsed.TotalSeconds:F2}s");
});

// 20. v1.2.0: HuntEngine OnBatchExhausted="auto" automatically continues past limit
await RunTest("HuntEngine auto-continues across batch limit when OnBatchExhausted=auto", async () =>
{
    var engine = new HuntEngine(new CheckpointURClient(), new CheckpointAnalyzer(), new ProviderCache());
    await engine.StartHuntAsync("tok", false, new HuntRequest
    {
        CountryLocationId = "loc-us", CountryCode = "US", CountryName = "美国",
        Mode = "fixed", MaxAttempts = 2, WarmupSeconds = 0, ConfirmWaitSec = 0, OnBatchExhausted = "auto", AutoConnectProxy = false
    });
    var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
    while (engine.IsRunning && DateTimeOffset.UtcNow < deadline) await Task.Delay(30);
    Assert(!engine.IsRunning && engine.LockedResult is not null && engine.LockedResult.Ip == "73.162.10.99",
        $"Auto-continue should cross batch limit and lock winner (attempts={engine.Stats.Attempts})");
});

// 21. v1.2.0: UnlockChecker parses ChatGPT, Claude, Netflix (full & originals-only), TikTok, YouTube, Cloudflare
await RunTest("UnlockChecker parses AI and streaming unlock responses accurately", async () =>
{
    var ep = new ProxyEndpoint("u1", "proxy.test", 7001, null, "tok", null, null);
    var probeFull = new FakeProxyProbe((host, path) => (host, path) switch
    {
        ("chatgpt.com", "/cdn-cgi/trace") => new ProxyProbeResponse(200, "ip=1.2.3.4\nloc=US\ncolo=LAX\n", 80),
        ("ios.chat.openai.com", _) => new ProxyProbeResponse(200, """{"status":"normal"}""", 120),
        ("claude.ai", "/cdn-cgi/trace") => new ProxyProbeResponse(200, "loc=US\n", 70),
        ("claude.ai", "/login") => new ProxyProbeResponse(200, "<html>Claude</html>", 130),
        ("www.netflix.com", "/title/81280792") => new ProxyProbeResponse(200, """{"country":"us"}""", 150),
        ("www.tiktok.com", _) => new ProxyProbeResponse(200, """{"region":"US"}""", 110),
        ("www.youtube.com", _) => new ProxyProbeResponse(200, """{"countryCode":"US"}""", 140),
        ("www.cloudflare.com", "/cdn-cgi/trace") => new ProxyProbeResponse(200, "ip=1.2.3.4\nloc=US\ncolo=LAX\n", 60),
        _ => new ProxyProbeResponse(404, "", 50)
    });
    var full = await new UnlockChecker(probeFull).CheckAllAsync(ep);
    Assert(full.Count == 6, $"Expected 6 unlock checks, got {full.Count}");
    Assert(full.All(x => x.Status == "unlocked"), $"Expected all unlocked, got: {string.Join(", ", full.Select(x => $"{x.Service}={x.Status}"))}");
    Assert(full.First(x => x.Service == "Cloudflare").Summary.Contains("US · LAX"), "Cloudflare summary should contain loc & colo");

    var probeOrig = new FakeProxyProbe((host, path) => (host, path) switch
    {
        ("www.netflix.com", "/title/81280792") => new ProxyProbeResponse(404, "", 120),
        ("www.netflix.com", "/title/80018499") => new ProxyProbeResponse(200, """{"country":"jp"}""", 120),
        ("chatgpt.com", "/cdn-cgi/trace") => new ProxyProbeResponse(200, "loc=HK\n", 90),
        _ => new ProxyProbeResponse(403, "", 80)
    });
    var orig = await new UnlockChecker(probeOrig).CheckAllAsync(ep);
    Assert(orig.First(x => x.Service == "Netflix").Status == "originals_only", "Netflix should detect originals_only");
    Assert(orig.First(x => x.Service == "ChatGPT").Status == "blocked", "ChatGPT should block HK");
});

// 22. v1.2.0: WebhookNotifier formats all supported platforms
await RunTest("WebhookNotifier builds valid payloads for Discord, Telegram, DingTalk, Feishu, WeCom, Bark, and generic", () =>
{
    var (_, discord) = WebhookNotifier.BuildPayload("https://discord.com/api/webhooks/1/abc", "T", "B");
    Assert(discord.Contains("\"content\""), $"Discord payload invalid: {discord}");

    var (tgUrl, tgBody) = WebhookNotifier.BuildPayload("https://api.telegram.org/bot123/sendMessage?chat_id=999", "T", "B");
    Assert(!tgUrl.Contains("chat_id=") && tgBody.Contains("\"chat_id\":\"999\"") && tgBody.Contains("\"text\""), $"Telegram payload invalid: {tgUrl} {tgBody}");

    var (_, dt) = WebhookNotifier.BuildPayload("https://oapi.dingtalk.com/robot/send?access_token=abc", "T", "B");
    Assert(dt.Contains("\"msgtype\":\"text\"") && dt.Contains("[URHomeProxy]"), $"DingTalk payload invalid: {dt}");

    var (_, fs) = WebhookNotifier.BuildPayload("https://open.feishu.cn/open-apis/bot/v2/hook/abc", "T", "B");
    Assert(fs.Contains("\"msgtype\":\"text\""), $"Feishu payload invalid: {fs}");

    var (_, wc) = WebhookNotifier.BuildPayload("https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=abc", "T", "B");
    Assert(wc.Contains("\"msgtype\":\"text\""), $"WeCom payload invalid: {wc}");

    var (_, bark) = WebhookNotifier.BuildPayload("https://api.day.app/mykey", "T", "B");
    Assert(bark.Contains("\"group\":\"URHomeProxy\""), $"Bark payload invalid: {bark}");

    var (_, gen) = WebhookNotifier.BuildPayload("https://example.com/hook", "T", "B");
    Assert(gen.Contains("\"app\":\"URHomeProxy\"") && gen.Contains("\"message\""), $"Generic payload invalid: {gen}");
    return Task.CompletedTask;
});

// 23. v1.2.0: SplitRouter focused mode saves bandwidth for risk-sensitive business domains only
await RunTest("SplitRouter focused mode routes only sensitive business and custom proxy domains via proxy", () =>
{
    var router = new SplitRouter();
    router.Configure("focused", customBypassDomains: ["skip.openai.com"], customProxyDomains: ["myshop.test"]);
    Assert(router.Decide("chatgpt.com") == RouteAction.Proxy, "ChatGPT must use proxy in focused mode");
    Assert(router.Decide("api.anthropic.com") == RouteAction.Proxy, "Claude API must use proxy in focused mode");
    Assert(router.Decide("www.tiktok.com") == RouteAction.Proxy, "TikTok must use proxy in focused mode");
    Assert(router.Decide("sub.myshop.test") == RouteAction.Proxy, "Custom proxy domain must use proxy in focused mode");
    Assert(router.Decide("skip.openai.com") == RouteAction.Direct, "Custom bypass must override focused proxy rules");
    Assert(router.Decide("www.wikipedia.org") == RouteAction.Direct, "General overseas traffic stays direct in focused mode");
    Assert(router.Decide("www.baidu.com") == RouteAction.Direct, "CN traffic stays direct in focused mode");
    Assert(router.Decide("192.168.1.1") == RouteAction.Direct, "LAN stays direct in focused mode");
    Assert(router.Decide("1.1.1.1") == RouteAction.Direct, "Raw public IP stays direct in focused mode");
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

sealed class FakeProxyProbe : IProxyProbe
{
    private readonly Func<string, string, ProxyProbeResponse> _responder;
    public FakeProxyProbe(Func<string, ProxyProbeResponse> responder) => _responder = (host, _) => responder(host);
    public FakeProxyProbe(Func<string, string, ProxyProbeResponse> responder) => _responder = responder;

    public Task<ProxyProbeResponse> HttpsGetViaProxyAsync(ProxyEndpoint proxy, string targetHost, string path, TimeSpan timeout, Dictionary<string, string>? extraHeaders = null, CancellationToken ct = default) =>
        Task.FromResult(_responder(targetHost, path));
}

sealed class CheckpointURClient : IURNetworkClient
{
    public int FindCalls { get; private set; }
    private int _seq;
    public Task<List<CountryOption>> GetLocationsAsync(CancellationToken ct = default) => Task.FromResult(new List<CountryOption>());
    public Task<List<CountryOption>> SearchLocationsAsync(string query, string rankMode = "speed", CancellationToken ct = default) => Task.FromResult(new List<CountryOption>());
    public Task<(string ByJwt, string? SessionId)> RedeemAuthCodeAsync(string authCode, CancellationToken ct = default) => Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<(string ByJwt, string? SessionId)> LoginWithPasswordAsync(string userAuth, string password, CancellationToken ct = default) => Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<string> CreateApiKeyAsync(string byJwt, string name = "URHomeProxy", CancellationToken ct = default) => Task.FromResult("key");
    public Task<string> CreateGuestJwtAsync(CancellationToken ct = default) => Task.FromResult("g");
    public Task<(string Token, string AuthMode, string NetworkName, string? SeedPhrase)> CreateAutoAccountAsync(CancellationToken ct = default) => Task.FromResult<(string, string, string, string?)>(("k", "auto", "n", "s"));
    public Task<AccountBalance?> GetBalanceAsync(string token, CancellationToken ct = default) => Task.FromResult<AccountBalance?>(null);
    public Task<bool> RevokeSessionAsync(string token, string? sessionId = null, CancellationToken ct = default) => Task.FromResult(true);
    public Task<(string? Email, string? NetworkName)> GetUserAsync(string token, CancellationToken ct = default) => Task.FromResult<(string?, string?)>((null, null));
    public Task<(List<ProxyEndpoint> Proxies, bool PlanPro)> ListProxiesAsync(string token, CancellationToken ct = default) =>
        Task.FromResult((new List<ProxyEndpoint>(), true));
    public Task<List<ProviderCandidate>> FindProvidersAsync(string token, string locationId, IReadOnlyCollection<string>? excludeClientIds = null, int count = 200, CancellationToken ct = default)
    {
        FindCalls++;
        if (FindCalls > 1) return Task.FromResult(new List<ProviderCandidate>());
        return Task.FromResult(new List<ProviderCandidate>
        {
            new("cp-dc-1", 1, 9000, [], "California", "LA", "US"),
            new("cp-dc-2", 1, 8000, [], "Texas", "Dallas", "US"),
            new("cp-win-3", 1, 7000, [], "Oregon", "Portland", "US"),
            new("cp-extra-4", 1, 6000, [], "Washington", "Seattle", "US"),
        });
    }
    public Task<ProxyEndpoint> CreateProxyAsync(string token, string? locationId, string? providerClientId, string description, bool proNativeResidentialLock = false, CancellationToken ct = default)
    {
        var n = Interlocked.Increment(ref _seq);
        return Task.FromResult(new ProxyEndpoint($"cp-px-{n}", "p.test", 7000 + n, null, $"t-{n}", null, null, description, providerClientId));
    }
    public Task RemoveClientAsync(string token, string clientId, CancellationToken ct = default) => Task.CompletedTask;
}

sealed class CheckpointAnalyzer : IResidentialAnalyzer
{
    public Task<DetectorEvaluationResult> AnalyzeAsync(ProxyEndpoint proxy, HuntRequest criteria, bool runAllDiagnostics = false, Func<StageOutcome, Task>? onStage = null, CancellationToken ct = default)
    {
        if (proxy.ProviderClientId == "cp-win-3")
        {
            return Task.FromResult(new DetectorEvaluationResult(true, "qualified", "通过", "73.162.10.99", "US", "Oregon", "Portland", "Comcast", "Comcast", "AS7922", 140, 85, true, true, "5/5",
                new ExitDiagnostics(false, false, false, true, false, 15, "Residential", "no", 10, 12, [], false, "whois.arin.net", "COMCAST"), new()));
        }
        return Task.FromResult(new DetectorEvaluationResult(false, "datacenter", "模拟机房", "34.1.2.3", "US", null, null, "AWS", "AWS", "AS16509", 90, 0, false, false, "5/5",
            new ExitDiagnostics(true, false, false, false, true, 90, "Hosting", "no", 80, 80, [], true, null, null), new()));
    }
    public Task<(string? Ip, double LatencyMs)> QuickExitProbeAsync(ProxyEndpoint proxy, CancellationToken ct = default) =>
        Task.FromResult<(string?, double)>(("73.162.10.99", 120));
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
    private readonly object _lk = new();
    public List<string> RemovedClientIds { get; } = [];
    private int _createCount;
    private readonly List<ProxyEndpoint> _active = [new("old-slot-1", "old.proxy", 7000, null, "oldtok", null, null)];

    public Task<List<CountryOption>> GetLocationsAsync(CancellationToken ct = default) =>
        Task.FromResult(new List<CountryOption> { new("loc-us", "US", "United States", "美国", 100, true) });
    public Task<List<CountryOption>> SearchLocationsAsync(string query, string rankMode = "speed", CancellationToken ct = default) =>
        Task.FromResult(new List<CountryOption> { new("loc-la", "US", "Los Angeles", "美国 · Los Angeles", 38, false, "city", "California", "Los Angeles") });
    public Task<(string ByJwt, string? SessionId)> RedeemAuthCodeAsync(string authCode, CancellationToken ct = default) =>
        Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<(string ByJwt, string? SessionId)> LoginWithPasswordAsync(string userAuth, string password, CancellationToken ct = default) =>
        Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<string> CreateApiKeyAsync(string byJwt, string name = "URHomeProxy", CancellationToken ct = default) =>
        Task.FromResult("apikey");
    public Task<string> CreateGuestJwtAsync(CancellationToken ct = default) => Task.FromResult("guest-jwt");
    public Task<(string Token, string AuthMode, string NetworkName, string? SeedPhrase)> CreateAutoAccountAsync(CancellationToken ct = default) =>
        Task.FromResult<(string, string, string, string?)>(("urn_auto_key", "auto", "urhp-test", "word1 word2"));
    public Task<AccountBalance?> GetBalanceAsync(string token, CancellationToken ct = default) =>
        Task.FromResult<AccountBalance?>(new AccountBalance(1024 * 1024 * 500, 1024 * 1024 * 1024, 0, "Free"));
    public Task<bool> RevokeSessionAsync(string token, string? sessionId = null, CancellationToken ct = default) => Task.FromResult(true);
    public Task<(string? Email, string? NetworkName)> GetUserAsync(string token, CancellationToken ct = default) => Task.FromResult<(string?, string?)>(("u@t.com", "net"));
    public Task<(List<ProxyEndpoint> Proxies, bool PlanPro)> ListProxiesAsync(string token, CancellationToken ct = default)
    {
        lock (_lk) return Task.FromResult((_active.ToList(), false));
    }
    public Task<List<ProviderCandidate>> FindProvidersAsync(string token, string locationId, IReadOnlyCollection<string>? excludeClientIds = null, int count = 200, CancellationToken ct = default)
    {
        if (excludeClientIds is { Count: > 0 }) return Task.FromResult(new List<ProviderCandidate>());
        return Task.FromResult(new List<ProviderCandidate>
        {
            new("prov-dc-1", 1, 9000, [], "California", "LA", "US"),
            new("prov-home-2", 1, 5000, [], "California", "SJ", "US"),
        });
    }
    public Task<ProxyEndpoint> CreateProxyAsync(string token, string? locationId, string? providerClientId, string description, bool proNativeResidentialLock = false, CancellationToken ct = default)
    {
        var n = Interlocked.Increment(ref _createCount);
        var ep = new ProxyEndpoint($"created-{n}", "proxy.test", 7000 + n, 7443, $"tok-{n}", $"https://tok-{n}.proxy.test:443", null, description, providerClientId);
        lock (_lk) _active.Add(ep);
        return Task.FromResult(ep);
    }
    public Task RemoveClientAsync(string token, string clientId, CancellationToken ct = default)
    {
        lock (_lk)
        {
            RemovedClientIds.Add(clientId);
            _active.RemoveAll(p => p.ClientId == clientId);
        }
        return Task.CompletedTask;
    }
}

sealed class PagingURClient : IURNetworkClient
{
    public int PagesRequested { get; private set; }
    private int _seq;
    public Task<List<CountryOption>> GetLocationsAsync(CancellationToken ct = default) => Task.FromResult(new List<CountryOption>());
    public Task<List<CountryOption>> SearchLocationsAsync(string query, string rankMode = "speed", CancellationToken ct = default) => Task.FromResult(new List<CountryOption>());
    public Task<(string ByJwt, string? SessionId)> RedeemAuthCodeAsync(string authCode, CancellationToken ct = default) => Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<(string ByJwt, string? SessionId)> LoginWithPasswordAsync(string userAuth, string password, CancellationToken ct = default) => Task.FromResult<(string, string?)>(("jwt", "sid"));
    public Task<string> CreateApiKeyAsync(string byJwt, string name = "URHomeProxy", CancellationToken ct = default) => Task.FromResult("key");
    public Task<string> CreateGuestJwtAsync(CancellationToken ct = default) => Task.FromResult("g");
    public Task<(string Token, string AuthMode, string NetworkName, string? SeedPhrase)> CreateAutoAccountAsync(CancellationToken ct = default) => Task.FromResult<(string, string, string, string?)>(("k", "auto", "n", "s"));
    public Task<AccountBalance?> GetBalanceAsync(string token, CancellationToken ct = default) => Task.FromResult<AccountBalance?>(null);
    public Task<bool> RevokeSessionAsync(string token, string? sessionId = null, CancellationToken ct = default) => Task.FromResult(true);
    public Task<(string? Email, string? NetworkName)> GetUserAsync(string token, CancellationToken ct = default) => Task.FromResult<(string?, string?)>((null, null));
    public Task<(List<ProxyEndpoint> Proxies, bool PlanPro)> ListProxiesAsync(string token, CancellationToken ct = default) =>
        Task.FromResult((new List<ProxyEndpoint>(), true));
    public Task<List<ProviderCandidate>> FindProvidersAsync(string token, string locationId, IReadOnlyCollection<string>? excludeClientIds = null, int count = 200, CancellationToken ct = default)
    {
        PagesRequested++;
        if (PagesRequested == 1)
        {
            var page1 = new List<ProviderCandidate>();
            for (var i = 1; i <= 200; i++)
                page1.Add(new($"prov-dc-{i}", 1, 9000 - i, [], "California", "LA", "US"));
            return Task.FromResult(page1);
        }
        if (PagesRequested == 2)
            return Task.FromResult(new List<ProviderCandidate> { new("prov-home-2", 1, 5000, [], "Texas", "Austin", "US") });
        return Task.FromResult(new List<ProviderCandidate>());
    }
    public Task<ProxyEndpoint> CreateProxyAsync(string token, string? locationId, string? providerClientId, string description, bool proNativeResidentialLock = false, CancellationToken ct = default)
    {
        var n = Interlocked.Increment(ref _seq);
        return Task.FromResult(new ProxyEndpoint($"pc-{n}", "p.test", 7000 + n, null, $"t-{n}", null, null, description, providerClientId));
    }
    public Task RemoveClientAsync(string token, string clientId, CancellationToken ct = default) => Task.CompletedTask;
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
