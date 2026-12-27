import SwiftUI
#if canImport(UIKit)
import UIKit
#endif

struct ContentView: View {
    @EnvironmentObject var vm: AppViewModel
    @State private var showAuthSheet = false
    @State private var showExportSheet = false
    @State private var showCountryPicker = false

    var body: some View {
        NavigationStack {
            List {
                AccountSectionView(showAuthSheet: $showAuthSheet)
                HuntSectionView(showCountryPicker: $showCountryPicker)
                LockedSectionView(showExportSheet: $showExportSheet)
                FavoritesSectionView()
                LogsSectionView()
            }
            .navigationTitle("URHomeProxy v1.2.2")
            .sheet(isPresented: $showAuthSheet) { AuthSheetView() }
            .sheet(isPresented: $showCountryPicker) { CountryPickerSheet() }
            .sheet(isPresented: $showExportSheet) {
                if let locked = vm.lockedResult {
                    ExportSheetView(locked: locked, pool: vm.lockedPool)
                }
            }
            .alert("提示", isPresented: Binding(
                get: { vm.alertMessage != nil },
                set: { if !$0 { vm.alertMessage = nil } }
            )) {
                Button("好", role: .cancel) {}
            } message: {
                Text(vm.alertMessage ?? "")
            }
        }
    }
}

private struct AccountSectionView: View {
    @EnvironmentObject var vm: AppViewModel
    @Binding var showAuthSheet: Bool

    var body: some View {
        Section {
            HStack {
                VStack(alignment: .leading, spacing: 4) {
                    Text(vm.isAuthenticated ? "URnetwork 已连接 (\(vm.accounts.count) 号)" : "未连接 URnetwork 账号")
                        .font(.headline)
                    if let cur = vm.currentAccount {
                        let bal = cur.balanceAvailableBytes.map { " · 剩余 \(formatBytes($0))" } ?? ""
                        Text("\(cur.planPro ? "Pro · 20 槽位" : "免费版 · 1 槽位")\(bal)")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    } else {
                        Text("粘贴 ur.io 授权码、API Key 或一键建免费小号")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }
                }
                Spacer()
                if vm.isAuthenticated {
                    Button("添加") { showAuthSheet = true }
                        .buttonStyle(.bordered)
                } else {
                    Button("登录") { showAuthSheet = true }
                        .buttonStyle(.borderedProminent)
                }
            }

            if vm.isAuthenticated {
                ForEach(vm.accounts) { acc in
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text(acc.name)
                                .font(.subheadline.weight(acc.id == vm.currentAccount?.id ? .bold : .regular))
                            let balText = acc.balanceAvailableBytes.map { formatBytes($0) } ?? "未查询"
                            Text("\(acc.planPro ? "Pro" : "免费") · 剩余 \(balText)")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        if acc.id == vm.currentAccount?.id {
                            TagBadge(text: "当前", tint: .accentColor)
                        } else {
                            Button("切换") { vm.selectAccount(acc.id) }
                                .font(.caption)
                                .buttonStyle(.bordered)
                        }
                    }
                    .swipeActions {
                        Button("删除", role: .destructive) { vm.removeAccount(acc.id) }
                    }
                }

                HStack {
                    Button {
                        Task { await vm.autoCreateFreeAccount() }
                    } label: {
                        Label("一键建小号", systemImage: "plus.circle")
                            .font(.caption.weight(.semibold))
                    }
                    Spacer()
                    Button {
                        Task { await vm.refreshBalances() }
                    } label: {
                        Label("刷新流量", systemImage: "drop.fill")
                            .font(.caption.weight(.semibold))
                    }
                    Spacer()
                    Button("清空退出", role: .destructive) { vm.logout() }
                        .font(.caption)
                }

                Button {
                    Task { await vm.inspectCurrentProxy() }
                } label: {
                    HStack {
                        Label("无损检测当前活跃代理", systemImage: "magnifyingglass.circle")
                        Spacer()
                        if vm.isInspecting { ProgressView() }
                    }
                }
                .disabled(vm.isInspecting || vm.isHunting)
            }
        } header: {
            Text("1. 多账号池与流量")
        }
    }
}

