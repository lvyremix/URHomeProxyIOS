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
                // Section 1: Account
                Section {
                    HStack {
                        VStack(alignment: .leading, spacing: 4) {
                            Text(vm.isAuthenticated ? "URnetwork 已连接" : "未连接 URnetwork 账号")
                                .font(.headline)
                            Text(vm.isAuthenticated
                                 ? (vm.planPro ? "Pro 套餐 · 20 槽位 · Keychain 加密" : "免费版 · 1 槽位 · 5次/分钟 · Keychain 加密")
                                 : "粘贴 ur.io 授权码或 API Key 开始优选")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                        Spacer()
                        if vm.isAuthenticated {
                            Button("退出", role: .destructive) { vm.logout() }
                                .buttonStyle(.bordered)
                        } else {
                            Button("登录账号") { showAuthSheet = true }
                                .buttonStyle(.borderedProminent)
                        }
                    }

                    if vm.isAuthenticated {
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
                    Text("1. 账号连接")
                }

                // Section 2: Country & Residential Criteria
                Section {
                    Button {
                        showCountryPicker = true
                    } label: {
                        HStack {
                            Text("目标国家")
                                .foregroundStyle(.primary)
                            Spacer()
                            if let c = vm.selectedCountry {
                                Text("\(c.flag) \(c.chineseName) (\(c.providerCount))")
                                    .foregroundStyle(.secondary)
                            } else {
                                Text("加载中…").foregroundStyle(.secondary)
                            }
                            Image(systemName: "chevron.right")
                                .font(.caption)
                                .foregroundStyle(.tertiary)
                        }
                    }

                    ScrollView(.horizontal, showsIndicators: false) {
                        HStack(spacing: 8) {
                            ForEach(vm.countries.filter { $0.pinned }) { c in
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

                    DisclosureGroup("高级锁定与筛选参数") {
                        Toggle("固定节点锁定（推荐）", isOn: $vm.fixedProviderMode)
                        Toggle("严选原生 IP（排除广播 IP）", isOn: $vm.strictNative)
                        Toggle("锁定后自动启动系统 VPN", isOn: $vm.autoConnectVpn)
                        Stepper("风险分上限：≤ \(vm.fraudMax)", value: $vm.fraudMax, in: 0...100, step: 5)
                        Stepper("延迟上限：≤ \(vm.latencyMaxMs)ms", value: $vm.latencyMaxMs, in: 500...10000, step: 500)
                        Stepper("最大尝试次数：\(vm.maxAttempts)", value: $vm.maxAttempts, in: 1...100, step: 5)
                        Stepper("防漂移复测等待：\(vm.confirmWaitSec)s", value: $vm.confirmWaitSec, in: 0...60, step: 3)
                        HStack {
                            Text("已缓存跳过节点：\(vm.cachedBadCount) 条")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                            Spacer()
                            Button("清空缓存") { vm.clearCache() }
                                .font(.caption)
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
                    Text("2. 国家选择与自动优选")
                }

                // Section 3: Locked Residential Proxy + System VPN
                Section {
                    if let locked = vm.lockedResult {
                        VStack(alignment: .leading, spacing: 8) {
                            HStack {
                                Label(
                                    locked.isNative == true ? "已锁定原生住宅家宽" : "已锁定住宅家宽",
                                    systemImage: "checkmark.seal.fill"
                                )
                                .font(.caption.bold())
                                .foregroundColor(.green)
                                Spacer()
                                Text("纯净度 \(locked.purityScore)/100 · \(Int(locked.latencyMs))ms")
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

                            if vm.vpn.isConnected {
                                Text("隧道实时统计：\(vm.vpn.stats.activeConnections) 连接 · ↑ \(formatBytes(vm.vpn.stats.bytesUp)) · ↓ \(formatBytes(vm.vpn.stats.bytesDown))")
                                    .font(.caption2.monospaced())
                                    .foregroundStyle(.secondary)
                            }
                        }
                        .padding(.vertical, 4)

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

                        Button {
                            Task { await vm.verifyLockedIpDrift() }
                        } label: {
                            Label("立即复测锁定 IP 是否漂移", systemImage: "arrow.triangle.2.circlepath")
                        }

                        if let srUrl = ProxyExporter.shadowrocketDeepLink(locked) {
                            Link(destination: srUrl) {
                                Label("一键导入小火箭 (Shadowrocket)", systemImage: "paperplane.fill")
                            }
                        }

                        Button {
                            showExportSheet = true
                        } label: {
                            Label("复制 Clash / Surge / Loon / QX 配置", systemImage: "doc.on.doc")
                        }
                    } else {
                        Text("尚未锁定家宽节点。选择国家后点击上方「一键优选家宽并锁定连接」。")
                            .font(.subheadline)
                            .foregroundStyle(.secondary)
                    }
                } header: {
                    Text("3. 已锁定家宽与系统 VPN 代理")
                } footer: {
                    if let err = vm.vpn.lastError {
                        Text(err).foregroundColor(.red)
                    }
                }

                // Section 4: Live Screening Logs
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
                        Text("4. 实时优选日志")
                        Spacer()
                        if !vm.logs.isEmpty {
                            Button("清空") { vm.logs.removeAll() }
                                .font(.caption)
                        }
                    }
                }
            }
            .navigationTitle("URHomeProxy 家宽")
            .sheet(isPresented: $showAuthSheet) { AuthSheetView() }
            .sheet(isPresented: $showCountryPicker) { CountryPickerSheet() }
            .sheet(isPresented: $showExportSheet) {
                if let locked = vm.lockedResult {
                    ExportSheetView(locked: locked)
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

    private func colorForLevel(_ lvl: String) -> Color {
        switch lvl {
        case "ok": return .green
        case "warn": return .orange
        case "error": return .red
        default: return .primary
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
    @State private var mode = 0
    @State private var code = ""
    @State private var apiKey = ""
    @State private var saveAsApiKey = true
    @State private var busy = false

    var body: some View {
        NavigationStack {
            Form {
                Picker("登录方式", selection: $mode) {
                    Text("授权码（推荐）").tag(0)
                    Text("API Key").tag(1)
                    Text("访客试用").tag(2)
                }
                .pickerStyle(.segmented)

                if mode == 0 {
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
                        Button("验证并连接") {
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
                    Section("一键匿名访客") {
                        Text("尝试直接申请 URnetwork 匿名访客凭证；若官方限制访客代理槽位，请使用免费账号授权码。")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        Button("一键开通访客身份") {
                            busy = true
                            Task {
                                await vm.loginAsGuest()
                                busy = false
                                if vm.isAuthenticated { dismiss() }
                            }
                        }
                        .disabled(busy)
                    }
                }
            }
            .navigationTitle("连接 URnetwork")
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
            List(vm.filteredCountries) { c in
                Button {
                    vm.selectedCountry = c
                    dismiss()
                } label: {
                    HStack {
                        Text(c.displayTitle)
                            .foregroundStyle(.primary)
                        Spacer()
                        if vm.selectedCountry?.id == c.id {
                            Image(systemName: "checkmark").foregroundColor(.accentColor)
                        }
                    }
                }
            }
            .searchable(text: $vm.searchText, prompt: "搜索国家中文名或代码（如 US / 日本）")
            .navigationTitle("选择目标国家")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("关闭") { dismiss() } }
            }
        }
    }
}

private struct ExportSheetView: View {
    let locked: LockedResidentialResult
    @Environment(\.dismiss) var dismiss
    @State private var copiedTag: String?

    var body: some View {
        NavigationStack {
            List {
                exportRow(title: "HTTPS 代理地址", value: ProxyExporter.httpsProxyUrl(locked))
                exportRow(title: "HTTP Basic 地址", value: locked.proxy.basicHttpUrl)
                exportRow(title: "Clash / Stash YAML", value: ProxyExporter.clashYaml(locked))
                exportRow(title: "Surge 节点行", value: ProxyExporter.surgeLine(locked))
                exportRow(title: "Loon 节点行", value: ProxyExporter.loonLine(locked))
                exportRow(title: "Quantumult X 节点行", value: ProxyExporter.quantumultXLine(locked))
            }
            .navigationTitle("导出家宽代理配置")
            .toolbar {
                ToolbarItem(placement: .cancellationAction) { Button("完成") { dismiss() } }
            }
        }
    }

    private func exportRow(title: String, value: String) -> some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack {
                Text(title).font(.headline)
                Spacer()
                Button(copiedTag == title ? "已复制 ✓" : "复制") {
                    #if canImport(UIKit)
                    UIPasteboard.general.string = value
                    #endif
                    copiedTag = title
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
            }
            Text(value)
                .font(.caption2.monospaced())
                .foregroundStyle(.secondary)
                .lineLimit(3)
        }
        .padding(.vertical, 4)
    }
}
