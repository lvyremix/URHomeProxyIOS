import Foundation
import SwiftUI

public struct LogEntry: Identifiable {
    public let id = UUID()
    public let time: Date
    public let level: String
    public let message: String
}

@MainActor
public final class AppViewModel: ObservableObject {
    @Published public var isAuthenticated = false
    @Published public var planPro = false
    @Published public var countries: [CountryOption] = []
    @Published public var selectedCountry: CountryOption? {
        didSet { selectedIsp = "" }
    }
    @Published public var selectedIsp: String = ""
    @Published public var qualityPreset: QualityPreset = .standard
    @Published public var searchText = ""

    @Published public var strictNative = false
    @Published public var fraudMax = 30
    @Published public var latencyMaxMs = 3500
    @Published public var maxAttempts = 25
    @Published public var confirmWaitSec = 12
    @Published public var fixedProviderMode = true
    @Published public var globalProxyMode = false
    @Published public var autoConnectVpn = true

    @Published public var isHunting = false
    @Published public var isInspecting = false
    @Published public var attempts = 0
    @Published public var rejected = 0
    @Published public var candidatesTotal = 0
    @Published public var cachedBadCount = 0
    @Published public var driftStatusText = "未检测"
    @Published public var lockedResult: LockedResidentialResult?
    @Published public var logs: [LogEntry] = []
    @Published public var alertMessage: String?

    public let vpn = VPNManager()

    private let client = URNetworkClient()
    private let screener = ResidentialScreener()
    private var token: String?
    private var huntTask: Task<Void, Never>?
    private var lastCreateTime: Date = .distantPast
    private var unconfirmedClientId: String?
    private var providerCache: [String: CachedProviderRecord] = [:]

    public init() {
        if let saved = KeychainStore.loadToken(), !saved.isEmpty {
            self.token = saved
            self.isAuthenticated = true
        }
        self.lockedResult = AppGroupConfig.loadLockedResult()
        self.providerCache = AppGroupConfig.loadProviderCache()
        self.cachedBadCount = self.providerCache.count
        Task { await refreshLocations() }
    }

    public var filteredCountries: [CountryOption] {
        let q = searchText.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !q.isEmpty else { return countries }
        return countries.filter {
            $0.chineseName.lowercased().contains(q)
                || $0.name.lowercased().contains(q)
                || $0.countryCode.lowercased().contains(q)
        }
    }

    public var availableIsps: [IspPreset] {
        guard let code = selectedCountry?.countryCode else { return [] }
        return IspCatalog.presets(for: code)
    }

    public func applyPreset(_ preset: QualityPreset) {
        qualityPreset = preset
        switch preset {
        case .standard:
            strictNative = false
            fraudMax = 30
            latencyMaxMs = 3500
            confirmWaitSec = 12
        case .strict:
            strictNative = true
            fraudMax = 20
            latencyMaxMs = 3000
            confirmWaitSec = 18
        case .fast:
            strictNative = false
            fraudMax = 40
            latencyMaxMs = 1500
            confirmWaitSec = 6
        }
    }

    public func appendLog(_ level: String, _ message: String) {
        logs.append(LogEntry(time: Date(), level: level, message: message))
        if logs.count > 220 { logs.removeFirst(logs.count - 220) }
    }

    public func clearCache() {
        providerCache.removeAll()
        AppGroupConfig.clearProviderCache()
        cachedBadCount = 0
        appendLog("info", "已清空历史节点缓存")
    }

    public func refreshLocations() async {
        do {
            let list = try await client.fetchLocations()
            self.countries = list
            if self.selectedCountry == nil {
                self.selectedCountry = list.first(where: { $0.countryCode == "US" }) ?? list.first
            }
        } catch {
            appendLog("error", "获取国家列表失败：\(error.localizedDescription)")
        }
    }

