import Foundation

public struct ScreeningReport: Sendable {
    public let passed: Bool
    public let verdict: String
    public let reason: String
    public let ip: String?
    public let countryCode: String?
    public let region: String?
    public let city: String?
    public let isp: String?
    public let asn: String?
    public let latencyMs: Double
    public let purityScore: Int
    public let isResidential: Bool
    public let isNative: Bool?
    public let singleExitProbes: String
    public let diagnostics: ExitDiagnostics
    public let speedKbps: Double?

    public init(
        passed: Bool, verdict: String, reason: String, ip: String?,
        countryCode: String?, region: String?, city: String?, isp: String?,
        asn: String?, latencyMs: Double, purityScore: Int, isResidential: Bool,
        isNative: Bool?, singleExitProbes: String, diagnostics: ExitDiagnostics,
        speedKbps: Double? = nil
    ) {
        self.passed = passed
        self.verdict = verdict
        self.reason = reason
        self.ip = ip
        self.countryCode = countryCode
        self.region = region
        self.city = city
        self.isp = isp
        self.asn = asn
        self.latencyMs = latencyMs
        self.purityScore = purityScore
        self.isResidential = isResidential
        self.isNative = isNative
        self.singleExitProbes = singleExitProbes
        self.diagnostics = diagnostics
        self.speedKbps = speedKbps
    }
}

