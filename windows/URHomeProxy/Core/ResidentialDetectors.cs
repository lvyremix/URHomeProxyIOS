using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using URHomeProxy.Data;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public sealed record DetectorEvaluationResult(
    bool Passed,
    string Verdict, // qualified | dead | datacenter | country_mismatch | isp_mismatch | unstable | high_risk | blacklist | detector_failed
    string Reason,
    string? ExitIp,
    string? CountryCode,
    string? Region,
    string? City,
    string? Isp,
    string? Org,
    string? Asn,
    double LatencyMs,
    int PurityScore,
    bool IsResidential,
    bool? IsNative,
    string SingleExitProbes,
    ExitDiagnostics Diagnostics,
    Dictionary<string, StageOutcome> Stages,
    double? SpeedKbps = null);

public interface IResidentialAnalyzer
{
    Task<DetectorEvaluationResult> AnalyzeAsync(
        ProxyEndpoint proxy,
        HuntRequest criteria,
        bool runAllDiagnostics = false,
        Func<StageOutcome, Task>? onStage = null,
        CancellationToken ct = default);

    Task<(string? Ip, double LatencyMs)> QuickExitProbeAsync(ProxyEndpoint proxy, CancellationToken ct = default);

    Task<double?> MeasureDownloadSpeedAsync(ProxyEndpoint proxy, CancellationToken ct = default) =>
        Task.FromResult<double?>(null);
}

public sealed partial class ResidentialAnalyzer : IResidentialAnalyzer
{
    private const string BrowserUa =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly (string Host, string Path)[] EchoEndpoints =
    [
        ("api.ipify.org", "/"),
        ("ipinfo.io", "/ip"),
        ("ip.sb", "/"),
        ("ident.me", "/"),
        ("ifconfig.me", "/ip"),
    ];

    private static readonly HashSet<string> ScamalyticsBlacklists = new(StringComparer.OrdinalIgnoreCase)
    {
        "Firehol", "IP2ProxyLite", "IPsum", "Spamhaus", "X4Bnet"
    };

    private static readonly string[] CaptchaMarkers =
    [
        "captcha", "turnstile", "verify you are human", "please verify", "challenge-platform"
    ];

    private readonly IProxyProbe _probe;
    private readonly HttpClient _directHttp;