    public func loginWithAuthCode(_ code: String, saveAsApiKey: Bool) async {
        do {
            let jwt = try await client.redeemAuthCode(code)
            var finalToken = jwt
            if saveAsApiKey, let key = try? await client.createApiKey(jwt: jwt) {
                finalToken = key
            }
            let (_, pro) = try await client.listProxies(token: finalToken)
            self.token = finalToken
            self.planPro = pro
            self.isAuthenticated = true
            KeychainStore.saveToken(finalToken)
            appendLog("ok", "URnetwork 账号已连接（\(pro ? "Pro 20 槽位" : "免费版 1 槽位")）")
        } catch {
            alertMessage = error.localizedDescription
            appendLog("error", "登录失败：\(error.localizedDescription)")
        }
    }

    public func loginWithApiKey(_ key: String) async {
        let trimmed = key.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        do {
            let (_, pro) = try await client.listProxies(token: trimmed)
            self.token = trimmed
            self.planPro = pro
            self.isAuthenticated = true
            KeychainStore.saveToken(trimmed)
            appendLog("ok", "API Key 验证成功（\(pro ? "Pro" : "免费版")）")
        } catch {
            alertMessage = error.localizedDescription
            appendLog("error", "API Key 无效：\(error.localizedDescription)")
        }
    }

    public func loginAsGuest() async {
        do {
            let jwt = try await client.createGuestJwt()
            self.token = jwt
            self.planPro = false
            self.isAuthenticated = true
            KeychainStore.saveToken(jwt)
            appendLog("ok", "已开通访客身份")
        } catch {
            alertMessage = error.localizedDescription
        }
    }

    public func logout() {
        stopHunt()
        vpn.disconnect()
        KeychainStore.clearToken()
        AppGroupConfig.saveLockedResult(nil)
        token = nil
        isAuthenticated = false
        lockedResult = nil
        driftStatusText = "未检测"
        appendLog("info", "已退出账号并清理 Keychain")
    }

    public func inspectCurrentProxy() async {
        guard let token, !token.isEmpty else {
            alertMessage = "请先连接 URnetwork 账号"
            return
        }
        isInspecting = true
        defer { isInspecting = false }

        do {
            let (proxies, pro) = try await client.listProxies(token: token)
            self.planPro = pro
            guard let active = proxies.first else {
                alertMessage = "当前账号没有活跃代理，请直接选择国家点击「一键优选家宽」"
                return
            }
            appendLog("info", "开始无损检测当前代理 \(active.proxyHost):\(active.httpProxyPort)…")
            var cfg = HuntConfig(
                countryLocationId: "",
                countryCode: "",
                countryName: "",
                mode: "fixed",
                requireResidential: true,
                requireNative: strictNative,
                requireCleanBlacklist: true,
                requireNotProxy: true,
                fraudMax: fraudMax,
                latencyMaxMs: latencyMaxMs,
                maxAttempts: 1,
                warmupSeconds: 0,
                confirmWaitSeconds: 0,
                replaceExistingProxy: false,
                skipCached: false,
                preferredIsp: nil,
                proxyCheckApiKey: nil
            )
            let report = await screener.analyze(proxy: active, config: cfg, runAllDiagnostics: true) { stage in
                Task { @MainActor in
                    let lvl = stage.status == "pass" ? "ok" : stage.status == "fail" ? "warn" : "info"
                    self.appendLog(lvl, "  ├─ [\(stage.stage)] \(stage.summary)")
                }
            }
            if report.passed, let ip = report.ip {
                let cc = report.countryCode ?? "US"
                let locked = LockedResidentialResult(
                    lockedAt: Date(),
                    ip: ip,
                    countryCode: cc,
                    countryName: CountryCatalog.chineseName(for: cc, fallback: cc),
                    region: report.region,
                    city: report.city,
                    isp: report.isp,
                    asn: report.asn,
                    latencyMs: report.latencyMs,
                    purityScore: report.purityScore,
                    isResidential: report.isResidential,
                    isNative: report.isNative,
                    singleExitProbes: report.singleExitProbes,
                    diagnostics: report.diagnostics,
                    proxy: active
                )
                self.lockedResult = locked
                self.driftStatusText = "锁定正常"
                AppGroupConfig.saveLockedResult(locked)
                appendLog("ok", "当前代理符合家宽标准，已直接锁定：\(ip)（纯净度 \(report.purityScore)/100）")
            } else {
                appendLog("warn", "当前代理未达家宽标准：\(report.reason)")
                alertMessage = "当前代理未通过家宽检测：\(report.reason)"
            }
        } catch {
            appendLog("error", "检测失败：\(error.localizedDescription)")
            alertMessage = error.localizedDescription
        }
    }