private struct HuntSectionView: View {
    @EnvironmentObject var vm: AppViewModel
    @Binding var showCountryPicker: Bool

    var body: some View {
        Section {
            Button {
                showCountryPicker = true
            } label: {
                HStack {
                    Text("目标国家/城市").foregroundStyle(.primary)
                    Spacer()
                    if let c = vm.selectedCountry {
                        Text("\(c.flag) \(c.chineseName) (\(c.providerCount))")
                            .foregroundStyle(.secondary)
                            .lineLimit(1)
                    } else {
                        Text("加载中…").foregroundStyle(.secondary)
                    }
                    Image(systemName: "chevron.right").font(.caption).foregroundStyle(.tertiary)
                }
            }

            ScrollView(.horizontal, showsIndicators: false) {
                HStack(spacing: 8) {
                    ForEach(vm.countries.filter { $0.pinned && $0.locationType == "country" }) { c in
                        Button {
                            vm.selectedCountry = c
                        } label: {
                            Text("\(c.flag) \(c.chineseName)")
                                .font(.caption.weight(.semibold))
                                .padding(.horizontal, 10)
                                .padding(.vertical, 6)
                                .background(vm.selectedCountry?.id == c.id ? Color.accentColor : Color.secondary.opacity(0.14))
                                .foregroundColor(vm.selectedCountry?.id == c.id ? .white : .primary)
                                .clipShape(Capsule())
                        }
                        .buttonStyle(.plain)
                    }
                }
                .padding(.vertical, 4)
            }

            Picker("筛选档位", selection: Binding(
                get: { vm.qualityPreset },
                set: { vm.applyPreset($0) }
            )) {
                ForEach(QualityPreset.allCases) { p in
                    Text(p.rawValue).tag(p)
                }
            }
            .pickerStyle(.segmented)

            if !vm.availableIsps.isEmpty {
                Picker("家宽运营商", selection: $vm.selectedIsp) {
                    Text("不限（全部家宽）").tag("")
                    ForEach(vm.availableIsps) { isp in
                        Text(isp.recommended ? "\(isp.name) ★" : isp.name).tag(isp.name)
                    }
                }
            }

            Picker("满轮未命中策略", selection: $vm.onBatchExhausted) {
                ForEach(BatchExhaustedPolicy.allCases) { p in
                    Text(p.title).tag(p)
                }
            }
            .pickerStyle(.segmented)

            DisclosureGroup("高级参数（流式翻页 / 测速 / 解锁 / 防泄漏）") {
                Toggle("固定节点锁定（推荐）", isOn: $vm.fixedProviderMode)
                Toggle("UR Pro 原生独占家宽秒锁", isOn: $vm.proNativeLockMode)
                Toggle("多账号并发轮换加速", isOn: $vm.parallelMultiAccount)
                Toggle("严选原生 IP（排除广播 IP）", isOn: $vm.strictNative)
                Toggle("跳过历史坏节点缓存（保留真家宽）", isOn: $vm.skipCached)
                Toggle("锁定后自动检测流媒体 / AI 解锁", isOn: $vm.autoUnlockCheck)
                Toggle("防泄漏保护 (漂移/离线断 VPN)", isOn: $vm.killSwitchEnabled)
                Toggle("掉线自动重筛自愈", isOn: $vm.autoHealEnabled)
                if vm.vpn.vpnSupported {
                    Toggle("锁定后自动启动系统 VPN", isOn: $vm.autoConnectVpn)
                }
                Stepper("风险分上限：≤ \(vm.fraudMax)", value: $vm.fraudMax, in: 0...100, step: 5)
                Stepper("延迟上限：≤ \(vm.latencyMaxMs)ms", value: $vm.latencyMaxMs, in: 500...10000, step: 500)
                Stepper("最低下载测速：\(vm.minSpeedKbps) KB/s", value: $vm.minSpeedKbps, in: 0...5000, step: 100)
                Stepper("每批上限次数：\(vm.maxAttempts)", value: $vm.maxAttempts, in: 5...200, step: 5)
                Stepper("防漂移复测等待：\(vm.confirmWaitSec)s", value: $vm.confirmWaitSec, in: 0...60, step: 3)
                HStack {
                    Text("已缓存坏节点：\(vm.cachedBadCount) 条")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    Spacer()
                    Button("清空坏缓存") { vm.clearCache() }
                        .font(.caption)
                }
            }

            if let cp = vm.pendingCheckpoint {
                VStack(alignment: .leading, spacing: 8) {
                    Text("⏸ 已尝试 \(cp.attempts) 轮未命中家宽（已保留候选池）")
                        .font(.subheadline.bold())
                        .foregroundColor(.orange)
                    Text("已扫描 \(cp.totalScanned) 个 · 队列剩余 \(cp.remainingCount) 个 · \(cp.summary)")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                    HStack(spacing: 8) {
                        Button("继续 +25 轮") {
                            vm.decideContinue(shouldContinue: true, extraRounds: 25)
                        }
                        .buttonStyle(.borderedProminent)
                        .font(.caption.weight(.semibold))
                        if cp.canRelax {
                            Button("放宽 +25") {
                                vm.decideContinue(shouldContinue: true, extraRounds: 25, relaxCriteria: true)
                            }
                            .buttonStyle(.bordered)
                            .font(.caption.weight(.semibold))
                        }
                        Button("无限续航") {
                            vm.decideContinue(shouldContinue: true, extraRounds: 25, unlimited: true)
                        }
                        .buttonStyle(.bordered)
                        .font(.caption)
                        Button("停止", role: .destructive) {
                            vm.decideContinue(shouldContinue: false)
                        }
                        .buttonStyle(.bordered)
                        .font(.caption)
                    }
                }
                .padding(.vertical, 6)
            }

            if vm.rejected > 0 {
                let summary = [
                    ("datacenter", "机房"),
                    ("high_risk", "高风险"),
                    ("dead", "死节点"),
                    ("unstable", "漂移"),
                    ("country_mismatch", "国家不符"),
                    ("isp_mismatch", "运营商不符"),
                    ("blacklist", "黑名单")
                ].compactMap { k, lbl in
                    let c = vm.verdictCounts[k, default: 0]
                    return c > 0 ? "\(lbl) \(c)" : nil
                }.joined(separator: " · ")
                if !summary.isEmpty {
                    Text("已淘汰 \(vm.rejected)：\(summary)")
                        .font(.caption2)
                        .foregroundStyle(.secondary)
                }
            }

            Button {
                vm.toggleHunt()
            } label: {
                HStack {
                    Spacer()
                    if vm.isHunting {
                        ProgressView().tint(.white).padding(.trailing, 6)
                        Text("停止优选（第 \(vm.attempts) 次 · 淘汰 \(vm.rejected)）")
                            .font(.headline)
                    } else {
                        Image(systemName: "bolt.shield.fill")
                        Text("一键优选家宽并锁定连接")
                            .font(.headline)
                    }
                    Spacer()
                }
                .padding(.vertical, 6)
            }
            .listRowBackground(vm.isHunting ? Color.red : Color.accentColor)
            .foregroundColor(.white)
        } header: {
            Text("2. 地区选择与流式自动优选")
        }
    }
}