    public ResidentialAnalyzer(IProxyProbe? probe = null, HttpClient? directHttp = null)
    {
        _probe = probe ?? new ProxyTunnelProbe();
        _directHttp = directHttp ?? new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        })
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public async Task<(string? Ip, double LatencyMs)> QuickExitProbeAsync(ProxyEndpoint proxy, CancellationToken ct = default)
    {
        var resp = await _probe.HttpsGetViaProxyAsync(proxy, "api.ipify.org", "/", TimeSpan.FromSeconds(8), null, ct);
        if (resp.StatusCode != 200) return (null, resp.ElapsedMs);
        var ip = ExtractIp(resp.Body);
        return (ip, resp.ElapsedMs);
    }

    public async Task<double?> MeasureDownloadSpeedAsync(ProxyEndpoint proxy, CancellationToken ct = default)
    {
        var targets = new (string Host, string Path)[]
        {
            ("speed.cloudflare.com", "/__down?bytes=524288"),
            ("proof.ovh.net", "/files/1Mb.dat")
        };
        foreach (var (host, path) in targets)
        {
            try
            {
                var (status, bytesRead, secs) = await _probe.HttpsDownloadBenchmarkViaProxyAsync(
                    proxy, host, path, 524288, TimeSpan.FromSeconds(12), ct);
                if (status == 200 && bytesRead >= 16384)
                    return Math.Round((bytesRead / 1024.0) / Math.Max(0.05, secs), 1);
            }
            catch
            {
                // Try fallback benchmark host
            }
        }
        return null;
    }

    public async Task<DetectorEvaluationResult> AnalyzeAsync(
        ProxyEndpoint proxy,
        HuntRequest criteria,
        bool runAllDiagnostics = false,
        Func<StageOutcome, Task>? onStage = null,
        CancellationToken ct = default)
    {
        var stages = new Dictionary<string, StageOutcome>();
        async Task EmitAsync(StageOutcome o)
        {
            stages[o.Stage] = o;
            if (onStage is not null) await onStage(o);
        }

        // Stage 1: 5-probe concurrent Single-Exit Lock & Anti-Drift check
        var probeTasks = EchoEndpoints.Select(async ep =>
        {
            try
            {
                var r = await _probe.HttpsGetViaProxyAsync(proxy, ep.Host, ep.Path, TimeSpan.FromSeconds(9), null, ct);
                if (r.StatusCode != 200) return ((string?)null, 0.0);
                var ip = ExtractIp(r.Body);
                return (ip, r.ElapsedMs);
            }
            catch
            {
                return ((string?)null, 0.0);
            }
        });

        var probeResults = await Task.WhenAll(probeTasks);
        var succeeded = probeResults.Where(r => r.Item1 is not null).ToList();
        var uniqueIps = succeeded.Select(r => r.Item1!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var probesTag = $"{succeeded.Count}/{EchoEndpoints.Length}";
        var avgLatency = succeeded.Count > 0 ? succeeded.Average(r => r.Item2) : 0.0;

        string? lockedIp = uniqueIps.FirstOrDefault();

        if (succeeded.Count < 3)
        {
            await EmitAsync(new StageOutcome("single_exit", "fail", "dead",
                $"多探针连通不足 ({probesTag})",
                new() { ["succeeded"] = succeeded.Count, ["total"] = EchoEndpoints.Length, ["ips"] = uniqueIps }));

            if (!runAllDiagnostics || lockedIp is null)
                return BuildFail("dead", $"节点不可用或超时（仅 {probesTag} 个探针连通）", lockedIp, avgLatency, probesTag, stages);
        }
        else if (uniqueIps.Count > 1)
        {
            await EmitAsync(new StageOutcome("single_exit", "fail", "multi_exit",
                $"检测到出口漂移：{string.Join(" / ", uniqueIps)}",
                new() { ["succeeded"] = succeeded.Count, ["total"] = EchoEndpoints.Length, ["ips"] = uniqueIps }));

            if (!runAllDiagnostics)
                return BuildFail("unstable", $"多出口轮换漂移：{string.Join(" -> ", uniqueIps)}", lockedIp, avgLatency, probesTag, stages);
        }
        else
        {
            await EmitAsync(new StageOutcome("single_exit", "pass", null,
                $"单出口已锁定 {lockedIp} ({probesTag}, {avgLatency:F0}ms)",
                new() { ["ip"] = lockedIp, ["succeeded"] = succeeded.Count, ["total"] = EchoEndpoints.Length, ["latency_ms"] = Math.Round(avgLatency) }));
        }

        if (lockedIp is not null && IspCatalog.KnownDatacenterIps.Contains(lockedIp))
        {
            await EmitAsync(new StageOutcome("ipapi", "fail", "known_datacenter", $"命中已知机房 IP：{lockedIp}", new() { ["ip"] = lockedIp }));
            if (!runAllDiagnostics)
                return BuildFail("datacenter", $"命中已知机房 IP：{lockedIp}", lockedIp, avgLatency, probesTag, stages);
        }

        if (!runAllDiagnostics && criteria.LatencyMaxMs > 0 && avgLatency > criteria.LatencyMaxMs)
        {
            return BuildFail("unstable", $"延迟超标：{avgLatency:F0}ms（上限 {criteria.LatencyMaxMs}ms）", lockedIp, avgLatency, probesTag, stages);
        }

        // Stage 2: ip-api.com fast datacenter / country / ISP check
        var ipApi = await CheckIpApiAsync(lockedIp!, ct);
        string? countryCode = null, region = null, city = null, isp = null, org = null, asn = null;
        bool? ipApiHosting = null, ipApiProxy = null, ipApiMobile = null;

        if (ipApi.Status == "ok")
        {
            countryCode = ipApi.CountryCode;
            region = ipApi.Region;
            city = ipApi.City;
            isp = ipApi.Isp;
            org = ipApi.Org;
            asn = ipApi.Asn;
            ipApiHosting = ipApi.Hosting;
            ipApiProxy = ipApi.Proxy;
            ipApiMobile = ipApi.Mobile;

            var dcKw = IspCatalog.FindDatacenterKeyword(isp, org, asn);
            if (criteria.RequireResidential && ipApi.Hosting)
            {
                await EmitAsync(new StageOutcome("ipapi", "fail", "hosting", $"ip-api 判定为机房 (hosting=true) · {isp}", new() { ["isp"] = isp, ["hosting"] = true }));
                if (!runAllDiagnostics)
                    return BuildFail("datacenter", $"ip-api 判定机房 IP（{isp}）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (criteria.RequireResidential && dcKw is not null)
            {
                await EmitAsync(new StageOutcome("ipapi", "fail", "dc_keyword", $"运营商含机房关键词 [{dcKw}] · {isp}", new() { ["isp"] = isp, ["keyword"] = dcKw }));
                if (!runAllDiagnostics)
                    return BuildFail("datacenter", $"运营商含机房关键词：{dcKw}（{isp}）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (criteria.RequireNotProxy && ipApi.Proxy)
            {
                await EmitAsync(new StageOutcome("ipapi", "fail", "proxy", $"ip-api 标记为代理 IP · {isp}", new() { ["proxy"] = true }));
                if (!runAllDiagnostics)
                    return BuildFail("detector_failed", "ip-api 标记为代理（proxy=true）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (!string.IsNullOrWhiteSpace(criteria.CountryCode) &&
                     !string.IsNullOrWhiteSpace(countryCode) &&
                     !countryCode.Equals(criteria.CountryCode, StringComparison.OrdinalIgnoreCase))
            {
                await EmitAsync(new StageOutcome("ipapi", "fail", "country_mismatch", $"国家不符：{countryCode}（目标 {criteria.CountryCode}）", new() { ["country_code"] = countryCode }));
                if (!runAllDiagnostics)
                    return BuildFail("country_mismatch", $"国家不符：{countryCode}（要求 {criteria.CountryCode}）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (!IspCatalog.MatchesSelectedIsps(isp, org, asn, criteria.Isps, criteria.CountryCode))
            {
                await EmitAsync(new StageOutcome("ipapi", "fail", "isp_mismatch", $"运营商不符：{isp}", new() { ["isp"] = isp }));
                if (!runAllDiagnostics)
                    return BuildFail("isp_mismatch", $"运营商不符：{isp}", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else
            {
                await EmitAsync(new StageOutcome("ipapi", "pass", null,
                    $"{countryCode} · {city ?? region ?? "-"} · {isp ?? org ?? "-"}",
                    new() { ["country_code"] = countryCode, ["region"] = region, ["city"] = city, ["isp"] = isp, ["asn"] = asn, ["hosting"] = ipApi.Hosting, ["proxy"] = ipApi.Proxy }));
            }
        }
        else
        {
            // Fallback to ipwho.is when ip-api is rate-limited or unreachable
            var ipWho = await CheckIpWhoIsAsync(lockedIp!, ct);
            if (ipWho.Status == "ok")
            {
                countryCode = ipWho.CountryCode;
                region = ipWho.Region;
                city = ipWho.City;
                isp = ipWho.Isp;
                org = ipWho.Org;
                asn = ipWho.Asn;

                var dcKw = IspCatalog.FindDatacenterKeyword(isp, org, asn);
                if (criteria.RequireResidential && dcKw is not null)
                {
                    await EmitAsync(new StageOutcome("ipapi", "fail", "dc_keyword", $"ipwho.is 备援识别机房关键词 [{dcKw}] · {isp}", new() { ["isp"] = isp, ["keyword"] = dcKw, ["source"] = "ipwho.is" }));
                    if (!runAllDiagnostics)
                        return BuildFail("datacenter", $"运营商含机房关键词：{dcKw}（{isp}）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
                }
                else if (!string.IsNullOrWhiteSpace(criteria.CountryCode) &&
                         !string.IsNullOrWhiteSpace(countryCode) &&
                         !countryCode.Equals(criteria.CountryCode, StringComparison.OrdinalIgnoreCase))
                {
                    await EmitAsync(new StageOutcome("ipapi", "fail", "country_mismatch", $"ipwho.is 国家不符：{countryCode}（目标 {criteria.CountryCode}）", new() { ["country_code"] = countryCode, ["source"] = "ipwho.is" }));
                    if (!runAllDiagnostics)
                        return BuildFail("country_mismatch", $"国家不符：{countryCode}（要求 {criteria.CountryCode}）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
                }
                else if (!IspCatalog.MatchesSelectedIsps(isp, org, asn, criteria.Isps, criteria.CountryCode))
                {
                    await EmitAsync(new StageOutcome("ipapi", "fail", "isp_mismatch", $"ipwho.is 运营商不符：{isp}", new() { ["isp"] = isp, ["source"] = "ipwho.is" }));
                    if (!runAllDiagnostics)
                        return BuildFail("isp_mismatch", $"运营商不符：{isp}", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
                }
                else
                {
                    await EmitAsync(new StageOutcome("ipapi", "pass", "ipwho_fallback",
                        $"[ipwho.is 备援] {countryCode} · {city ?? region ?? "-"} · {isp ?? org ?? "-"}",
                        new() { ["country_code"] = countryCode, ["region"] = region, ["city"] = city, ["isp"] = isp, ["asn"] = asn, ["source"] = "ipwho.is" }));
                }
            }
            else
            {
                await EmitAsync(new StageOutcome("ipapi", "degraded", "unreachable", $"ip-api 与 ipwho.is 均暂时不可用：{ipApi.Error}", new()));
            }
        }

        // Stage 3: IPPure via proxy (authentic residential + native broadcast + fraudScore check)
        var ipPure = await CheckIpPureViaProxyAsync(proxy, ct);
        bool? ipPureRes = null, ipPureBroadcast = null;
        int? ipPureFraud = null;

        if (ipPure.Status == "ok")
        {
            ipPureRes = ipPure.IsResidential;
            ipPureBroadcast = ipPure.IsBroadcast;
            ipPureFraud = ipPure.FraudScore;
            countryCode ??= ipPure.CountryCode;
            isp ??= ipPure.AsOrg;
            asn ??= ipPure.Asn;
            city ??= ipPure.City;
            region ??= ipPure.Region;

            if (!string.IsNullOrEmpty(ipPure.Ip) && !ipPure.Ip.Equals(lockedIp, StringComparison.OrdinalIgnoreCase))
            {
                await EmitAsync(new StageOutcome("ippure", "fail", "exit_drift",
                    $"IPPure 返回 IP ({ipPure.Ip}) 与锁定出口 ({lockedIp}) 不一致",
                    new() { ["ip"] = ipPure.Ip }));
                if (!runAllDiagnostics)
                    return BuildFail("unstable", $"IPPure 检测期间发生出口漂移：{lockedIp} -> {ipPure.Ip}", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (criteria.RequireResidential && ipPure.IsResidential != true)
            {
                await EmitAsync(new StageOutcome("ippure", "fail", "not_residential",
                    $"IPPure 判定非家宽（风险分 {ipPure.FraudScore?.ToString() ?? "-"}）",
                    new() { ["is_residential"] = false, ["is_broadcast"] = ipPure.IsBroadcast, ["fraud_score"] = ipPure.FraudScore }));
                if (!runAllDiagnostics)
                    return BuildFail("datacenter", "IPPure 判定非住宅家宽 IP", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (criteria.RequireNative && ipPure.IsBroadcast == true)
            {
                await EmitAsync(new StageOutcome("ippure", "fail", "broadcast_ip",
                    $"IPPure 判定为广播 IP（非原生）",
                    new() { ["is_residential"] = ipPure.IsResidential, ["is_broadcast"] = true, ["fraud_score"] = ipPure.FraudScore }));
                if (!runAllDiagnostics)
                    return BuildFail("detector_failed", "IPPure 判定为广播 IP（需要原生 IP）", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (!string.IsNullOrWhiteSpace(criteria.CountryCode) &&
                     !string.IsNullOrWhiteSpace(ipPure.CountryCode) &&
                     !ipPure.CountryCode.Equals(criteria.CountryCode, StringComparison.OrdinalIgnoreCase))
            {
                await EmitAsync(new StageOutcome("ippure", "fail", "country_mismatch",
                    $"IPPure 国家不符：{ipPure.CountryCode}（要求 {criteria.CountryCode}）",
                    new() { ["country_code"] = ipPure.CountryCode }));
                if (!runAllDiagnostics)
                    return BuildFail("country_mismatch", $"IPPure 国家不符：{ipPure.CountryCode}", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else if (ipPure.FraudScore.HasValue && ipPure.FraudScore.Value > criteria.FraudMax)
            {
                await EmitAsync(new StageOutcome("ippure", "fail", "high_risk",
                    $"IPPure 风险分 {ipPure.FraudScore} 超标（要求 ≤{criteria.FraudMax}）",
                    new() { ["fraud_score"] = ipPure.FraudScore }));
                if (!runAllDiagnostics)
                    return BuildFail("high_risk", $"IPPure 风险分 {ipPure.FraudScore} > {criteria.FraudMax}", lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            else
            {
                var nativeTag = ipPure.IsBroadcast == false ? "原生" : (ipPure.IsBroadcast == true ? "广播" : "未知");
                await EmitAsync(new StageOutcome("ippure", "pass", null,
                    $"家宽 ✓ · {nativeTag} · 风险分 {ipPure.FraudScore?.ToString() ?? "-"}",
                    new() { ["is_residential"] = ipPure.IsResidential, ["is_broadcast"] = ipPure.IsBroadcast, ["fraud_score"] = ipPure.FraudScore }));
            }
        }
        else
        {
            await EmitAsync(new StageOutcome("ippure", "degraded", "unreachable", $"IPPure 请求失败（已降级继续）：{ipPure.Error}", new()));
        }

        // Stage 4: Direct concurrent enrichment & secondary validation (proxycheck.io + Scamalytics + RDAP)
        var pcTask = CheckProxyCheckAsync(lockedIp!, criteria.ProxyCheckApiKey, ct);
        var scamTask = CheckScamalyticsAsync(lockedIp!, ct);
        var rdapTask = CheckRdapAsync(lockedIp!, ct);
        await Task.WhenAll(pcTask, scamTask, rdapTask);

        var pc = pcTask.Result;
        var scam = scamTask.Result;
        var rdap = rdapTask.Result;

        var failures = new List<(string Verdict, string Reason)>();

        if (pc.Status == "ok")
        {
            isp ??= pc.Provider;
            var isPcResidential =
                string.Equals(pc.Type, "Residential", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pc.Type, "Wireless", StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(pc.Type, "Business", StringComparison.OrdinalIgnoreCase) && IspCatalog.IsAllowedHomeBusinessIsp(pc.Provider ?? isp));

            if (criteria.RequireNotProxy && string.Equals(pc.ProxyFlag, "yes", StringComparison.OrdinalIgnoreCase))
            {
                await EmitAsync(new StageOutcome("proxycheck", "fail", "proxy_detected", $"proxycheck 识别为代理 ({pc.Type})", new() { ["type"] = pc.Type, ["proxy"] = pc.ProxyFlag, ["risk"] = pc.Risk }));
                failures.Add(("detector_failed", "proxycheck.io 识别为代理"));
            }
            else if (criteria.RequireResidential && !isPcResidential)
            {
                await EmitAsync(new StageOutcome("proxycheck", "fail", "non_residential", $"proxycheck 类型非家宽：{pc.Type}", new() { ["type"] = pc.Type, ["risk"] = pc.Risk }));
                failures.Add(("datacenter", $"proxycheck.io 判定类型非家宽（{pc.Type}）"));
            }
            else if (pc.Risk.HasValue && pc.Risk.Value > Math.Max(criteria.FraudMax, 33))
            {
                await EmitAsync(new StageOutcome("proxycheck", "fail", "high_risk", $"proxycheck 风险分 {pc.Risk} 偏高", new() { ["type"] = pc.Type, ["risk"] = pc.Risk }));
                failures.Add(("high_risk", $"proxycheck.io 风险分 {pc.Risk} 超标"));
            }
            else
            {
                await EmitAsync(new StageOutcome("proxycheck", "pass", null,
                    $"{pc.Type ?? "Residential"} · 代理={pc.ProxyFlag ?? "no"} · 风险={pc.Risk?.ToString() ?? "0"}",
                    new() { ["type"] = pc.Type, ["proxy"] = pc.ProxyFlag, ["risk"] = pc.Risk }));
            }
        }
        else
        {
            await EmitAsync(new StageOutcome("proxycheck", "degraded", "rate_limited_or_error", $"proxycheck 优雅降级：{pc.Error}", new()));
        }

        if (scam.Status == "ok")
        {
            if (criteria.RequireCleanBlacklist && scam.Blacklists.Length > 0)
            {
                await EmitAsync(new StageOutcome("scamalytics", "fail", "blacklist", $"Scamalytics 命中黑名单：{string.Join(",", scam.Blacklists)}", new() { ["score"] = scam.Score, ["blacklists"] = scam.Blacklists }));
                failures.Add(("blacklist", $"Scamalytics 命中黑名单：{string.Join(", ", scam.Blacklists)}"));
            }
            else if (criteria.RequireResidential && scam.IsServer)
            {
                await EmitAsync(new StageOutcome("scamalytics", "fail", "server", $"Scamalytics 标记为机房 Server", new() { ["score"] = scam.Score, ["is_server"] = true }));
                failures.Add(("datacenter", "Scamalytics 标记为 Server（机房）"));
            }
            else if (scam.Score.HasValue && scam.Score.Value > criteria.FraudMax)
            {
                await EmitAsync(new StageOutcome("scamalytics", "fail", "high_risk", $"Scamalytics 风险分 {scam.Score} > {criteria.FraudMax}", new() { ["score"] = scam.Score }));
                failures.Add(("high_risk", $"Scamalytics 风险分 {scam.Score} > {criteria.FraudMax}"));
            }
            else
            {
                await EmitAsync(new StageOutcome("scamalytics", "pass", null,
                    $"风险分 {scam.Score?.ToString() ?? "-"} · 黑名单干净",
                    new() { ["score"] = scam.Score, ["blacklists"] = scam.Blacklists }));
            }
        }
        else
        {
            await EmitAsync(new StageOutcome("scamalytics", "info", "skipped", $"Scamalytics 跳过：{scam.Error}", new()));
        }

        if (rdap.Status == "ok")
        {
            await EmitAsync(new StageOutcome("rdap", "info", null,
                $"RIR={rdap.Port43} · {rdap.NetworkName ?? "-"}",
                new() { ["port43"] = rdap.Port43, ["name"] = rdap.NetworkName, ["country"] = rdap.Country }));
        }
        else
        {
            await EmitAsync(new StageOutcome("rdap", "info", "skipped", $"RDAP 跳过：{rdap.Error}", new()));
        }

        var diagnostics = new ExitDiagnostics(
            ipApiHosting, ipApiProxy, ipApiMobile,
            ipPureRes, ipPureBroadcast, ipPureFraud,
            pc.Type, pc.ProxyFlag, pc.Risk,
            scam.Score, scam.Blacklists, scam.IsServer,
            rdap.Port43, rdap.NetworkName);

        var risks = new[] { ipPureFraud, pc.Risk, scam.Score }.Where(x => x.HasValue).Select(x => x!.Value).ToList();
        var maxRisk = risks.Count > 0 ? risks.Max() : 0;
        var purityScore = Math.Clamp(100 - maxRisk, 0, 100);

        var hardStageFailed = stages.Values.Any(s => s.Status == "fail");
        if (failures.Count > 0 || hardStageFailed)
        {
            var top = failures.FirstOrDefault();
            var verdict = string.IsNullOrEmpty(top.Verdict) ? "detector_failed" : top.Verdict;
            var reason = string.IsNullOrEmpty(top.Reason)
                ? string.Join("；", stages.Values.Where(s => s.Status == "fail").Select(s => s.Summary))
                : string.Join("；", failures.Select(f => f.Reason));

            return new DetectorEvaluationResult(
                false, verdict, reason, lockedIp, countryCode, region, city, isp, org, asn,
                avgLatency, purityScore, ipPureRes == true && ipApiHosting != true, ipPureBroadcast.HasValue ? !ipPureBroadcast.Value : null,
                probesTag, diagnostics, stages);
        }

        var isResidential = ipPureRes == true ||
                            (pc.Status == "ok" && (
                                string.Equals(pc.Type, "Residential", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(pc.Type, "Wireless", StringComparison.OrdinalIgnoreCase) ||
                                (string.Equals(pc.Type, "Business", StringComparison.OrdinalIgnoreCase) && IspCatalog.IsAllowedHomeBusinessIsp(pc.Provider ?? isp)))) ||
                            (ipApi.Status == "ok" && !ipApi.Hosting && !ipApi.Proxy);

        var hasAnyResidentialDetectorOk = ipPure.Status == "ok" || pc.Status == "ok" || ipApi.Status == "ok";
        if (criteria.RequireResidential && !hasAnyResidentialDetectorOk)
        {
            await EmitAsync(new StageOutcome("consensus", "fail", "all_detectors_failed",
                "所有住宅属性检测源（ip-api / IPPure / proxycheck）均失败或超时，拒绝盲目放行", new()));
            return BuildFail("detector_failed", "所有住宅检测源均请求超时或受限，已拦截避免误放行机房 IP",
                lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
        }

        // Strict measurement discipline: if IPPure/proxycheck both failed, ip-api alone cannot override empty ISP
        if (criteria.RequireResidential && ipPure.Status != "ok" && pc.Status != "ok" && !isResidential)
        {
            return BuildFail("detector_failed", "缺少有效住宅属性证据，拒绝放行",
                lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
        }

        // Optional Stage 5: Real download throughput gate
        double? speedKbps = null;
        if (!runAllDiagnostics && criteria.MinSpeedKbps > 0)
        {
            speedKbps = await MeasureDownloadSpeedAsync(proxy, ct);
            if (!speedKbps.HasValue || speedKbps.Value < criteria.MinSpeedKbps)
            {
                var got = speedKbps.HasValue ? $"{speedKbps.Value:F0} KB/s" : "测速失败";
                await EmitAsync(new StageOutcome("speed", "fail", "too_slow",
                    $"实测下载速率未达标：{got}（要求 ≥{criteria.MinSpeedKbps} KB/s）",
                    new() { ["speed_kbps"] = speedKbps, ["min_speed_kbps"] = criteria.MinSpeedKbps }));
                return BuildFail("unstable", $"下载速率过慢：{got}（要求 ≥{criteria.MinSpeedKbps} KB/s）",
                    lockedIp, avgLatency, probesTag, stages, countryCode, region, city, isp, org, asn);
            }
            await EmitAsync(new StageOutcome("speed", "pass", null,
                $"实测下载速率 {speedKbps.Value:F0} KB/s ✓",
                new() { ["speed_kbps"] = speedKbps }));
        }

        bool? isNative = ipPureBroadcast.HasValue ? !ipPureBroadcast.Value : null;

        return new DetectorEvaluationResult(
            true, "qualified", "全部家宽与纯净度检测通过",
            lockedIp, countryCode ?? criteria.CountryCode, region, city, isp, org, asn,
            avgLatency, purityScore, isResidential, isNative,
            probesTag, diagnostics, stages, speedKbps);
    }

    private static DetectorEvaluationResult BuildFail(
        string verdict, string reason, string? ip, double latencyMs, string probesTag,
        Dictionary<string, StageOutcome> stages,
        string? cc = null, string? region = null, string? city = null, string? isp = null, string? org = null, string? asn = null) =>
        new(false, verdict, reason, ip, cc, region, city, isp, org, asn, latencyMs, 0, false, null, probesTag,
            new ExitDiagnostics(null, null, null, null, null, null, null, null, null, null, [], null, null, null),
            stages);

    private sealed record IpApiResult(string Status, string? Error, string? CountryCode, string? Region, string? City, string? Isp, string? Org, string? Asn, bool Hosting, bool Proxy, bool Mobile);
    private sealed record IpWhoIsResult(string Status, string? Error, string? CountryCode, string? Region, string? City, string? Isp, string? Org, string? Asn);
    private sealed record IpPureResult(string Status, string? Error, string? Ip, bool? IsResidential, bool? IsBroadcast, int? FraudScore, string? CountryCode, string? AsOrg, string? Asn, string? City, string? Region);
    private sealed record ProxyCheckResult(string Status, string? Error, string? ProxyFlag, string? Type, int? Risk, string? Provider);
    private sealed record ScamalyticsResult(string Status, string? Error, int? Score, string[] Blacklists, bool IsServer);
    private sealed record RdapResult(string Status, string? Error, string? Port43, string? NetworkName, string? Country);

    private async Task<IpApiResult> CheckIpApiAsync(string ip, CancellationToken ct)
    {
        try
        {
            var url = $"http://ip-api.com/json/{Uri.EscapeDataString(ip)}?fields=status,message,countryCode,regionName,city,isp,org,as,hosting,proxy,mobile";
            var text = await _directHttp.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (!string.Equals(GetStr(root, "status"), "success", StringComparison.OrdinalIgnoreCase))
                return new("error", GetStr(root, "message") ?? "ip-api failed", null, null, null, null, null, null, false, false, false);

            return new("ok", null,
                GetStr(root, "countryCode")?.ToUpperInvariant(),
                GetStr(root, "regionName"),
                GetStr(root, "city"),
                GetStr(root, "isp"),
                GetStr(root, "org"),
                GetStr(root, "as"),
                GetBool(root, "hosting") == true,
                GetBool(root, "proxy") == true,
                GetBool(root, "mobile") == true);
        }
        catch (Exception ex)
        {
            return new("error", ex.Message, null, null, null, null, null, null, false, false, false);
        }
    }

    private async Task<IpWhoIsResult> CheckIpWhoIsAsync(string ip, CancellationToken ct)
    {
        try
        {
            var text = await _directHttp.GetStringAsync($"https://ipwho.is/{Uri.EscapeDataString(ip)}", ct);
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.TryGetProperty("success", out var suc) && suc.ValueKind == JsonValueKind.False)
                return new("error", GetStr(root, "message") ?? "ipwho.is failed", null, null, null, null, null, null);

            string? isp = null, org = null, asn = null;
            if (root.TryGetProperty("connection", out var conn) && conn.ValueKind == JsonValueKind.Object)
            {
                isp = GetStr(conn, "isp");
                org = GetStr(conn, "org");
                var asnNum = conn.TryGetProperty("asn", out var ap) ? ap.ToString() : null;
                if (!string.IsNullOrEmpty(asnNum))
                    asn = asnNum.All(char.IsDigit) ? "AS" + asnNum : asnNum;
            }

            return new("ok", null,
                GetStr(root, "country_code")?.ToUpperInvariant(),
                GetStr(root, "region"),
                GetStr(root, "city"),
                isp, org, asn);
        }
        catch (Exception ex)
        {
            return new("error", ex.Message, null, null, null, null, null, null);
        }
    }

    private async Task<IpPureResult> CheckIpPureViaProxyAsync(ProxyEndpoint proxy, CancellationToken ct)
    {
        try
        {
            var resp = await _probe.HttpsGetViaProxyAsync(
                proxy, "my.ippure.com", "/v1/info", TimeSpan.FromSeconds(12),
                new() { ["Accept"] = "application/json" }, ct);

            if (resp.StatusCode != 200)
                return new("error", $"HTTP {resp.StatusCode}", null, null, null, null, null, null, null, null, null);

            using var doc = JsonDocument.Parse(resp.Body);
            var root = doc.RootElement;
            var asnVal = root.TryGetProperty("asn", out var asnProp) ? asnProp.ToString() : null;
            if (!string.IsNullOrEmpty(asnVal) && asnVal.All(char.IsDigit)) asnVal = "AS" + asnVal;

            return new("ok", null,
                GetStr(root, "ip"),
                GetBool(root, "isResidential"),
                GetBool(root, "isBroadcast"),
                GetInt(root, "fraudScore"),
                GetStr(root, "countryCode")?.ToUpperInvariant(),
                GetStr(root, "asOrganization") ?? GetStr(root, "org"),
                asnVal,
                GetStr(root, "city"),
                GetStr(root, "region") ?? GetStr(root, "regionName"));
        }
        catch (Exception ex)
        {
            return new("error", ex.Message, null, null, null, null, null, null, null, null, null);
        }
    }

    private async Task<ProxyCheckResult> CheckProxyCheckAsync(string ip, string? apiKey, CancellationToken ct)
    {
        try
        {
            var url = $"https://proxycheck.io/v2/{Uri.EscapeDataString(ip)}?vpn=1&asn=1&risk=1";
            if (!string.IsNullOrWhiteSpace(apiKey))
                url += $"&key={Uri.EscapeDataString(apiKey.Trim())}";

            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            using var resp = await _directHttp.SendAsync(req, ct);
            if ((int)resp.StatusCode == 429)
                return new("error", "每日免费额度受限 (HTTP 429)", null, null, null, null);
            if (!resp.IsSuccessStatusCode)
                return new("error", $"HTTP {(int)resp.StatusCode}", null, null, null, null);

            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var status = GetStr(root, "status");
            if (string.Equals(status, "denied", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(status, "error", StringComparison.OrdinalIgnoreCase))
                return new("error", $"API {status}", null, null, null, null);

            if (!root.TryGetProperty(ip, out var entry) || entry.ValueKind != JsonValueKind.Object)
                return new("error", "missing ip record", null, null, null, null);

            return new("ok", null,
                GetStr(entry, "proxy")?.ToLowerInvariant(),
                GetStr(entry, "type"),
                GetInt(entry, "risk"),
                GetStr(entry, "provider"));
        }
        catch (Exception ex)
        {
            return new("error", ex.Message, null, null, null, null);
        }
    }

    private async Task<ScamalyticsResult> CheckScamalyticsAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, $"https://scamalytics.com/ip/{Uri.EscapeDataString(ip)}");
            req.Headers.TryAddWithoutValidation("User-Agent", BrowserUa);
            req.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml");
            using var resp = await _directHttp.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return new("error", $"HTTP {(int)resp.StatusCode}", null, [], false);

            var html = await resp.Content.ReadAsStringAsync(ct);
            var lower = html.ToLowerInvariant();
            if (CaptchaMarkers.Any(m => lower.Contains(m, StringComparison.Ordinal)))
                return new("error", "遇到验证页，已自动跳过", null, [], false);

            int? score = null;
            var scoreMatch = FraudScoreRegex().Match(html);
            if (scoreMatch.Success && int.TryParse(scoreMatch.Groups[1].Value, out var s1))
                score = s1;
            else
            {
                var jsonScore = JsonScoreRegex().Match(html);
                if (jsonScore.Success && int.TryParse(jsonScore.Groups[1].Value, out var s2))
                    score = s2;
            }

            var riskYes = RiskYesRegex().Matches(html).Select(m => m.Groups[1].Value.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var hits = riskYes.Where(r => ScamalyticsBlacklists.Contains(r)).OrderBy(x => x).ToArray();
            var isServer = riskYes.Contains("Server");
            return new("ok", null, score, hits, isServer);
        }
        catch (Exception ex)
        {
            return new("error", ex.Message, null, [], false);
        }
    }

    private async Task<RdapResult> CheckRdapAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var resp = await _directHttp.GetAsync($"https://rdap.arin.net/registry/ip/{Uri.EscapeDataString(ip)}", ct);
            if (!resp.IsSuccessStatusCode)
                return new("error", $"HTTP {(int)resp.StatusCode}", null, null, null);
            var body = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var port43 = GetStr(root, "port43");
            if (string.IsNullOrEmpty(port43))
                return new("error", "missing port43", null, null, null);

            return new("ok", null, port43, GetStr(root, "name"), GetStr(root, "country")?.ToUpperInvariant());
        }
        catch (Exception ex)
        {
            return new("error", ex.Message, null, null, null);
        }
    }

    public static string? ExtractIp(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var line in text.Split('\n'))
        {
            var cand = line.Trim();
            if (IPAddress.TryParse(cand, out var addr) &&
                addr.AddressFamily is System.Net.Sockets.AddressFamily.InterNetwork or System.Net.Sockets.AddressFamily.InterNetworkV6)
                return addr.ToString();
        }
        return null;
    }

    private static string? GetStr(JsonElement el, string name) =>
        el.ValueKind == JsonValueKind.Object && el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(p.GetString()) ? null : p.GetString()!.Trim())
            : null;

    private static bool? GetBool(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.True) return true;
        if (p.ValueKind == JsonValueKind.False) return false;
        if (p.ValueKind == JsonValueKind.String && bool.TryParse(p.GetString(), out var b)) return b;
        return null;
    }

    private static int? GetInt(JsonElement el, string name)
    {
        if (el.ValueKind != JsonValueKind.Object || !el.TryGetProperty(name, out var p)) return null;
        if (p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n)) return n;
        if (p.ValueKind == JsonValueKind.String && int.TryParse(p.GetString(), out var ns)) return ns;
        return null;
    }

    [GeneratedRegex(@"Fraud Score:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex FraudScoreRegex();

    [GeneratedRegex(@"""score""\s*:\s*""?(\d+)""?", RegexOptions.IgnoreCase)]
    private static partial Regex JsonScoreRegex();

    [GeneratedRegex(@"<th>([^<]+)</th>\s*<td><div class=""risk yes"">", RegexOptions.IgnoreCase)]
    private static partial Regex RiskYesRegex();
}
