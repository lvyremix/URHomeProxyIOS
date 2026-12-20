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
    @Published public var accounts: [AccountProfile] = []
    @Published public var currentAccountId: String?
    @Published public var countries: [CountryOption] = []
    @Published public var selectedCountry: CountryOption? {
        didSet { selectedIsp = "" }
    }
    @Published public var selectedIsp: String = ""
    @Published public var qualityPreset: QualityPreset = .standard
    @Published public var searchText = ""
    @Published public var isSearchingCity = false

    @Published public var strictNative = false
    @Published public var fraudMax = 30
    @Published public var latencyMaxMs = 3500
    @Published public var minSpeedKbps = 0
    @Published public var maxAttempts = 25
    @Published public var onBatchExhausted: BatchExhaustedPolicy = .ask
    @Published public var autoUnlockCheck = false
    @Published public var confirmWaitSec = 12
    @Published public var fixedProviderMode = true
    @Published public var proNativeLockMode = false
    @Published public var skipCached = true
    @Published public var parallelMultiAccount = true
    @Published public var globalProxyMode = false
    @Published public var autoConnectVpn = VPNManager.defaultVpnSupported
    @Published public var killSwitchEnabled = true
    @Published public var autoHealEnabled = true

    @Published public var isHunting = false
    @Published public var isInspecting = false
    @Published public var isSpeedTesting = false
    @Published public var isCheckingUnlocks = false
    @Published public var isCheckingPoolHealth = false
    @Published public var attempts = 0
    @Published public var rejected = 0
    @Published public var verdictCounts: [String: Int] = [:]
    @Published public var pendingCheckpoint: HuntCheckpointInfo?
    @Published public var poolHealth: [String: String] = [:]
    @Published public var candidatesTotal = 0
    @Published public var cachedBadCount = 0
    @Published public var driftStatusText = "未检测"
    @Published public var lockedResult: LockedResidentialResult?
    @Published public var lockedPool: [LockedResidentialResult] = []
    @Published public var favorites: [FavoriteNode] = []
    @Published public var logs: [LogEntry] = []
    @Published public var alertMessage: String?

    public let vpn = VPNManager()

    private struct ContinueDecision: Sendable {
        let shouldContinue: Bool
        let extraRounds: Int
        let unlimited: Bool
        let relaxCriteria: Bool
        static let stop = ContinueDecision(shouldContinue: false, extraRounds: 0, unlimited: false, relaxCriteria: false)
    }

    private let client = URNetworkClient()
    private let screener = ResidentialScreener()
    private var huntTask: Task<Void, Never>?
    private var continueContinuation: CheckedContinuation<ContinueDecision, Never>?
    private var lastCreateByAccount: [String: Date] = [:]
    private var unconfirmedByAccount: [String: String] = [:]
    private var providerCache: [String: CachedProviderRecord] = [:]

    public init() {
        let savedAccounts = KeychainStore.loadAccounts()
        self.accounts = savedAccounts
        self.currentAccountId = savedAccounts.first?.id
        self.isAuthenticated = !savedAccounts.isEmpty
        self.planPro = savedAccounts.first?.planPro ?? false

        if let saved = AppGroupConfig.loadLockedResult() {
            self.lockedResult = saved
            self.lockedPool = [saved]
        }
        self.favorites = AppGroupConfig.loadFavorites()
        self.providerCache = AppGroupConfig.loadProviderCache()
        self.cachedBadCount = self.providerCache.values.filter { $0.verdict != "qualified" }.count

        Task {
            await refreshLocations()
            if self.isAuthenticated { await refreshBalances() }
        }
    }

    public var currentAccount: AccountProfile? {
        if let id = currentAccountId, let found = accounts.first(where: { $0.id == id }) {
            return found
        }
        return accounts.first
    }

    private var token: String? { currentAccount?.token }

    public var filteredCountries: [CountryOption] {
        let q = searchText.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        guard !q.isEmpty else { return countries }
        return countries.filter {
            $0.chineseName.lowercased().contains(q)
                || $0.name.lowercased().contains(q)
                || $0.countryCode.lowercased().contains(q)
                || ($0.region?.lowercased().contains(q) ?? false)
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
        if logs.count > 240 { logs.removeFirst(logs.count - 240) }
    }

    public func clearCache() {
        let kept = providerCache.filter { $0.value.verdict == "qualified" }
        providerCache = kept
        AppGroupConfig.saveProviderCache(providerCache)
        cachedBadCount = 0
        appendLog("info", "已清空历史坏节点缓存（保留已验证真家宽收藏）")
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

    public func searchCityLocations(query: String) async {
        let q = query.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !q.isEmpty else { return }
        isSearchingCity = true
        defer { isSearchingCity = false }
        do {
            let found = try await client.searchLocations(query: q)
            let existingIds = Set(countries.map { $0.locationId })
            let newItems = found.filter { !existingIds.contains($0.locationId) }
            countries.append(contentsOf: newItems)
            if let first = found.first {
                selectedCountry = first
            }
            appendLog("ok", "搜索「\(q)」找到 \(found.count) 个地区/城市节点")
        } catch {
            appendLog("error", "搜索地区失败：\(error.localizedDescription)")
        }
    }

    // MARK: - Multi-Account & Balance

    public func loginWithAuthCode(_ code: String, saveAsApiKey: Bool) async {
        do {
            let jwt = try await client.redeemAuthCode(code)
            var finalToken = jwt
            var mode = "jwt"
            if saveAsApiKey {
                do {
                    finalToken = try await client.createApiKey(jwt: jwt)
                    mode = "api_key"
                } catch {
                    appendLog("warn", "换取长期 API Key 失败，已回退使用当前会话 JWT：\(error.localizedDescription)")
                }
            }
            let (_, pro) = try await client.listProxies(token: finalToken)
            let bal = await client.fetchBalance(token: finalToken)
            let prof = AccountProfile(
                name: "账号-\(accounts.count + 1)",
                authMode: mode,
                token: finalToken,
                planPro: pro,
                balanceAvailableBytes: bal?.availableBytes,
                balanceTotalBytes: bal?.totalBytes
            )
            addAccount(prof)
            appendLog("ok", "URnetwork 账号已连接（\(pro ? "Pro 20 槽位" : "免费版 1 槽位")）")
        } catch {
            alertMessage = error.localizedDescription
            appendLog("error", "登录失败：\(error.localizedDescription)")
        }
    }

    public func loginWithPassword(_ userAuth: String, password: String, saveAsApiKey: Bool) async {
        do {
            let jwt = try await client.loginWithPassword(userAuth: userAuth, password: password)
            var finalToken = jwt
            var mode = "jwt"
            if saveAsApiKey {
                do {
                    finalToken = try await client.createApiKey(jwt: jwt)
                    mode = "api_key"
                } catch {
                    appendLog("warn", "换取长期 API Key 失败，已回退使用当前会话 JWT：\(error.localizedDescription)")
                }
            }
            let (_, pro) = try await client.listProxies(token: finalToken)
            let bal = await client.fetchBalance(token: finalToken)
            let label = userAuth.trimmingCharacters(in: .whitespacesAndNewlines)
            let prof = AccountProfile(
                name: label.isEmpty ? "账号-\(accounts.count + 1)" : String(label.prefix(20)),
                authMode: mode,
                token: finalToken,
                planPro: pro,
                balanceAvailableBytes: bal?.availableBytes,
                balanceTotalBytes: bal?.totalBytes
            )
            addAccount(prof)
            appendLog("ok", "URnetwork 账号密码登录成功（\(pro ? "Pro 20 槽位" : "免费版 1 槽位")）")
        } catch {
            alertMessage = error.localizedDescription
            appendLog("error", "账号密码登录失败：\(error.localizedDescription)")
        }
    }

    public func loginWithApiKey(_ key: String) async {
        var trimmed = key.trimmingCharacters(in: .whitespacesAndNewlines)
        trimmed = trimmed.trimmingCharacters(in: CharacterSet(charactersIn: "\"'"))
        if trimmed.lowercased().hasPrefix("bearer ") {
            trimmed = String(trimmed.dropFirst(7)).trimmingCharacters(in: .whitespacesAndNewlines)
        }
        guard !trimmed.isEmpty else { return }
        do {
            let (_, pro) = try await client.listProxies(token: trimmed)
            let bal = await client.fetchBalance(token: trimmed)
            let prof = AccountProfile(
                name: "Key-\(trimmed.prefix(8))",
                authMode: "api_key",
                token: trimmed,
                planPro: pro,
                balanceAvailableBytes: bal?.availableBytes,
                balanceTotalBytes: bal?.totalBytes
            )
            addAccount(prof)
            appendLog("ok", "API Key 已加入账号池（\(pro ? "Pro" : "免费版")）")
        } catch {
            alertMessage = error.localizedDescription
            appendLog("error", "API Key 无效：\(error.localizedDescription)")
        }
    }

    public func loginAsGuest() async {
        do {
            let jwt = try await client.createGuestJwt()
            let prof = AccountProfile(name: "访客账号", authMode: "guest", token: jwt)
            addAccount(prof)
            appendLog("ok", "已开通访客身份")
        } catch {
            alertMessage = error.localizedDescription
        }
    }

    public func autoCreateFreeAccount() async {
        do {
            let prof = try await client.createAutoAccount()
            addAccount(prof)
            appendLog("ok", "✨ 已自动生成免费账号 \(prof.name) 并加入账号池")
        } catch {
            alertMessage = error.localizedDescription
            appendLog("error", "自动建号失败：\(error.localizedDescription)")
        }
    }

    public func selectAccount(_ id: String) {
        guard let found = accounts.first(where: { $0.id == id }) else { return }
        currentAccountId = found.id
        planPro = found.planPro
        appendLog("info", "已切换主账号为：\(found.name)")
    }

    public func removeAccount(_ id: String) {
        accounts.removeAll { $0.id == id }
        if currentAccountId == id {
            currentAccountId = accounts.first?.id
        }
        planPro = currentAccount?.planPro ?? false
        isAuthenticated = !accounts.isEmpty
        KeychainStore.saveAccounts(accounts)
        if !isAuthenticated {
            stopHunt()
            vpn.disconnect()
        }
    }

    public func refreshBalances() async {
        guard !accounts.isEmpty else { return }
        for i in accounts.indices {
            if let bal = await client.fetchBalance(token: accounts[i].token) {
                accounts[i].balanceAvailableBytes = bal.availableBytes
                accounts[i].balanceTotalBytes = bal.totalBytes
            }
        }
        KeychainStore.saveAccounts(accounts)
    }

    private func addAccount(_ profile: AccountProfile) {
        accounts.removeAll { $0.token == profile.token }
        accounts.insert(profile, at: 0)
        currentAccountId = profile.id
        planPro = profile.planPro
        isAuthenticated = true
        KeychainStore.saveAccounts(accounts)
    }

    public func logout() {
        stopHunt()
        vpn.disconnect()
        KeychainStore.clearAccounts()
        AppGroupConfig.saveLockedResult(nil)
        accounts.removeAll()
        lockedPool.removeAll()
        currentAccountId = nil
        isAuthenticated = false
        lockedResult = nil
        driftStatusText = "未检测"
        appendLog("info", "已退出全部账号并清理 Keychain")
    }

    // MARK: - Favorites & Pool

    private func recordFavorite(from locked: LockedResidentialResult, locationId: String) {
        guard let pid = locked.proxy.providerClientId, !pid.isEmpty else { return }
        let fav = FavoriteNode(
            providerClientId: pid,
            countryLocationId: locationId,
            countryCode: locked.countryCode,
            countryName: locked.countryName,
            region: locked.region,
            city: locked.city,
            isp: locked.isp,
            asn: locked.asn,
            lastIp: locked.ip,
            purityScore: locked.purityScore,
            purityTier: locked.purityTier,
            isNative: locked.isNative,
            latencyMs: locked.latencyMs,
            speedKbps: locked.speedKbps,
            savedAt: Date()
        )
        favorites.removeAll { $0.providerClientId == pid }
        favorites.insert(fav, at: 0)
        if favorites.count > 50 { favorites.removeLast(favorites.count - 50) }
        AppGroupConfig.saveFavorites(favorites)
    }

    public func removeFavorite(_ providerClientId: String) {
        favorites.removeAll { $0.providerClientId == providerClientId }
        AppGroupConfig.saveFavorites(favorites)
    }

    public func reconnectFavorite(_ fav: FavoriteNode) async {
        guard let acc = currentAccount else {
            alertMessage = "请先连接 URnetwork 账号"
            return
        }
        appendLog("info", "正在秒回连收藏家宽 \(fav.lastIp) (\(fav.countryName))…")
        do {
            let (existing, isPro) = try await client.listProxies(token: acc.token)
            if !isPro && existing.count == 1 {
                try await client.removeClient(token: acc.token, clientId: existing[0].clientId)
            }
            let proxy = try await client.createProxy(
                token: acc.token,
                locationId: fav.countryLocationId.isEmpty ? nil : fav.countryLocationId,
                providerClientId: fav.providerClientId,
                description: "URHomeProxy-iOS · \(fav.countryCode)"
            )
            try await Task.sleep(nanoseconds: 3_000_000_000)
            let cfg = HuntConfig(
                countryLocationId: fav.countryLocationId, countryCode: fav.countryCode,
                countryName: fav.countryName, mode: "fixed", requireResidential: true,
                requireNative: false, requireCleanBlacklist: true, requireNotProxy: true,
                fraudMax: max(30, 100 - fav.purityScore + 10), latencyMaxMs: latencyMaxMs,
                maxAttempts: 1, warmupSeconds: 0, confirmWaitSeconds: 0,
                replaceExistingProxy: true, skipCached: false, preferredIsp: nil, proxyCheckApiKey: nil
            )
            let report = await screener.analyze(proxy: proxy, config: cfg)
            guard report.passed, let ip = report.ip else {
                try? await client.removeClient(token: acc.token, clientId: proxy.clientId)
                alertMessage = "收藏节点当前不可用：\(report.reason)"
                return
            }
            let locked = LockedResidentialResult(
                lockedAt: Date(), ip: ip, countryCode: report.countryCode ?? fav.countryCode,
                countryName: fav.countryName, region: report.region, city: report.city,
                isp: report.isp, asn: report.asn, latencyMs: report.latencyMs,
                purityScore: report.purityScore, speedKbps: report.speedKbps,
                isResidential: report.isResidential, isNative: report.isNative,
                singleExitProbes: report.singleExitProbes, diagnostics: report.diagnostics,
                proxy: proxy
            )
            applyLockedResult(locked, locationId: fav.countryLocationId)
            appendLog("ok", "⚡ 已秒回连收藏家宽：\(ip) · \(locked.purityTier)")
            if autoConnectVpn && vpn.vpnSupported {
                await vpn.connect(using: locked, globalMode: globalProxyMode)
            }
        } catch {
            alertMessage = "回连失败：\(error.localizedDescription)"
        }
    }

    public func activatePoolNode(_ node: LockedResidentialResult) async {
        lockedResult = node
        driftStatusText = "锁定稳定 ✓"
        AppGroupConfig.saveLockedResult(node)
        if vpn.isConnected {
            await vpn.connect(using: node, globalMode: globalProxyMode)
        }
    }

    private func applyLockedResult(_ locked: LockedResidentialResult, locationId: String) {
        self.lockedResult = locked
        self.lockedPool.removeAll { $0.ip == locked.ip }
        self.lockedPool.insert(locked, at: 0)
        self.driftStatusText = "锁定稳定 ✓"
        AppGroupConfig.saveLockedResult(locked)
        recordFavorite(from: locked, locationId: locationId)
    }

    // MARK: - Inspect, Speedtest & Drift Watch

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
            let cfg = HuntConfig(
                countryLocationId: "", countryCode: "", countryName: "", mode: "fixed",
                requireResidential: true, requireNative: strictNative, requireCleanBlacklist: true,
                requireNotProxy: true, fraudMax: fraudMax, latencyMaxMs: latencyMaxMs,
                maxAttempts: 1, warmupSeconds: 0, confirmWaitSeconds: 0,
                replaceExistingProxy: false, skipCached: false, preferredIsp: nil, proxyCheckApiKey: nil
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
                    lockedAt: Date(), ip: ip, countryCode: cc,
                    countryName: CountryCatalog.chineseName(for: cc, fallback: cc),
                    region: report.region, city: report.city, isp: report.isp, asn: report.asn,
                    latencyMs: report.latencyMs, purityScore: report.purityScore,
                    speedKbps: report.speedKbps, isResidential: report.isResidential,
                    isNative: report.isNative, singleExitProbes: report.singleExitProbes,
                    diagnostics: report.diagnostics, proxy: active
                )
                applyLockedResult(locked, locationId: "")
                appendLog("ok", "当前代理符合家宽标准，已锁定：\(ip)（\(locked.purityTier) \(report.purityScore)/100）")
            } else {
                appendLog("warn", "当前代理未达家宽标准：\(report.reason)")
                alertMessage = "当前代理未通过家宽检测：\(report.reason)"
            }
        } catch {
            appendLog("error", "检测失败：\(error.localizedDescription)")
            alertMessage = error.localizedDescription
        }
    }

    public func runSpeedTest() async {
        guard let locked = lockedResult else { return }
        isSpeedTesting = true
        defer { isSpeedTesting = false }
        appendLog("info", "正在对 \(locked.ip) 进行真实下载测速…")
        if let kbps = await screener.measureSpeed(proxy: locked.proxy) {
            let updated = LockedResidentialResult(
                lockedAt: locked.lockedAt, ip: locked.ip, countryCode: locked.countryCode,
                countryName: locked.countryName, region: locked.region, city: locked.city,
                isp: locked.isp, asn: locked.asn, latencyMs: locked.latencyMs,
                purityScore: locked.purityScore, purityTier: locked.purityTier,
                speedKbps: kbps, isResidential: locked.isResidential, isNative: locked.isNative,
                singleExitProbes: locked.singleExitProbes, diagnostics: locked.diagnostics,
                proxy: locked.proxy, unlocks: locked.unlocks
            )
            applyLockedResult(updated, locationId: "")
            let mbps = (kbps * 8.0) / 1000.0
            appendLog("ok", String(format: "⚡ 实测下载速率：%.0f KB/s (%.2f Mbps)", kbps, mbps))
        } else {
            appendLog("warn", "测速超时或节点暂时无响应")
        }
    }

    public func runUnlockCheck() async {
        guard let locked = lockedResult else { return }
        isCheckingUnlocks = true
        defer { isCheckingUnlocks = false }
        appendLog("info", "🎬 正在检测 \(locked.ip) 的 AI 与流媒体解锁状态…")
        let items = await screener.checkUnlocks(proxy: locked.proxy)
        let updated = LockedResidentialResult(
            lockedAt: locked.lockedAt, ip: locked.ip, countryCode: locked.countryCode,
            countryName: locked.countryName, region: locked.region, city: locked.city,
            isp: locked.isp, asn: locked.asn, latencyMs: locked.latencyMs,
            purityScore: locked.purityScore, purityTier: locked.purityTier,
            speedKbps: locked.speedKbps, isResidential: locked.isResidential, isNative: locked.isNative,
            singleExitProbes: locked.singleExitProbes, diagnostics: locked.diagnostics,
            proxy: locked.proxy, unlocks: items
        )
        applyLockedResult(updated, locationId: "")
        let summary = items.map { item -> String in
            let icon: String
            switch item.status {
            case "unlocked": icon = "✓"
            case "originals_only": icon = "◐"
            case "blocked": icon = "✕"
            default: icon = "?"
            }
            return "\(item.service):\(icon)"
        }.joined(separator: " · ")
        appendLog("ok", "🎬 解锁检测完成：\(summary)")
    }

    public func checkPoolHealth() async {
        guard !lockedPool.isEmpty else { return }
        isCheckingPoolHealth = true
        defer { isCheckingPoolHealth = false }
        var map: [String: String] = [:]
        for node in lockedPool {
            if let obs = await screener.quickExitIp(proxy: node.proxy) {
                map[node.id] = obs == node.ip ? "ok" : "drifted"
            } else {
                map[node.id] = "offline"
            }
        }
        poolHealth = map
        let okCount = map.values.filter { $0 == "ok" }.count
        appendLog("info", "🩺 节点池测活完成：\(okCount)/\(lockedPool.count) 在线")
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
                appendLog("warn", "🛡 警告：出口 IP 已漂移（\(locked.ip) -> \(currentIp)）")
                if killSwitchEnabled && vpn.isConnected {
                    vpn.disconnect()
                    appendLog("error", "防泄漏保护已自动断开 VPN 隧道！")
                }
                if autoHealEnabled && !isHunting {
                    startHunt(onBatchExhaustedOverride: "stop")
                }
            }
        } else {
            driftStatusText = "节点离线 ⚠"
            appendLog("error", "出口巡检失败：锁定节点 \(locked.ip) 无响应")
            if killSwitchEnabled && vpn.isConnected {
                vpn.disconnect()
                appendLog("error", "防泄漏保护已自动断开 VPN 隧道！")
            }
        }
    }

    // MARK: - Hunt Loop (Streaming Pagination + Multi-Account + Pro Native Lock)

    public func toggleHunt() {
        if isHunting { stopHunt() } else { startHunt() }
    }

    public func decideContinue(shouldContinue: Bool, extraRounds: Int = 25, unlimited: Bool = false, relaxCriteria: Bool = false) {
        let cont = continueContinuation
        continueContinuation = nil
        pendingCheckpoint = nil
        cont?.resume(returning: ContinueDecision(
            shouldContinue: shouldContinue,
            extraRounds: extraRounds,
            unlimited: unlimited,
            relaxCriteria: relaxCriteria
        ))
    }

    public func stopHunt() {
        if let cont = continueContinuation {
            continueContinuation = nil
            pendingCheckpoint = nil
            cont.resume(returning: .stop)
        }
        pendingCheckpoint = nil
        huntTask?.cancel()
        huntTask = nil
        isHunting = false
        let stale = unconfirmedByAccount
        unconfirmedByAccount.removeAll()
        for (accId, cid) in stale {
            if let tok = accounts.first(where: { $0.id == accId })?.token {
                Task { try? await client.removeClient(token: tok, clientId: cid) }
            }
        }
        appendLog("warn", "已停止优选")
    }

    public func startHunt(onBatchExhaustedOverride: String? = nil) {
        guard !accounts.isEmpty else {
            alertMessage = "请先连接 URnetwork 账号或一键生成免费小号"
            return
        }
        guard let country = selectedCountry else {
            alertMessage = "请先选择目标国家或城市"
            return
        }

        var cfg = HuntConfig.standard(country: country)
        cfg.mode = proNativeLockMode ? "pro_native" : (fixedProviderMode ? "fixed" : "random")
        cfg.requireNative = strictNative
        cfg.fraudMax = fraudMax
        cfg.latencyMaxMs = latencyMaxMs
        cfg.minSpeedKbps = minSpeedKbps
        cfg.maxAttempts = maxAttempts
        cfg.confirmWaitSeconds = confirmWaitSec
        cfg.skipCached = skipCached
        cfg.preferredIsp = selectedIsp.isEmpty ? nil : selectedIsp
        cfg.proNativeLock = proNativeLockMode
        cfg.onBatchExhausted = onBatchExhaustedOverride ?? onBatchExhausted.rawValue

        isHunting = true
        attempts = 0
        rejected = 0
        verdictCounts = [:]
        pendingCheckpoint = nil
        candidatesTotal = 0

        let poolAccounts: [AccountProfile]
        if parallelMultiAccount && accounts.count >= 2 {
            poolAccounts = Array(accounts.prefix(3))
        } else if let cur = currentAccount {
            poolAccounts = [cur]
        } else {
            poolAccounts = []
        }

        huntTask = Task {
            await runHuntLoop(accounts: poolAccounts, country: country, cfg: cfg)
        }
    }

    private func recordCache(providerId: String?, countryCode: String, verdict: String, reason: String) {
        guard let providerId, !providerId.isEmpty else { return }
        let ttlHours: Double
        switch verdict {
        case "datacenter", "high_risk", "blacklist", "country_mismatch": ttlHours = 24 * 7
        case "isp_mismatch": ttlHours = 24 * 3
        case "dead": ttlHours = 6
        case "qualified": ttlHours = 24 * 30
        default: ttlHours = 24
        }
        providerCache[providerId] = CachedProviderRecord(
            providerClientId: providerId, countryCode: countryCode,
            verdict: verdict, reason: reason,
            expiresAt: Date().timeIntervalSince1970 + ttlHours * 3600
        )
        cachedBadCount = providerCache.values.filter { $0.verdict != "qualified" }.count
        AppGroupConfig.saveProviderCache(providerCache)
    }

    private func fetchAndSortBatch(
        token: String,
        country: CountryOption,
        cfg: HuntConfig,
        seen: inout Set<String>,
        maxPages: Int
    ) async -> (kept: [ProviderCandidate], exhausted: Bool) {
        var raw: [ProviderCandidate] = []
        var exhausted = false
        for _ in 0..<maxPages {
            if Task.isCancelled { break }
            let page = (try? await client.findProviders(
                token: token, locationId: country.locationId, excludeClientIds: Array(seen)
            )) ?? []
            if page.isEmpty { exhausted = true; break }
            var added = 0
            for p in page where seen.insert(p.clientId).inserted {
                raw.append(p)
                added += 1
            }
            if page.count < 200 || added == 0 { exhausted = true; break }
        }
        let now = Date().timeIntervalSince1970
        let clean = raw.filter { p in
            guard p.reputationFailedNames.isEmpty else { return false }
            if cfg.skipCached, let c = providerCache[p.clientId], c.expiresAt > now, c.verdict != "qualified" {
                return false
            }
            return true
        }
        var prefixCount: [String: Int] = [:]
        for p in clean { prefixCount[String(p.clientId.prefix(7)), default: 0] += 1 }
        let sorted = clean.sorted { a, b in
            let cA = (prefixCount[String(a.clientId.prefix(7))] ?? 0) >= 6 ? 1 : 0
            let cB = (prefixCount[String(b.clientId.prefix(7))] ?? 0) >= 6 ? 1 : 0
            if cA != cB { return cA < cB }

            let qA = providerCache[a.clientId]?.verdict == "qualified" ? 0 : 1
            let qB = providerCache[b.clientId]?.verdict == "qualified" ? 0 : 1
            if qA != qB { return qA < qB }

            let hA = IspCatalog.isDatacenterHotspot(city: a.city) ? 1 : 0
            let hB = IspCatalog.isDatacenterHotspot(city: b.city) ? 1 : 0
            if hA != hB { return hA < hB }

            let rA = IspCatalog.regionPreferenceScore(ispName: cfg.preferredIsp, region: a.region, countryCode: country.countryCode)
            let rB = IspCatalog.regionPreferenceScore(ispName: cfg.preferredIsp, region: b.region, countryCode: country.countryCode)
            if rA != rB { return rA > rB }
            if a.tier != b.tier { return a.tier < b.tier }
            return a.estimatedBytesPerSecond > b.estimatedBytesPerSecond
        }
        return (sorted, exhausted)
    }

    private func buildCheckpointInfo(attemptsUsed: Int, currentLimit: Int, batchSize: Int, totalScanned: Int, remainingCount: Int, cfg: HuntConfig) -> HuntCheckpointInfo {
        let labels: [(String, String)] = [
            ("datacenter", "机房"),
            ("high_risk", "高风险"),
            ("dead", "死节点"),
            ("unstable", "漂移/超速"),
            ("country_mismatch", "国家不符"),
            ("isp_mismatch", "运营商不符"),
            ("blacklist", "黑名单"),
            ("detector_failed", "检测受限")
        ]
        let parts = labels.compactMap { key, label -> String? in
            let c = verdictCounts[key, default: 0]
            return c > 0 ? "\(label) \(c)" : nil
        }
        let summary = parts.isEmpty ? "暂无淘汰明细" : parts.joined(separator: " / ")

        var relaxHints: [String] = []
        if cfg.fraudMax < 60 { relaxHints.append("风险上限 \(cfg.fraudMax)→\(min(60, cfg.fraudMax + 15))") }
        if cfg.requireNative { relaxHints.append("允许广播 IP") }
        if cfg.minSpeedKbps > 0 { relaxHints.append("取消最低测速") }
        if cfg.latencyMaxMs > 0 && cfg.latencyMaxMs < 5000 { relaxHints.append("延迟上限 \(cfg.latencyMaxMs)→5000ms") }

        return HuntCheckpointInfo(
            attempts: attemptsUsed,
            currentLimit: currentLimit,
            batchSize: batchSize,
            totalScanned: totalScanned,
            remainingCount: remainingCount,
            summary: summary,
            canRelax: !relaxHints.isEmpty,
            relaxDescription: relaxHints.isEmpty ? nil : relaxHints.joined(separator: "，")
        )
    }

    private func waitForContinueDecision(_ info: HuntCheckpointInfo) async -> ContinueDecision {
        pendingCheckpoint = info
        appendLog("warn", "⏸ 已尝试 \(info.attempts) 轮未命中（\(info.summary)），等待决定是否继续…")
        return await withCheckedContinuation { cont in
            self.continueContinuation = cont
        }
    }

    private func runHuntLoop(accounts poolAccounts: [AccountProfile], country: CountryOption, cfg initialCfg: HuntConfig) async {
        defer {
            isHunting = false
            pendingCheckpoint = nil
            if let cont = continueContinuation {
                continueContinuation = nil
                cont.resume(returning: .stop)
            }
        }
        var cfg = initialCfg
        guard let primary = poolAccounts.first else { return }
        appendLog("info", "开始优选 \(country.flag) \(country.chineseName) · 账号池 \(poolAccounts.count) 号 · 每批 \(cfg.maxAttempts) 次")

        var activeMode = cfg.mode
        do {
            // Prepare slots on active accounts
            var ready: [AccountProfile] = []
            for var acc in poolAccounts {
                if let (existing, isPro) = try? await client.listProxies(token: acc.token) {
                    acc.planPro = isPro
                    if acc.id == currentAccountId { self.planPro = isPro }
                    let slotLimit = isPro ? 20 : 1
                    if existing.count >= slotLimit {
                        if !isPro && existing.count == 1 {
                            try? await client.removeClient(token: acc.token, clientId: existing[0].clientId)
                        } else {
                            appendLog("warn", "[\(acc.name)] 槽位已满，跳过")
                            continue
                        }
                    }
                    ready.append(acc)
                }
            }
            guard !ready.isEmpty else {
                appendLog("error", "没有可用代理槽位的账号")
                return
            }

            // Optional Pro Native Residential Lock
            if activeMode == "pro_native" {
                let proAcc = ready.first(where: { $0.planPro }) ?? ready[0]
                if proAcc.planPro {
                    appendLog("info", "尝试 UR Pro 原生独占家宽硬件锁…")
                    do {
                        let proxy = try await client.createProxy(
                            token: proAcc.token, locationId: country.locationId,
                            providerClientId: nil, description: "URHomeProxy-iOS-Pro",
                            proNativeResidentialLock: true
                        )
                        try await Task.sleep(nanoseconds: UInt64(cfg.warmupSeconds) * 1_000_000_000)
                        let report = await screener.analyze(proxy: proxy, config: cfg)
                        if report.passed, let ip = report.ip {
                            let locked = LockedResidentialResult(
                                lockedAt: Date(), ip: ip, countryCode: report.countryCode ?? country.countryCode,
                                countryName: country.chineseName, region: report.region, city: report.city,
                                isp: report.isp, asn: report.asn, latencyMs: report.latencyMs,
                                purityScore: report.purityScore, speedKbps: report.speedKbps,
                                isResidential: report.isResidential, isNative: report.isNative,
                                singleExitProbes: report.singleExitProbes, diagnostics: report.diagnostics, proxy: proxy
                            )
                            applyLockedResult(locked, locationId: country.locationId)
                            appendLog("ok", "🎉 Pro 原生独占锁成功：\(ip)（\(locked.purityTier)）")
                            if autoConnectVpn && vpn.vpnSupported { await vpn.connect(using: locked, globalMode: globalProxyMode) }
                            return
                        }
                        try? await client.removeClient(token: proAcc.token, clientId: proxy.clientId)
                    } catch {
                        appendLog("warn", "Pro 原生锁回退为流式枚举模式：\(error.localizedDescription)")
                    }
                } else {
                    appendLog("info", "非 Pro 账号，自动切换为固定节点流式枚举模式")
                }
                activeMode = "fixed"
            }

            var seen = Set<String>()
            var providers: [ProviderCandidate] = []
            var exhausted = false
            if activeMode == "fixed" {
                let firstBatch = await fetchAndSortBatch(token: ready[0].token, country: country, cfg: cfg, seen: &seen, maxPages: 4)
                providers = firstBatch.kept
                exhausted = firstBatch.exhausted
                candidatesTotal = providers.count
                appendLog("info", "首轮筛选出 \(providers.count) 个优质候选（耗尽自动继续翻页，已降权机房重灾城市）")
            }

            var badBatch: [String: Int] = [:]
            var idx = 0
            var accIdx = 0
            let batchSize = max(1, cfg.maxAttempts)
            var currentLimit = batchSize
            var attemptsUsed = 0
            var unlimited = (cfg.onBatchExhausted == "auto")
            let stopOnLimit = (cfg.onBatchExhausted == "stop")

            while !Task.isCancelled {
                var poolEmpty = false
                while attemptsUsed < currentLimit && !Task.isCancelled {
                    if activeMode == "fixed" && providers.count - idx < 5 && !exhausted && seen.count < 10000 {
                        let more = await fetchAndSortBatch(token: ready[0].token, country: country, cfg: cfg, seen: &seen, maxPages: 3)
                        providers.append(contentsOf: more.kept)
                        exhausted = more.exhausted
                        candidatesTotal = providers.count
                        if !more.kept.isEmpty {
                            appendLog("info", "候选将尽，自动向后流式翻页补充 \(more.kept.count) 个新节点")
                        }
                    }

                    var candidate: ProviderCandidate?
                    while idx < providers.count {
                        let p = providers[idx]; idx += 1
                        if (badBatch[String(p.clientId.prefix(7))] ?? 0) >= 2 { continue }
                        candidate = p
                        break
                    }
                    if activeMode == "fixed" && candidate == nil {
                        poolEmpty = true
                        break
                    }

                    attemptsUsed += 1
                    let attempt = attemptsUsed
                    attempts = attempt

                    let acc = ready[accIdx % ready.count]
                    accIdx += 1

                    let minGap: TimeInterval = acc.planPro ? 3.2 : 12.2
                    let last = lastCreateByAccount[acc.id] ?? .distantPast
                    let elapsed = Date().timeIntervalSince(last)
                    if elapsed < minGap && last != .distantPast {
                        let wait = minGap - elapsed
                        appendLog("info", String(format: "[%@] 遵循官方限流，等待 %.1f 秒…", acc.name, wait))
                        try await Task.sleep(nanoseconds: UInt64(wait * 1_000_000_000))
                    }

                    var created: ProxyEndpoint?
                    while created == nil && !Task.isCancelled {
                        do {
                            lastCreateByAccount[acc.id] = Date()
                            created = try await client.createProxy(
                                token: acc.token, locationId: country.locationId,
                                providerClientId: activeMode == "fixed" ? candidate?.clientId : nil,
                                description: "URHomeProxy-iOS · \(country.countryCode)"
                            )
                        } catch URNetworkError.rateLimited {
                            appendLog("warn", "[\(acc.name)] 触发限流，冷却 65 秒后重试…")
                            try await Task.sleep(nanoseconds: 65_000_000_000)
                        } catch {
                            appendLog("warn", "[\(acc.name)] 建代理失败：\(error.localizedDescription)")
                            break
                        }
                    }

                    guard let proxy = created else { continue }
                    unconfirmedByAccount[acc.id] = proxy.clientId

                    appendLog("info", "[\(acc.name)] [\(attempt)/\(currentLimit)] 预热 \(cfg.warmupSeconds)s · \(proxy.proxyHost):\(proxy.httpProxyPort)")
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
                                if await screener.quickExitIp(proxy: proxy) != ip { stable = false; break }
                            }
                        }

                        if stable {
                            unconfirmedByAccount.removeValue(forKey: acc.id)
                            recordCache(providerId: candidate?.clientId, countryCode: country.countryCode, verdict: "qualified", reason: "纯净度 \(report.purityScore)")
                            let locked = LockedResidentialResult(
                                lockedAt: Date(), ip: ip, countryCode: report.countryCode ?? country.countryCode,
                                countryName: country.chineseName, region: report.region, city: report.city,
                                isp: report.isp, asn: report.asn, latencyMs: report.latencyMs,
                                purityScore: report.purityScore, speedKbps: report.speedKbps,
                                isResidential: report.isResidential, isNative: report.isNative,
                                singleExitProbes: report.singleExitProbes, diagnostics: report.diagnostics,
                                proxy: ProxyEndpoint(
                                    clientId: proxy.clientId, proxyHost: proxy.proxyHost,
                                    httpProxyPort: proxy.httpProxyPort, httpsProxyPort: proxy.httpsProxyPort,
                                    authToken: proxy.authToken, httpsProxyUrl: proxy.httpsProxyUrl,
                                    httpProxyUrl: proxy.httpProxyUrl, description: proxy.description,
                                    providerClientId: candidate?.clientId
                                )
                            )
                            applyLockedResult(locked, locationId: country.locationId)
                            appendLog("ok", "🎉 已锁定 \(country.chineseName) 家宽：\(ip)（\(locked.purityTier) \(report.purityScore)/100）")
                            if autoConnectVpn && vpn.vpnSupported {
                                await vpn.connect(using: locked, globalMode: globalProxyMode)
                            }
                            if autoUnlockCheck {
                                Task { await self.runUnlockCheck() }
                            }
                            return
                        }
                    }

                    try? await client.removeClient(token: acc.token, clientId: proxy.clientId)
                    unconfirmedByAccount.removeValue(forKey: acc.id)
                    if report.verdict == "bridge_error" {
                        alertMessage = report.reason
                        appendLog("error", "⛔ 本地探测桥异常，已立即停止优选（未污染节点缓存）：\(report.reason)")
                        return
                    }
                    recordCache(providerId: candidate?.clientId, countryCode: country.countryCode, verdict: report.verdict, reason: report.reason)
                    if let cid = candidate?.clientId, ["datacenter", "blacklist", "high_risk", "dead"].contains(report.verdict) {
                        badBatch[String(cid.prefix(7)), default: 0] += 1
                    }
                    rejected += 1
                    verdictCounts[report.verdict, default: 0] += 1
                    appendLog("warn", "[\(attempt)/\(currentLimit)] 已淘汰并释放：\(report.reason)")
                }

                if Task.isCancelled { return }
                if activeMode == "fixed" && poolEmpty {
                    appendLog("warn", "该地区在线候选节点已全部扫描完毕（共尝试 \(attemptsUsed) 次）")
                    return
                }
                if unlimited {
                    currentLimit += batchSize
                    appendLog("info", "无限续航模式：自动继续第 \(attemptsUsed + 1) ~ \(currentLimit) 轮…")
                    continue
                }
                if stopOnLimit {
                    appendLog("warn", "达到最大尝试次数 \(currentLimit)，未命中符合条件的家宽")
                    return
                }

                let cp = buildCheckpointInfo(
                    attemptsUsed: attemptsUsed,
                    currentLimit: currentLimit,
                    batchSize: batchSize,
                    totalScanned: seen.count,
                    remainingCount: max(0, providers.count - idx),
                    cfg: cfg
                )
                let decision = await waitForContinueDecision(cp)
                if !decision.shouldContinue || Task.isCancelled {
                    appendLog("warn", "已在第 \(attemptsUsed) 轮后停止优选")
                    return
                }
                if decision.relaxCriteria {
                    var notes: [String] = []
                    if cfg.fraudMax < 60 {
                        let next = min(60, cfg.fraudMax + 15)
                        notes.append("风险分 \(cfg.fraudMax)→\(next)")
                        cfg.fraudMax = next
                    }
                    if cfg.requireNative {
                        cfg.requireNative = false
                        notes.append("允许广播 IP")
                    }
                    if cfg.minSpeedKbps > 0 {
                        cfg.minSpeedKbps = 0
                        notes.append("取消最低测速")
                    }
                    if cfg.latencyMaxMs > 0 && cfg.latencyMaxMs < 5000 {
                        notes.append("延迟上限 \(cfg.latencyMaxMs)→5000ms")
                        cfg.latencyMaxMs = 5000
                    }
                    if !notes.isEmpty {
                        appendLog("info", "✨ 已放宽条件：\(notes.joined(separator: "，"))")
                    }
                }
                if decision.unlimited {
                    unlimited = true
                    appendLog("info", "♾ 已切换为无限续航模式")
                }
                let extra = decision.extraRounds > 0 ? decision.extraRounds : batchSize
                currentLimit += extra
                appendLog("info", "▶ 继续第 \(attemptsUsed + 1) ~ \(currentLimit) 轮优选…")
            }
        } catch is CancellationError {
            for (accId, cid) in unconfirmedByAccount {
                if let tok = poolAccounts.first(where: { $0.id == accId })?.token {
                    try? await client.removeClient(token: tok, clientId: cid)
                }
            }
            unconfirmedByAccount.removeAll()
        } catch {
            appendLog("error", "优选中断：\(error.localizedDescription)")
        }
        _ = primary
    }
}