private struct LockedSectionView: View {
    @EnvironmentObject var vm: AppViewModel
    @Binding var showExportSheet: Bool

    var body: some View {
        Section {
            if let locked = vm.lockedResult {
                VStack(alignment: .leading, spacing: 8) {
                    HStack {
                        Label(locked.purityTier, systemImage: "checkmark.seal.fill")
                            .font(.caption.bold())
                            .foregroundColor(.green)
                        Spacer()
                        let spd = locked.speedKbps.map { String(format: " · %.0f KB/s", $0) } ?? ""
                        Text("纯净度 \(locked.purityScore)/100 · \(Int(locked.latencyMs))ms\(spd)")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                    }

                    Text(locked.ip)
                        .font(.system(.title2, design: .monospaced).bold())

                    Text("\(CountryCatalog.flagEmoji(locked.countryCode)) \(locked.countryName) \(locked.city ?? locked.region ?? "") · \(locked.isp ?? "住宅宽带")")
                        .font(.subheadline)
                        .foregroundStyle(.secondary)

                    HStack(spacing: 6) {
                        TagBadge(text: "单出口 \(locked.singleExitProbes)", tint: .green)
                        if let f = locked.diagnostics.ipPureFraudScore {
                            TagBadge(text: "IPPure \(f)", tint: .blue)
                        }
                        if let t = locked.diagnostics.proxyCheckType {
                            TagBadge(text: t, tint: .indigo)
                        }
                        TagBadge(text: vm.driftStatusText, tint: vm.driftStatusText.contains("漂移") ? .red : .teal)
                    }

                    if let unlocks = locked.unlocks, !unlocks.isEmpty {
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 6) {
                                ForEach(unlocks) { u in
                                    let icon = u.status == "unlocked" ? "✓" : (u.status == "originals_only" ? "◐" : (u.status == "blocked" ? "✕" : "?"))
                                    let tint: Color = u.status == "unlocked" ? .green : (u.status == "originals_only" ? .orange : (u.status == "blocked" ? .red : .gray))
                                    TagBadge(text: "\(u.service) \(icon)\(u.region.map { " \($0)" } ?? "")", tint: tint)
                                }
                            }
                        }
                    }

                    if vm.lockedPool.count > 1 {
                        HStack {
                            Text("节点池 (\(vm.lockedPool.count))").font(.caption2).foregroundStyle(.secondary)
                            Spacer()
                            Button(vm.isCheckingPoolHealth ? "测活中…" : "批量测活") {
                                Task { await vm.checkPoolHealth() }
                            }
                            .font(.caption2)
                            .disabled(vm.isCheckingPoolHealth)
                        }
                        ScrollView(.horizontal, showsIndicators: false) {
                            HStack(spacing: 6) {
                                ForEach(vm.lockedPool) { item in
                                    let h = vm.poolHealth[item.id]
                                    let hTag = h == "ok" ? " ✓" : (h == "drifted" ? " ⚠" : (h == "offline" ? " ✕" : ""))
                                    Button("\(CountryCatalog.flagEmoji(item.countryCode)) \(item.ip)\(hTag)") {
                                        Task { await vm.activatePoolNode(item) }
                                    }
                                    .font(.caption2.monospaced())
                                    .buttonStyle(.bordered)
                                }
                            }
                        }
                    }

                    if vm.vpn.isConnected {
                        Text("隧道实时统计：\(vm.vpn.stats.activeConnections) 连接 · ↑ \(formatBytes(vm.vpn.stats.bytesUp)) · ↓ \(formatBytes(vm.vpn.stats.bytesDown))")
                            .font(.caption2.monospaced())
                            .foregroundStyle(.secondary)
                    }
                }
                .padding(.vertical, 4)

                if vm.vpn.vpnSupported {
                    Toggle("全局家宽模式（关闭则国内直连）", isOn: $vm.globalProxyMode)

                    Button {
                        Task {
                            if vm.vpn.isConnected {
                                vm.vpn.disconnect()
                            } else {
                                await vm.vpn.connect(using: locked, globalMode: vm.globalProxyMode)
                            }
                        }
                    } label: {
                        HStack {
                            Image(systemName: vm.vpn.isConnected ? "stop.circle.fill" : "play.circle.fill")
                            Text(vm.vpn.isConnected ? "断开 iOS 系统家宽代理 (\(vm.vpn.statusText))" : "连接 iOS 系统家宽代理")
                                .fontWeight(.semibold)
                            Spacer()
                            Circle()
                                .fill(vm.vpn.isConnected ? Color.green : Color.gray)
                                .frame(width: 10, height: 10)
                        }
                    }
                } else {
                    Label(vm.vpn.unavailableReason ?? "轻量模式：请直接一键导入小火箭或复制配置", systemImage: "info.circle")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                HStack {
                    Button {
                        Task { await vm.runUnlockCheck() }
                    } label: {
                        Label(vm.isCheckingUnlocks ? "检测中" : "解锁检测", systemImage: "play.tv")
                            .font(.caption)
                    }
                    .disabled(vm.isCheckingUnlocks)
                    Spacer()
                    Button {
                        Task { await vm.runSpeedTest() }
                    } label: {
                        Label(vm.isSpeedTesting ? "测速中" : "一键测速", systemImage: "speedometer")
                            .font(.caption)
                    }
                    .disabled(vm.isSpeedTesting)
                    Spacer()
                    Button {
                        Task { await vm.verifyLockedIpDrift() }
                    } label: {
                        Label("复测防漂移", systemImage: "arrow.triangle.2.circlepath")
                            .font(.caption)
                    }
                }

                if let srUrl = ProxyExporter.shadowrocketDeepLink(locked) {
                    Link(destination: srUrl) {
                        Label("一键导入小火箭 (Shadowrocket)", systemImage: "paperplane.fill")
                    }
                }

                Button {
                    showExportSheet = true
                } label: {
                    Label("复制聚合 Clash / 订阅 / Surge 配置", systemImage: "doc.on.doc")
                }
            } else {
                Text("尚未锁定家宽节点。选择国家或城市后点击「一键优选家宽并锁定连接」。")
                    .font(.subheadline)
                    .foregroundStyle(.secondary)
            }
        } header: {
            Text(vm.vpn.vpnSupported ? "3. 已锁定家宽与系统 VPN 代理" : "3. 已锁定家宽与一键导出")
        } footer: {
            if let err = vm.vpn.lastError {
                Text(err).foregroundColor(.red)
            }
        }
    }
}