public actor ResidentialScreener {
    private static let echoHosts: [(host: String, path: String)] = [
        ("api.ipify.org", "/"),
        ("ipinfo.io", "/ip"),
        ("ip.sb", "/"),
        ("ident.me", "/"),
        ("ifconfig.me", "/ip")
    ]

    private let directSession: URLSession

    public init() {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 12
        self.directSession = URLSession(configuration: cfg)
    }

    public func quickExitIp(proxy: ProxyEndpoint) async -> String? {
        guard let res = try? await ProxyTunnelProbe.httpsGetViaProxy(
            proxy: proxy, targetHost: "api.ipify.org", path: "/", timeoutSeconds: 8
        ), res.statusCode == 200 else { return nil }
        return Self.extractIp(res.body)
    }

    public func measureSpeed(proxy: ProxyEndpoint) async -> Double? {
        guard let bridge = try? await LocalProxyBridge.start(upstream: proxy) else { return nil }
        let session = bridge.makeURLSession(timeoutSeconds: 12.0)
        defer {
            session.invalidateAndCancel()
            bridge.stop()
        }
        return await ProxyTunnelProbe.httpsDownloadBenchmark(via: session)
    }

    public func checkUnlocks(proxy: ProxyEndpoint) async -> [UnlockCheckItem] {
        guard let bridge = try? await LocalProxyBridge.start(upstream: proxy) else {
            return []
        }
        let session = bridge.makeURLSession(timeoutSeconds: 10.0)
        defer {
            session.invalidateAndCancel()
            bridge.stop()
        }

        let blockedAi: Set<String> = ["CN", "HK", "MO", "RU", "BY", "KP", "IR", "SY", "CU"]
        let uaHeaders = [
            "User-Agent": "Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1",
            "Accept-Language": "en-US,en;q=0.9"
        ]

        async let gptTask = Self.probeChatGpt(via: session, uaHeaders: uaHeaders, blockedAi: blockedAi)
        async let claudeTask = Self.probeClaude(via: session, uaHeaders: uaHeaders, blockedAi: blockedAi)
        async let netflixTask = Self.probeNetflix(via: session, uaHeaders: uaHeaders)
        async let tiktokTask = Self.probeTikTok(via: session, uaHeaders: uaHeaders)
        async let ytTask = Self.probeYouTube(via: session, uaHeaders: uaHeaders)
        async let cfTask = Self.probeCloudflare(via: session)

        return await [gptTask, claudeTask, netflixTask, tiktokTask, ytTask, cfTask]
    }

    private static func parseTrace(_ body: String, key: String) -> String? {
        let prefix = "\(key)="
        for raw in body.split(separator: "\n") {
            let line = raw.trimmingCharacters(in: .whitespacesAndNewlines)
            if line.lowercased().hasPrefix(prefix.lowercased()) {
                let val = String(line.dropFirst(prefix.count)).trimmingCharacters(in: .whitespacesAndNewlines)
                return val.isEmpty ? nil : val
            }
        }
        return nil
    }

    private static func firstCapture(_ text: String, pattern: String) -> String? {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: [.caseInsensitive]) else { return nil }
        let range = NSRange(text.startIndex..<text.endIndex, in: text)
        guard let match = regex.firstMatch(in: text, range: range),
              match.numberOfRanges >= 2,
              let capRange = Range(match.range(at: 1), in: text) else {
            return nil
        }
        return String(text[capRange]).uppercased()
    }

    private static func probeChatGpt(via session: URLSession, uaHeaders: [String: String], blockedAi: Set<String>) async -> UnlockCheckItem {
        let trace = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "chatgpt.com", path: "/cdn-cgi/trace")
        let api = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "ios.chat.openai.com", path: "/public-api/mobile/server_status/v1", extraHeaders: uaHeaders)
        let loc = trace.flatMap { parseTrace($0.body, key: "loc")?.uppercased() }
        let ms = (api ?? trace)?.elapsedMs ?? 0
        if let loc, blockedAi.contains(loc) {
            return UnlockCheckItem(service: "ChatGPT", status: "blocked", region: loc, summary: "不支持地区 (\(loc))", latencyMs: ms)
        }
        if let api {
            if api.statusCode == 403 || api.statusCode == 451 {
                return UnlockCheckItem(service: "ChatGPT", status: "blocked", region: loc, summary: "访问被拦截 (\(api.statusCode))", latencyMs: ms)
            }
            if api.statusCode == 200 {
                if api.body.lowercased().contains("unsupported_country") {
                    return UnlockCheckItem(service: "ChatGPT", status: "blocked", region: loc, summary: "不支持地区", latencyMs: ms)
                }
                return UnlockCheckItem(service: "ChatGPT", status: "unlocked", region: loc, summary: loc.map { "完整解锁 (\($0))" } ?? "完整解锁", latencyMs: ms)
            }
        }
        if let trace, trace.statusCode == 200, let loc {
            return UnlockCheckItem(service: "ChatGPT", status: "unlocked", region: loc, summary: "可用 (\(loc))", latencyMs: ms)
        }
        return UnlockCheckItem(service: "ChatGPT", status: "unknown", region: loc, summary: "状态未知", latencyMs: ms)
    }

    private static func probeClaude(via session: URLSession, uaHeaders: [String: String], blockedAi: Set<String>) async -> UnlockCheckItem {
        let trace = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "claude.ai", path: "/cdn-cgi/trace")
        let login = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "claude.ai", path: "/login", extraHeaders: uaHeaders)
        let loc = trace.flatMap { parseTrace($0.body, key: "loc")?.uppercased() }
        let ms = (login ?? trace)?.elapsedMs ?? 0
        if let loc, blockedAi.contains(loc) {
            return UnlockCheckItem(service: "Claude", status: "blocked", region: loc, summary: "不支持地区 (\(loc))", latencyMs: ms)
        }
        if let login {
            if login.statusCode == 403 || login.statusCode == 451 {
                return UnlockCheckItem(service: "Claude", status: "blocked", region: loc, summary: "访问受限 (\(login.statusCode))", latencyMs: ms)
            }
            let lower = login.body.lowercased()
            if lower.contains("app-unavailable-in-region") || lower.contains("unavailable in your region") {
                return UnlockCheckItem(service: "Claude", status: "blocked", region: loc, summary: "不支持地区", latencyMs: ms)
            }
            if (200..<400).contains(login.statusCode) {
                return UnlockCheckItem(service: "Claude", status: "unlocked", region: loc, summary: loc.map { "完整解锁 (\($0))" } ?? "完整解锁", latencyMs: ms)
            }
        }
        if let trace, trace.statusCode == 200, let loc {
            return UnlockCheckItem(service: "Claude", status: "unlocked", region: loc, summary: "可用 (\(loc))", latencyMs: ms)
        }
        return UnlockCheckItem(service: "Claude", status: "unknown", region: loc, summary: "状态未知", latencyMs: ms)
    }

    private static func probeNetflix(via session: URLSession, uaHeaders: [String: String]) async -> UnlockCheckItem {
        guard let nonOrig = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "www.netflix.com", path: "/title/81280792", extraHeaders: uaHeaders) else {
            return UnlockCheckItem(service: "Netflix", status: "unknown", region: nil, summary: "超时", latencyMs: 0)
        }
        var region = firstCapture(nonOrig.body, pattern: #""country"\s*:\s*"([A-Za-z]{2})""#)
        if nonOrig.statusCode == 200 {
            return UnlockCheckItem(service: "Netflix", status: "unlocked", region: region, summary: region.map { "完整解锁 (\($0))" } ?? "完整解锁", latencyMs: nonOrig.elapsedMs)
        }
        if nonOrig.statusCode == 404 || nonOrig.statusCode == 403 {
            if let orig = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "www.netflix.com", path: "/title/80018499", extraHeaders: uaHeaders) {
                region = region ?? firstCapture(orig.body, pattern: #""country"\s*:\s*"([A-Za-z]{2})""#)
                if orig.statusCode == 200 {
                    return UnlockCheckItem(service: "Netflix", status: "originals_only", region: region, summary: region.map { "仅自制剧 (\($0))" } ?? "仅自制剧", latencyMs: orig.elapsedMs)
                }
            }
            return UnlockCheckItem(service: "Netflix", status: "blocked", region: region, summary: "未解锁", latencyMs: nonOrig.elapsedMs)
        }
        return UnlockCheckItem(service: "Netflix", status: "unknown", region: region, summary: "HTTP \(nonOrig.statusCode)", latencyMs: nonOrig.elapsedMs)
    }

    private static func probeTikTok(via session: URLSession, uaHeaders: [String: String]) async -> UnlockCheckItem {
        guard let res = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "www.tiktok.com", path: "/", extraHeaders: uaHeaders) else {
            return UnlockCheckItem(service: "TikTok", status: "unknown", region: nil, summary: "超时", latencyMs: 0)
        }
        let region = firstCapture(res.body, pattern: #""region"\s*:\s*"([A-Za-z]{2})""#)
        if res.statusCode == 403 || region == "CN" || region == "HK" {
            return UnlockCheckItem(service: "TikTok", status: "blocked", region: region, summary: "地区受限", latencyMs: res.elapsedMs)
        }
        if let region {
            return UnlockCheckItem(service: "TikTok", status: "unlocked", region: region, summary: "解锁 (\(region))", latencyMs: res.elapsedMs)
        }
        if res.statusCode == 200 {
            return UnlockCheckItem(service: "TikTok", status: "unlocked", region: nil, summary: "可访问", latencyMs: res.elapsedMs)
        }
        return UnlockCheckItem(service: "TikTok", status: "unknown", region: nil, summary: "HTTP \(res.statusCode)", latencyMs: res.elapsedMs)
    }

    private static func probeYouTube(via session: URLSession, uaHeaders: [String: String]) async -> UnlockCheckItem {
        guard let res = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "www.youtube.com", path: "/premium", extraHeaders: uaHeaders) else {
            return UnlockCheckItem(service: "YouTube", status: "unknown", region: nil, summary: "超时", latencyMs: 0)
        }
        let region = firstCapture(res.body, pattern: #""(?:countryCode|GL)"\s*:\s*"([A-Za-z]{2})""#)
        if res.body.lowercased().contains("youtube premium is not available") {
            return UnlockCheckItem(service: "YouTube", status: "blocked", region: region, summary: "Premium 不可用", latencyMs: res.elapsedMs)
        }
        if res.statusCode == 200 {
            return UnlockCheckItem(service: "YouTube", status: "unlocked", region: region, summary: region.map { "Premium 可用 (\($0))" } ?? "Premium 可用", latencyMs: res.elapsedMs)
        }
        return UnlockCheckItem(service: "YouTube", status: "unknown", region: region, summary: "HTTP \(res.statusCode)", latencyMs: res.elapsedMs)
    }

    private static func probeCloudflare(via session: URLSession) async -> UnlockCheckItem {
        guard let res = try? await ProxyTunnelProbe.httpsGet(via: session, targetHost: "www.cloudflare.com", path: "/cdn-cgi/trace"), res.statusCode == 200 else {
            return UnlockCheckItem(service: "Cloudflare", status: "unknown", region: nil, summary: "超时", latencyMs: 0)
        }
        let loc = parseTrace(res.body, key: "loc")?.uppercased()
        let colo = parseTrace(res.body, key: "colo")?.uppercased()
        let parts = [loc, colo].compactMap { $0 }
        return UnlockCheckItem(service: "Cloudflare", status: "unlocked", region: loc, summary: parts.isEmpty ? "可达" : parts.joined(separator: " · "), latencyMs: res.elapsedMs)
    }

    public func analyze(
        proxy: ProxyEndpoint,
        config: HuntConfig,
        runAllDiagnostics: Bool = false,
        onStage: (@Sendable (StageOutcome) -> Void)? = nil
    ) async -> ScreeningReport {
        // Reuse a single race-free local auth bridge for all proxied probes in this candidate run
        let bridge: LocalProxyBridge
        do {
            bridge = try await LocalProxyBridge.start(upstream: proxy)
        } catch {
            onStage?(StageOutcome(stage: "single_exit", status: "fail", summary: "启动本地探测桥失败：\(error.localizedDescription)"))
            return failReport(verdict: "bridge_error", reason: "本地探测桥异常：\(error.localizedDescription)", ip: nil, ms: 0, probes: "0/5")
        }
        let proxiedSession = bridge.makeURLSession(timeoutSeconds: 9.0)
        defer {
            proxiedSession.invalidateAndCancel()
            bridge.stop()
        }

        // Stage 1: 5-probe concurrent Single-Exit Lock & anti-drift check
        var probeHits: [(ip: String, ms: Double)] = []
        await withTaskGroup(of: (String, Double)?.self) { group in
            for ep in Self.echoHosts {
                group.addTask {
                    guard let res = try? await ProxyTunnelProbe.httpsGet(
                        via: proxiedSession, targetHost: ep.host, path: ep.path
                    ), res.statusCode == 200, let ip = Self.extractIp(res.body) else {
                        return nil
                    }
                    return (ip, res.elapsedMs)
                }
            }
            for await item in group {
                if let item { probeHits.append(item) }
            }
        }

        let probesTag = "\(probeHits.count)/\(Self.echoHosts.count)"
        let uniqueIps = Array(Set(probeHits.map { $0.ip }))
        let avgMs = probeHits.isEmpty ? 0 : probeHits.map { $0.ms }.reduce(0, +) / Double(probeHits.count)

        guard probeHits.count >= 3, let lockedIp = uniqueIps.first else {
            onStage?(StageOutcome(stage: "single_exit", status: "fail", summary: "多探针连通不足 (\(probesTag))"))
            return failReport(verdict: "dead", reason: "节点不可用或超时 (\(probesTag))", ip: uniqueIps.first, ms: avgMs, probes: probesTag)
        }

        if uniqueIps.count > 1 {
            onStage?(StageOutcome(stage: "single_exit", status: "fail", summary: "出口漂移：\(uniqueIps.joined(separator: " / "))"))
            if !runAllDiagnostics {
                return failReport(verdict: "unstable", reason: "检测到多出口轮换漂移", ip: lockedIp, ms: avgMs, probes: probesTag)
            }
        } else {
            onStage?(StageOutcome(stage: "single_exit", status: "pass", summary: "单出口锁定 \(lockedIp) (\(probesTag), \(Int(avgMs))ms)"))
        }

        if !runAllDiagnostics && IspCatalog.knownDatacenterIps.contains(lockedIp) {
            return failReport(verdict: "datacenter", reason: "命中已知机房 IP：\(lockedIp)", ip: lockedIp, ms: avgMs, probes: probesTag)
        }

        if !runAllDiagnostics && config.latencyMaxMs > 0 && avgMs > Double(config.latencyMaxMs) {
            return failReport(verdict: "unstable", reason: "延迟超标：\(Int(avgMs))ms", ip: lockedIp, ms: avgMs, probes: probesTag)
        }

        // Stage 2: ip-api.com datacenter / country / ISP check
        let ipApi = await checkIpApi(ip: lockedIp)
        var countryCode = ipApi.countryCode
        var region = ipApi.region
        var city = ipApi.city
        var isp = ipApi.isp
        var asn = ipApi.asn

        var failures: [(String, String)] = []

        if ipApi.ok {
            if config.requireResidential && ipApi.hosting == true {
                onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "ip-api 判定为机房 (hosting=true)"))
                if !runAllDiagnostics { return failReport(verdict: "datacenter", reason: "ip-api 判定机房 IP (\(isp ?? ""))", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("datacenter", "ip-api 机房 IP"))
            } else if config.requireResidential, let kw = IspCatalog.findDatacenterKeyword(isp: isp, org: ipApi.org, asn: asn) {
                onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "含机房关键词 [\(kw)]"))
                if !runAllDiagnostics { return failReport(verdict: "datacenter", reason: "运营商含机房关键词：\(kw)", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("datacenter", "运营商含机房关键词：\(kw)"))
            } else if config.requireNotProxy && ipApi.proxy == true {
                onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "ip-api 识别为代理"))
                if !runAllDiagnostics { return failReport(verdict: "detector_failed", reason: "ip-api 标记 proxy=true", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("detector_failed", "ip-api 识别为代理"))
            } else if !config.countryCode.isEmpty, let cc = countryCode, cc.uppercased() != config.countryCode.uppercased() {
                onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "国家不符：\(cc) != \(config.countryCode)"))
                if !runAllDiagnostics { return failReport(verdict: "country_mismatch", reason: "国家不符：\(cc)", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("country_mismatch", "国家不符：\(cc)"))
            } else if !IspCatalog.matchesSelectedIsp(isp: isp, org: ipApi.org, asn: asn, selected: config.preferredIsp, countryCode: config.countryCode) {
                onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "运营商不符：\(isp ?? "-")"))
                if !runAllDiagnostics { return failReport(verdict: "isp_mismatch", reason: "运营商不符：\(isp ?? "-")", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("isp_mismatch", "运营商不符"))
            } else {
                onStage?(StageOutcome(stage: "ipapi", status: "pass", summary: "\(countryCode ?? "-") · \(city ?? region ?? "-") · \(isp ?? "-")"))
            }
        } else {
            let ipWho = await checkIpWhoIs(ip: lockedIp)
            if ipWho.ok {
                countryCode = ipWho.countryCode
                region = ipWho.region
                city = ipWho.city
                isp = ipWho.isp
                asn = ipWho.asn
                if config.requireResidential, let kw = IspCatalog.findDatacenterKeyword(isp: isp, org: ipWho.org, asn: asn) {
                    onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "ipwho.is 识别机房关键词 [\(kw)]"))
                    if !runAllDiagnostics { return failReport(verdict: "datacenter", reason: "运营商含机房关键词：\(kw)", ip: lockedIp, ms: avgMs, probes: probesTag) }
                    failures.append(("datacenter", "运营商含机房关键词：\(kw)"))
                } else if !config.countryCode.isEmpty, let cc = countryCode, cc.uppercased() != config.countryCode.uppercased() {
                    onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "ipwho.is 国家不符：\(cc)"))
                    if !runAllDiagnostics { return failReport(verdict: "country_mismatch", reason: "国家不符：\(cc)", ip: lockedIp, ms: avgMs, probes: probesTag) }
                    failures.append(("country_mismatch", "国家不符：\(cc)"))
                } else if !IspCatalog.matchesSelectedIsp(isp: isp, org: ipWho.org, asn: asn, selected: config.preferredIsp, countryCode: config.countryCode) {
                    onStage?(StageOutcome(stage: "ipapi", status: "fail", summary: "ipwho.is 运营商不符：\(isp ?? "-")"))
                    if !runAllDiagnostics { return failReport(verdict: "isp_mismatch", reason: "运营商不符：\(isp ?? "-")", ip: lockedIp, ms: avgMs, probes: probesTag) }
                    failures.append(("isp_mismatch", "运营商不符"))
                } else {
                    onStage?(StageOutcome(stage: "ipapi", status: "pass", summary: "[ipwho.is 备援] \(countryCode ?? "-") · \(city ?? region ?? "-") · \(isp ?? "-")"))
                }
            } else {
                onStage?(StageOutcome(stage: "ipapi", status: "degraded", summary: "ip-api 与 ipwho.is 跳过"))
            }
        }

        // Stage 3: IPPure via shared proxiedSession (authentic residential + native broadcast + fraudScore)
        let ipPure = await checkIpPure(via: proxiedSession)
        if ipPure.ok {
            countryCode = countryCode ?? ipPure.countryCode
            isp = isp ?? ipPure.asOrg
            asn = asn ?? ipPure.asn
            city = city ?? ipPure.city
            region = region ?? ipPure.region

            if let pIp = ipPure.ip, pIp != lockedIp {
                onStage?(StageOutcome(stage: "ippure", status: "fail", summary: "IPPure 出口漂移 \(pIp)"))
                if !runAllDiagnostics { return failReport(verdict: "unstable", reason: "IPPure 检测时出口漂移", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("unstable", "IPPure 出口漂移"))
            } else if config.requireResidential && ipPure.isResidential != true {
                onStage?(StageOutcome(stage: "ippure", status: "fail", summary: "IPPure 判定非住宅家宽"))
                if !runAllDiagnostics { return failReport(verdict: "datacenter", reason: "IPPure 判定非家宽", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("datacenter", "IPPure 非家宽"))
            } else if config.requireNative && ipPure.isBroadcast == true {
                onStage?(StageOutcome(stage: "ippure", status: "fail", summary: "IPPure 判定为广播 IP"))
                if !runAllDiagnostics { return failReport(verdict: "detector_failed", reason: "非原生 IP (isBroadcast=true)", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("detector_failed", "非原生广播 IP"))
            } else if let f = ipPure.fraudScore, f > config.fraudMax {
                onStage?(StageOutcome(stage: "ippure", status: "fail", summary: "IPPure 风险分 \(f) > \(config.fraudMax)"))
                if !runAllDiagnostics { return failReport(verdict: "high_risk", reason: "IPPure 风险分超标 (\(f))", ip: lockedIp, ms: avgMs, probes: probesTag) }
                failures.append(("high_risk", "IPPure 风险分 \(f)"))
            } else {
                let nat = ipPure.isBroadcast == false ? "原生" : "广播"
                onStage?(StageOutcome(stage: "ippure", status: "pass", summary: "家宽 ✓ · \(nat) · 风险分 \(ipPure.fraudScore.map(String.init) ?? "-")"))
            }
        } else {
            onStage?(StageOutcome(stage: "ippure", status: "degraded", summary: "IPPure 降级跳过"))
        }

        // Stage 4: proxycheck.io + Scamalytics + RDAP concurrently (direct, graceful degradation)
        async let pcTask = checkProxyCheck(ip: lockedIp, apiKey: config.proxyCheckApiKey)
        async let scamTask = checkScamalytics(ip: lockedIp)
        async let rdapTask = checkRdap(ip: lockedIp)
        let (pc, scam, rdap) = await (pcTask, scamTask, rdapTask)

        if pc.ok {
            let t = pc.type ?? ""
            let isPcRes = t.caseInsensitiveCompare("Residential") == .orderedSame
                || t.caseInsensitiveCompare("Wireless") == .orderedSame
                || (t.caseInsensitiveCompare("Business") == .orderedSame && IspCatalog.isAllowedHomeBusiness(pc.provider ?? isp))
            if config.requireNotProxy && pc.proxyFlag == "yes" {
                onStage?(StageOutcome(stage: "proxycheck", status: "fail", summary: "proxycheck 标记为代理"))
                failures.append(("detector_failed", "proxycheck 识别为代理"))
            } else if config.requireResidential && !isPcRes {
                onStage?(StageOutcome(stage: "proxycheck", status: "fail", summary: "proxycheck 非家宽类型：\(t)"))
                failures.append(("datacenter", "proxycheck 类型非家宽 (\(t))"))
            } else if let r = pc.risk, r > max(config.fraudMax, 33) {
                onStage?(StageOutcome(stage: "proxycheck", status: "fail", summary: "proxycheck 风险分 \(r) 偏高"))
                failures.append(("high_risk", "proxycheck 风险分超标 (\(r))"))
            } else {
                onStage?(StageOutcome(stage: "proxycheck", status: "pass", summary: "\(t) · 风险 \(pc.risk ?? 0)"))
            }
        } else {
            onStage?(StageOutcome(stage: "proxycheck", status: "degraded", summary: "proxycheck 限流或跳过"))
        }

        if scam.ok {
            if config.requireCleanBlacklist && !scam.blacklists.isEmpty {
                onStage?(StageOutcome(stage: "scamalytics", status: "fail", summary: "黑名单命中：\(scam.blacklists.joined(separator: ","))"))
                failures.append(("blacklist", "Scamalytics 命中黑名单"))
            } else if let s = scam.score, s > config.fraudMax {
                onStage?(StageOutcome(stage: "scamalytics", status: "fail", summary: "Scamalytics 风险分 \(s) > \(config.fraudMax)"))
                failures.append(("high_risk", "Scamalytics 风险分超标 (\(s))"))
            } else {
                onStage?(StageOutcome(stage: "scamalytics", status: "pass", summary: "风险分 \(scam.score.map(String.init) ?? "-") · 黑名单干净"))
            }
        }

        if let rir = rdap.port43 {
            onStage?(StageOutcome(stage: "rdap", status: "info", summary: "RIR \(rir)"))
        }

        let diag = ExitDiagnostics(
            ipApiHosting: ipApi.hosting,
            ipApiProxy: ipApi.proxy,
            ipPureResidential: ipPure.isResidential,
            ipPureBroadcast: ipPure.isBroadcast,
            ipPureFraudScore: ipPure.fraudScore,
            proxyCheckType: pc.type,
            proxyCheckProxy: pc.proxyFlag,
            proxyCheckRisk: pc.risk,
            scamalyticsScore: scam.score,
            scamalyticsBlacklists: scam.blacklists,
            rdapPort43: rdap.port43
        )

        let scores = [ipPure.fraudScore, pc.risk, scam.score].compactMap { $0 }
        let purity = max(0, min(100, 100 - (scores.max() ?? 0)))

        if uniqueIps.count > 1 {
            failures.insert(("unstable", "多出口漂移"), at: 0)
        }

        if let firstFail = failures.first {
            return ScreeningReport(
                passed: false, verdict: firstFail.0, reason: firstFail.1,
                ip: lockedIp, countryCode: countryCode, region: region, city: city,
                isp: isp, asn: asn, latencyMs: avgMs, purityScore: purity,
                isResidential: ipPure.isResidential == true, isNative: ipPure.isBroadcast.map { !$0 },
                singleExitProbes: probesTag, diagnostics: diag
            )
        }

        let anyResidentialDetectorOk = ipPure.ok || pc.ok || ipApi.ok
        if config.requireResidential && !anyResidentialDetectorOk {
            onStage?(StageOutcome(stage: "consensus", status: "fail", summary: "所有住宅检测源均失败/超时，拒绝盲目放行"))
            return ScreeningReport(
                passed: false, verdict: "detector_failed", reason: "所有住宅检测源均不可用，已拦截避免误放行机房 IP",
                ip: lockedIp, countryCode: countryCode, region: region, city: city,
                isp: isp, asn: asn, latencyMs: avgMs, purityScore: 0,
                isResidential: false, isNative: nil, singleExitProbes: probesTag, diagnostics: diag
            )
        }

        var speedKbps: Double? = nil
        if !runAllDiagnostics && config.minSpeedKbps > 0 {
            speedKbps = await ProxyTunnelProbe.httpsDownloadBenchmark(via: proxiedSession)
            if let s = speedKbps, s >= Double(config.minSpeedKbps) {
                onStage?(StageOutcome(stage: "speed", status: "pass", summary: "实测下载 \(Int(s)) KB/s ✓"))
            } else {
                let got = speedKbps.map { "\(Int($0)) KB/s" } ?? "超时"
                onStage?(StageOutcome(stage: "speed", status: "fail", summary: "下载速率不达标：\(got)"))
                return ScreeningReport(
                    passed: false, verdict: "unstable", reason: "下载速率不达标：\(got)",
                    ip: lockedIp, countryCode: countryCode, region: region, city: city,
                    isp: isp, asn: asn, latencyMs: avgMs, purityScore: purity,
                    isResidential: ipPure.isResidential == true, isNative: ipPure.isBroadcast.map { !$0 },
                    singleExitProbes: probesTag, diagnostics: diag, speedKbps: speedKbps
                )
            }
        }

        return ScreeningReport(
            passed: true, verdict: "qualified", reason: "家宽检测全部通过",
            ip: lockedIp, countryCode: countryCode ?? config.countryCode, region: region, city: city,
            isp: isp, asn: asn, latencyMs: avgMs, purityScore: purity,
            isResidential: ipPure.isResidential == true || (pc.ok && pc.proxyFlag != "yes") || (ipApi.ok && ipApi.hosting == false),
            isNative: ipPure.isBroadcast.map { !$0 },
            singleExitProbes: probesTag, diagnostics: diag, speedKbps: speedKbps
        )
    }

    // MARK: - Individual Detectors

    private func checkIpWhoIs(ip: String) async -> (ok: Bool, countryCode: String?, region: String?, city: String?, isp: String?, org: String?, asn: String?) {
        guard let url = URL(string: "https://ipwho.is/\(ip)"),
              let (data, _) = try? await directSession.data(from: url),
              let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              (dict["success"] as? Bool) != false else {
            return (false, nil, nil, nil, nil, nil, nil)
        }
        let conn = dict["connection"] as? [String: Any]
        let asnStr = (conn?["asn"] as? Int).map { "AS\($0)" } ?? (conn?["asn"] as? String)
        return (
            true,
            (dict["country_code"] as? String)?.uppercased(),
            dict["region"] as? String,
            dict["city"] as? String,
            conn?["isp"] as? String,
            conn?["org"] as? String,
            asnStr
        )
    }

    private func checkIpApi(ip: String) async -> (ok: Bool, countryCode: String?, region: String?, city: String?, isp: String?, org: String?, asn: String?, hosting: Bool?, proxy: Bool?) {
        guard let url = URL(string: "http://ip-api.com/json/\(ip)?fields=status,countryCode,regionName,city,isp,org,as,hosting,proxy") else {
            return (false, nil, nil, nil, nil, nil, nil, nil, nil)
        }
        guard let (data, _) = try? await directSession.data(from: url),
              let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              (dict["status"] as? String) == "success" else {
            return (false, nil, nil, nil, nil, nil, nil, nil, nil)
        }
        return (
            true,
            (dict["countryCode"] as? String)?.uppercased(),
            dict["regionName"] as? String,
            dict["city"] as? String,
            dict["isp"] as? String,
            dict["org"] as? String,
            dict["as"] as? String,
            dict["hosting"] as? Bool,
            dict["proxy"] as? Bool
        )
    }

    private func checkIpPure(via session: URLSession) async -> (ok: Bool, ip: String?, isResidential: Bool?, isBroadcast: Bool?, fraudScore: Int?, countryCode: String?, asOrg: String?, asn: String?, city: String?, region: String?) {
        guard let res = try? await ProxyTunnelProbe.httpsGet(
            via: session, targetHost: "my.ippure.com", path: "/v1/info",
            extraHeaders: ["Accept": "application/json"]
        ), res.statusCode == 200,
              let data = res.body.data(using: .utf8),
              let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
            return (false, nil, nil, nil, nil, nil, nil, nil, nil, nil)
        }
        let asnStr: String? = (dict["asn"] as? Int).map { "AS\($0)" } ?? (dict["asn"] as? String)
        return (
            true,
            dict["ip"] as? String,
            dict["isResidential"] as? Bool,
            dict["isBroadcast"] as? Bool,
            dict["fraudScore"] as? Int,
            (dict["countryCode"] as? String)?.uppercased(),
            (dict["asOrganization"] as? String) ?? (dict["org"] as? String),
            asnStr,
            dict["city"] as? String,
            (dict["region"] as? String) ?? (dict["regionName"] as? String)
        )
    }

    private func checkProxyCheck(ip: String, apiKey: String?) async -> (ok: Bool, proxyFlag: String?, type: String?, risk: Int?, provider: String?) {
        var urlStr = "https://proxycheck.io/v2/\(ip)?vpn=1&asn=1&risk=1"
        if let key = apiKey, !key.isEmpty { urlStr += "&key=\(key)" }
        guard let url = URL(string: urlStr),
              let (data, resp) = try? await directSession.data(from: url),
              (resp as? HTTPURLResponse)?.statusCode == 200,
              let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let entry = dict[ip] as? [String: Any] else {
            return (false, nil, nil, nil, nil)
        }
        return (
            true,
            (entry["proxy"] as? String)?.lowercased(),
            entry["type"] as? String,
            entry["risk"] as? Int,
            entry["provider"] as? String
        )
    }

    private func checkScamalytics(ip: String) async -> (ok: Bool, score: Int?, blacklists: [String]) {
        guard let url = URL(string: "https://scamalytics.com/ip/\(ip)") else { return (false, nil, []) }
        var req = URLRequest(url: url)
        req.setValue("Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15", forHTTPHeaderField: "User-Agent")
        guard let (data, resp) = try? await directSession.data(for: req),
              (resp as? HTTPURLResponse)?.statusCode == 200,
              let html = String(data: data, encoding: .utf8) else {
            return (false, nil, [])
        }
        let lower = html.lowercased()
        if lower.contains("captcha") || lower.contains("turnstile") || lower.contains("verify you are human") {
            return (false, nil, [])
        }
        var score: Int?
        if let range = html.range(of: #"Fraud Score:\s*(\d+)"#, options: .regularExpression) {
            let digits = html[range].filter { $0.isNumber }
            score = Int(digits)
        }
        let knownLists = ["Firehol", "IP2ProxyLite", "IPsum", "Spamhaus", "X4Bnet"]
        var hits: [String] = []
        for bl in knownLists {
            if let blRange = html.range(of: "<th>\(bl)</th>") {
                let slice = html[blRange.upperBound...].prefix(120)
                if slice.contains("risk yes") { hits.append(bl) }
            }
        }
        return (true, score, hits)
    }

    private func checkRdap(ip: String) async -> (ok: Bool, port43: String?) {
        guard let url = URL(string: "https://rdap.arin.net/registry/ip/\(ip)"),
              let (data, resp) = try? await directSession.data(from: url),
              (resp as? HTTPURLResponse)?.statusCode == 200,
              let dict = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
              let p43 = dict["port43"] as? String, !p43.isEmpty else {
            return (false, nil)
        }
        return (true, p43)
    }

    nonisolated private static func extractIp(_ text: String) -> String? {
        for rawLine in text.split(separator: "\n") {
            let cand = rawLine.trimmingCharacters(in: .whitespacesAndNewlines)
            let parts = cand.split(separator: ".")
            if parts.count == 4 && parts.allSatisfy({ if let n = Int($0), n >= 0 && n <= 255 { return true }; return false }) {
                return cand
            }
        }
        return nil
    }

    private func failReport(verdict: String, reason: String, ip: String?, ms: Double, probes: String) -> ScreeningReport {
        ScreeningReport(
            passed: false, verdict: verdict, reason: reason, ip: ip,
            countryCode: nil, region: nil, city: nil, isp: nil, asn: nil,
            latencyMs: ms, purityScore: 0, isResidential: false, isNative: nil,
            singleExitProbes: probes,
            diagnostics: ExitDiagnostics(
                ipApiHosting: nil, ipApiProxy: nil, ipPureResidential: nil,
                ipPureBroadcast: nil, ipPureFraudScore: nil, proxyCheckType: nil,
                proxyCheckProxy: nil, proxyCheckRisk: nil, scamalyticsScore: nil,
                scamalyticsBlacklists: [], rdapPort43: nil
            )
        )
    }
}