    public func verifyLockedIpDrift() async {
        guard let locked = lockedResult else { return }
        driftStatusText = "检测中…"
        let currentIp = await screener.quickExitIp(proxy: locked.proxy)
        if let currentIp {
            if currentIp == locked.ip {
                driftStatusText = "锁定稳定 ✓"
                appendLog("ok", "出口巡检正常：仍锁定在 \(currentIp)")
            } else {
                driftStatusText = "已漂移 -> \(currentIp)"
                appendLog("warn", "警告：出口 IP 已从 \(locked.ip) 漂移为 \(currentIp)，建议重新优选！")
            }
        } else {
            driftStatusText = "节点离线 ⚠"
            appendLog("error", "出口巡检失败：锁定节点 \(locked.ip) 无响应")
        }
    }

    public func toggleHunt() {
        if isHunting {
            stopHunt()
        } else {
            startHunt()
        }
    }

    public func stopHunt() {
        huntTask?.cancel()
        huntTask = nil
        isHunting = false
        if let staleId = unconfirmedClientId, let token {
            unconfirmedClientId = nil
            Task {
                try? await client.removeClient(token: token, clientId: staleId)
                await MainActor.run {
                    self.appendLog("info", "已清理未确认的临时代理槽位")
                }
            }
        }
        appendLog("warn", "已停止优选")
    }

    public func startHunt() {
        guard let token, !token.isEmpty else {
            alertMessage = "请先连接 URnetwork 账号"
            return
        }
        guard let country = selectedCountry else {
            alertMessage = "请先选择目标国家"
            return
        }

        var cfg = HuntConfig.standard(country: country)
        cfg.mode = fixedProviderMode ? "fixed" : "random"
        cfg.requireNative = strictNative
        cfg.fraudMax = fraudMax
        cfg.latencyMaxMs = latencyMaxMs
        cfg.maxAttempts = maxAttempts
        cfg.confirmWaitSeconds = confirmWaitSec
        cfg.preferredIsp = selectedIsp.isEmpty ? nil : selectedIsp

        isHunting = true
        attempts = 0
        rejected = 0
        candidatesTotal = 0

        huntTask = Task {
            await runHuntLoop(token: token, country: country, cfg: cfg)
        }
    }

    private func recordCache(providerId: String?, countryCode: String, verdict: String, reason: String) {
        guard let providerId, !providerId.isEmpty else { return }
        let ttlHours: Double
        switch verdict {
        case "datacenter", "high_risk", "blacklist", "country_mismatch": ttlHours = 24 * 7
        case "isp_mismatch": ttlHours = 24 * 3
        case "dead": ttlHours = 6
        case "qualified": ttlHours = 24 * 14
        default: ttlHours = 24
        }
        providerCache[providerId] = CachedProviderRecord(
            providerClientId: providerId,
            countryCode: countryCode,
            verdict: verdict,
            reason: reason,
            expiresAt: Date().timeIntervalSince1970 + ttlHours * 3600
        )
        cachedBadCount = providerCache.count
        AppGroupConfig.saveProviderCache(providerCache)
    }