private struct FavoritesSectionView: View {
    @EnvironmentObject var vm: AppViewModel

    var body: some View {
        Section {
            if vm.favorites.isEmpty {
                Text("暂无收藏节点，每次优选锁定后会自动保存。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(vm.favorites.prefix(10)) { fav in
                    HStack {
                        VStack(alignment: .leading, spacing: 2) {
                            Text("\(CountryCatalog.flagEmoji(fav.countryCode)) \(fav.lastIp)")
                                .font(.caption.monospaced().bold())
                            Text("\(fav.isp ?? "住宅") · \(fav.purityTier) (\(fav.purityScore))")
                                .font(.caption2)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        Button("秒回连") {
                            Task { await vm.reconnectFavorite(fav) }
                        }
                        .font(.caption.weight(.semibold))
                        .buttonStyle(.borderedProminent)
                    }
                    .swipeActions {
                        Button("删除", role: .destructive) { vm.removeFavorite(fav.providerClientId) }
                    }
                }
            }
        } header: {
            Text("4. 家宽收藏夹（\(vm.favorites.count) 条 · 一键秒回连）")
        }
    }
}

private struct LogsSectionView: View {
    @EnvironmentObject var vm: AppViewModel

    var body: some View {
        Section {
            if vm.logs.isEmpty {
                Text("等待任务启动…")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            } else {
                ForEach(vm.logs.suffix(40).reversed()) { item in
                    HStack(alignment: .top, spacing: 6) {
                        Text(item.time, format: .dateTime.hour().minute().second())
                            .font(.caption2.monospaced())
                            .foregroundStyle(.secondary)
                        Text(item.message)
                            .font(.caption.monospaced())
                            .foregroundColor(colorForLevel(item.level))
                    }
                }
            }
        } header: {
            HStack {
                Text("5. 实时优选日志")
                Spacer()
                if !vm.logs.isEmpty {
                    Button("清空") { vm.logs.removeAll() }
                        .font(.caption)
                }
            }
        }
    }

    private func colorForLevel(_ lvl: String) -> Color {
        switch lvl {
        case "ok": return .green
        case "warn": return .orange
        case "error": return .red
        default: return .primary
        }
    }
}

private func formatBytes(_ b: Int64) -> String {
    let units = ["B", "KB", "MB", "GB"]
    var val = Double(max(0, b))
    var i = 0
    while val >= 1024 && i < units.count - 1 {
        val /= 1024
        i += 1
    }
    return i == 0 ? "\(Int(val)) B" : String(format: "%.1f %@", val, units[i])
}

private struct TagBadge: View {
    let text: String
    let tint: Color

    var body: some View {
        Text(text)
            .font(.caption2.weight(.semibold))
            .padding(.horizontal, 7)
            .padding(.vertical, 3)
            .background(tint.opacity(0.15))
            .foregroundColor(tint)
            .clipShape(RoundedRectangle(cornerRadius: 6))
    }
}

private struct AuthSheetView: View {
    @EnvironmentObject var vm: AppViewModel
    @Environment(\.dismiss) var dismiss
    @State private var mode = 3
    @State private var userAuth = ""
    @State private var password = ""
    @State private var code = ""
    @State private var apiKey = ""
    @State private var saveAsApiKey = true
    @State private var busy = false

    var body: some View {
        NavigationStack {
            Form {
                Picker("登录方式", selection: $mode) {
                    Text("密码").tag(3)
                    Text("授权码").tag(0)
                    Text("API Key").tag(1)
                    Text("建号").tag(2)
                }
                .pickerStyle(.segmented)

                if mode == 3 {
                    Section("使用 ur.io 邮箱/用户名和密码登录") {
                        TextField("邮箱或用户名", text: $userAuth)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        SecureField("密码", text: $password)
                        Toggle("自动换取长期 API Key 并存入 Keychain", isOn: $saveAsApiKey)
                        Button("登录并连接账号") {
                            busy = true
                            Task {
                                await vm.loginWithPassword(userAuth, password: password, saveAsApiKey: saveAsApiKey)
                                busy = false
                                if vm.isAuthenticated { dismiss() }
                            }
                        }
                        .disabled(busy || userAuth.trimmingCharacters(in: .whitespaces).isEmpty || password.isEmpty)
                    }
                } else if mode == 0 {
                    Section("在 ur.io/app/account/settings 生成授权码") {
                        TextField("粘贴 URnetwork 授权码", text: $code)
                            .textInputAutocapitalization(.never)
                            .autocorrectionDisabled()
                        Toggle("自动换取长期 API Key 并存入 Keychain", isOn: $saveAsApiKey)
                        Button("连接账号") {
                            busy = true
                            Task {
                                await vm.loginWithAuthCode(code, saveAsApiKey: saveAsApiKey)
                                busy = false
                                if vm.isAuthenticated { dismiss() }
                            }
                        }
                        .disabled(busy || code.trimmingCharacters(in: .whitespaces).isEmpty)
                    }
                } else if mode == 1 {
                    Section("长期 API Key") {
                        SecureField("粘贴 URnetwork API Key", text: $apiKey)
                        Button("验证并加入账号池") {
                            busy = true
                            Task {
                                await vm.loginWithApiKey(apiKey)
                                busy = false
                                if vm.isAuthenticated { dismiss() }
                            }
                        }
                        .disabled(busy || apiKey.trimmingCharacters(in: .whitespaces).isEmpty)
                    }
                } else {
                    Section("一键自动生成免费账号") {
                        Text("自动创建 URnetwork 免费账号并换取长期 API Key 存入 Keychain，可用于多账号加速抽卡。")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        Button("✨ 一键生成免费小号") {
                            busy = true
                            Task {
                                await vm.autoCreateFreeAccount()
                                busy = false
                                if vm.isAuthenticated { dismiss() }
                            }
                        }
                        .disabled(busy)
                    }
                }
            }
            .navigationTitle("连接 / 添加账号")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
            }
        }
    }
}