    private func runHuntLoop(token: String, country: CountryOption, cfg: HuntConfig) async {
        defer { isHunting = false }
        appendLog("info", "开始优选 \(country.flag) \(country.chineseName) 家宽 · 最多 \(cfg.maxAttempts) 次")

        do {
            let (existing, isPro) = try await client.listProxies(token: token)
            self.planPro = isPro
            let slotLimit = isPro ? 20 : 1

            if existing.count >= slotLimit {
                if !isPro && existing.count == 1 {
                    appendLog("warn", "免费槽位已占用，自动释放旧代理…")
                    try await client.removeClient(token: token, clientId: existing[0].clientId)
                } else {
                    appendLog("error", "代理槽位已满（\(existing.count)/\(slotLimit)），请先手动释放")
                    return
                }
            }

            var providers: [ProviderCandidate] = []
            if cfg.mode == "fixed" {
                appendLog("info", "正在分页枚举 \(country.chineseName) 候选住宅节点…")
                var seen = Set<String>()
                var rawAll: [ProviderCandidate] = []
                for _ in 0..<3 {
                    if Task.isCancelled { return }
                    let page = (try? await client.findProviders(
                        token: token,
                        locationId: country.locationId,
                        excludeClientIds: Array(seen)
                    )) ?? []
                    if page.isEmpty { break }
                    for p in page where seen.insert(p.clientId).inserted {
                        rawAll.append(p)
                    }
                    if page.count < 200 { break }
                }

                let now = Date().timeIntervalSince1970
                let clean = rawAll.filter { p in
                    guard p.reputationFailedNames.isEmpty else { return false }
                    if cfg.skipCached, let c = providerCache[p.clientId], c.expiresAt > now { return false }
                    return true
                }
                var prefixCount: [String: Int] = [:]
                for p in clean { prefixCount[String(p.clientId.prefix(7)), default: 0] += 1 }
                providers = clean.sorted { a, b in
                    let cA = (prefixCount[String(a.clientId.prefix(7))] ?? 0) >= 6 ? 1 : 0
                    let cB = (prefixCount[String(b.clientId.prefix(7))] ?? 0) >= 6 ? 1 : 0
                    if cA != cB { return cA < cB }
                    let rA = IspCatalog.regionPreferenceScore(ispName: cfg.preferredIsp, region: a.region, countryCode: country.countryCode)
                    let rB = IspCatalog.regionPreferenceScore(ispName: cfg.preferredIsp, region: b.region, countryCode: country.countryCode)
                    if rA != rB { return rA > rB }
                    if a.tier != b.tier { return a.tier < b.tier }
                    return a.estimatedBytesPerSecond > b.estimatedBytesPerSecond
                }
                candidatesTotal = providers.count
                appendLog("info", "筛选出 \(providers.count) 个优质候选节点（原始 \(rawAll.count) 个，已跳过缓存与异常批次）")
            }

            var badBatch: [String: Int] = [:]
            var idx = 0

            for attempt in 1...cfg.maxAttempts {
                if Task.isCancelled { return }
                attempts = attempt

                var candidate: ProviderCandidate?
                while idx < providers.count {
                    let p = providers[idx]; idx += 1
                    let pref = String(p.clientId.prefix(7))
                    if (badBatch[pref] ?? 0) >= 2 { continue }
                    candidate = p
                    break
                }

                // Proactive rate-limit pacing
                let minGap: TimeInterval = isPro ? 3.2 : 12.2
                let elapsed = Date().timeIntervalSince(lastCreateTime)
                if elapsed < minGap && lastCreateTime != .distantPast {
                    let wait = minGap - elapsed
                    appendLog("info", String(format: "遵循官方限流，等待 %.1f 秒…", wait))
                    try await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
                }

                var created: ProxyEndpoint?
                while created == nil && !Task.isCancelled {
                    do {
                        lastCreateTime = Date()
                        created = try await client.createProxy(
                            token: token,
                            locationId: country.locationId,
                            providerClientId: cfg.mode == "fixed" ? candidate?.clientId : nil,
                            description: "URHomeProxy-iOS · \(country.countryCode)"
                        )
                    } catch URNetworkError.rateLimited {
                        appendLog("warn", "触发每分钟 5 次限流，冷却 65 秒后自动重试…")
                        try await Task.sleep(nanoseconds: 65_000_000_000)
                    } catch {
                        appendLog("warn", "建代理失败：\(error.localizedDescription)")
                        break
                    }
                }

                guard let proxy = created else { continue }
                unconfirmedClientId = proxy.clientId

                appendLog("info", "[\(attempt)/\(cfg.maxAttempts)] 已建立 \(proxy.proxyHost):\(proxy.httpProxyPort)，预热 \(cfg.warmupSeconds) 秒…")
                try await Task.sleep(nanoseconds: UInt64(cfg.warmupSeconds) * 1_000_000_000)

                let report = await screener.analyze(proxy: proxy, config: cfg) { stage in
                    Task { @MainActor in
                        let lvl = stage.status == "pass" ? "ok" : stage.status == "fail" ? "warn" : "info"
                        self.appendLog(lvl, "  ├─ [\(stage.stage)] \(stage.summary)")
                    }
                }

                if report.passed, let ip = report.ip {
                    var stable = true
                    if cfg.confirmWaitSeconds > 0 {
                        appendLog("ok", "初审通过 \(ip)！等待 \(cfg.confirmWaitSeconds) 秒防漂移复测…")
                        try await Task.sleep(nanoseconds: UInt64(cfg.confirmWaitSeconds) * 1_000_000_000)
                        for _ in 1...3 {
                            let again = await screener.quickExitIp(proxy: proxy)
                            if again != ip { stable = false; break }
                        }
                    }

                    if stable {
                        unconfirmedClientId = nil
                        recordCache(providerId: candidate?.clientId, countryCode: country.countryCode, verdict: "qualified", reason: "纯净度 \(report.purityScore)")
                        let locked = LockedResidentialResult(
                            lockedAt: Date(),
                            ip: ip,
                            countryCode: report.countryCode ?? country.countryCode,
                            countryName: country.chineseName,
                            region: report.region,
                            city: report.city,
                            isp: report.isp,
                            asn: report.asn,
                            latencyMs: report.latencyMs,
                            purityScore: report.purityScore,
                            isResidential: report.isResidential,
                            isNative: report.isNative,
                            singleExitProbes: report.singleExitProbes,
                            diagnostics: report.diagnostics,
                            proxy: proxy
                        )
                        self.lockedResult = locked
                        self.driftStatusText = "锁定稳定 ✓"
                        AppGroupConfig.saveLockedResult(locked)
                        appendLog("ok", "🎉 已锁定 \(country.chineseName) 家宽：\(ip)（纯净度 \(report.purityScore)/100）")
                        if autoConnectVpn {
                            await vpn.connect(using: locked, globalMode: globalProxyMode)
                        }
                        return
                    }
                }

                // Reject & clean up slot immediately
                try? await client.removeClient(token: token, clientId: proxy.clientId)
                unconfirmedClientId = nil
                recordCache(providerId: candidate?.clientId, countryCode: country.countryCode, verdict: report.verdict, reason: report.reason)
                if let cid = candidate?.clientId, ["datacenter", "blacklist", "high_risk", "dead"].contains(report.verdict) {
                    badBatch[String(cid.prefix(7)), default: 0] += 1
                }
                rejected += 1
                appendLog("warn", "[\(attempt)] 已淘汰并释放：\(report.reason)")
            }

            appendLog("warn", "达到最大尝试次数 \(cfg.maxAttempts)，未命中符合条件的家宽")
        } catch is CancellationError {
            if let staleId = unconfirmedClientId {
                unconfirmedClientId = nil
                try? await client.removeClient(token: token, clientId: staleId)
            }
        } catch {
            appendLog("error", "优选中断：\(error.localizedDescription)")
        }
    }
}