private struct CountryPickerSheet: View {
    @EnvironmentObject var vm: AppViewModel
    @Environment(\.dismiss) var dismiss

    var body: some View {
        NavigationStack {
            List {
                if !vm.searchText.trimmingCharacters(in: .whitespaces).isEmpty {
                    Button {
                        Task { await vm.searchCityLocations(query: vm.searchText) }
                    } label: {
                        HStack {
                            Label("在线搜索州/省/城市「\(vm.searchText)」", systemImage: "globe.americas.fill")
                            Spacer()
                            if vm.isSearchingCity { ProgressView() }
                        }
                    }
                }

                ForEach(vm.filteredCountries) { c in
                    Button {
                        vm.selectedCountry = c
                        dismiss()
                    } label: {
                        HStack {
                            Text(c.displayTitle).foregroundStyle(.primary)
                            Spacer()
                            if vm.selectedCountry?.id == c.id {
                                Image(systemName: "checkmark").foregroundColor(.accentColor)
                            }
                        }
                    }
                }
            }
            .searchable(text: $vm.searchText, prompt: "搜索国家/州/城市（如 California / Tokyo）")
            .navigationTitle("选择国家 / 城市")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
            }
        }
    }
}

private struct ExportSheetView: View {
    let locked: LockedResidentialResult
    let pool: [LockedResidentialResult]
    @Environment(\.dismiss) var dismiss
    @State private var copiedTag: String?

    var body: some View {
        NavigationStack {
            List {
                exportRow(title: "小火箭 HTTPS 节点链接", value: ProxyExporter.shadowrocketNodeUri(locked))
                exportRow(title: "HTTPS 代理地址", value: ProxyExporter.httpsProxyUrl(locked))
                if locked.proxy.httpProxyPort > 0 {
                    DisclosureGroup("兼容模式 · HTTP（认证信息未加密）") {
                        exportRow(title: "HTTP 代理地址", value: locked.proxy.basicHttpUrl)
                    }
                }
                exportRow(title: "标准节点 URI (含备注)", value: ProxyExporter.standardUriLine(locked))
                exportRow(title: "完整 Clash / Stash YAML (\(max(1, pool.count)) 节点)", value: ProxyExporter.clashYamlPool(pool.isEmpty ? [locked] : pool))
                exportRow(title: "Base64 聚合订阅", value: ProxyExporter.base64SubscriptionPool(pool.isEmpty ? [locked] : pool))
                exportRow(title: "Surge 节点行", value: ProxyExporter.surgeLine(locked))
                exportRow(title: "Loon 节点行", value: ProxyExporter.loonLine(locked))
                exportRow(title: "Quantumult X 节点行", value: ProxyExporter.quantumultXLine(locked))
                exportRow(title: "Sing-box Outbounds JSON", value: ProxyExporter.singBoxJson(pool.isEmpty ? [locked] : pool))
            }
            .navigationTitle("导出代理配置")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("完成") { dismiss() } }
            }
        }
    }

    @ViewBuilder
    private func exportRow(title: String, value: String) -> some View {
        if value.isEmpty {
            Text("\(title) 缺少有效的 HTTPS 地址，请重新优选节点").foregroundStyle(.secondary)
        } else {
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text(title).font(.subheadline.bold())
                    Spacer()
                    Button(copiedTag == title ? "已复制 ✓" : "复制") {
                        #if canImport(UIKit)
                        UIPasteboard.general.string = value
                        #endif
                        copiedTag = title
                    }
                    .buttonStyle(.bordered)
                    .font(.caption)
                }
                Text(value)
                    .font(.caption2.monospaced())
                    .foregroundStyle(.secondary)
                    .lineLimit(4)
            }
            .padding(.vertical, 4)
        }
    }
}
