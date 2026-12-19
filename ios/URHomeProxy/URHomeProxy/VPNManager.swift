import Foundation
import NetworkExtension
import Combine

public struct TunnelTrafficStats: Sendable {
    public let activeConnections: Int
    public let bytesUp: Int64
    public let bytesDown: Int64
}

@MainActor
public final class VPNManager: ObservableObject {
    @Published public private(set) var status: NEVPNStatus = .disconnected
    @Published public private(set) var lastError: String?
    @Published public private(set) var stats = TunnelTrafficStats(activeConnections: 0, bytesUp: 0, bytesDown: 0)

    private var manager: NETunnelProviderManager?
    private var observer: Any?
    private var statsTimer: Timer?

    public init() {
        observer = NotificationCenter.default.addObserver(
            forName: .NEVPNStatusDidChange,
            object: nil,
            queue: .main
        ) { [weak self] note in
            guard let self, let conn = note.object as? NEVPNConnection else { return }
            Task { @MainActor in
                self.status = conn.status
                self.updateStatsPolling()
            }
        }
        Task { await loadManager() }
    }

    deinit {
        statsTimer?.invalidate()
        if let observer { NotificationCenter.default.removeObserver(observer) }
    }

    public var isConnected: Bool { status == .connected || status == .connecting }

    public var statusText: String {
        switch status {
        case .connected: return "VPN 家宽代理已连接"
        case .connecting: return "正在建立家宽隧道…"
        case .disconnecting: return "正在断开…"
        case .reasserting: return "正在重连…"
        case .invalid: return "未配置 VPN"
        default: return "VPN 未连接"
        }
    }

    public func loadManager() async {
        do {
            let managers = try await NETunnelProviderManager.loadAllFromPreferences()
            if let existing = managers.first {
                self.manager = existing
                self.status = existing.connection.status
                self.updateStatsPolling()
            }
        } catch {
            self.lastError = error.localizedDescription
        }
    }

    public func connect(using locked: LockedResidentialResult, globalMode: Bool = false) async {
        lastError = nil
        do {
            let mgr = try await ensureManager()
            let proto = NETunnelProviderProtocol()
            proto.providerBundleIdentifier = AppGroupConfig.tunnelBundleId
            proto.serverAddress = "\(locked.proxy.proxyHost):\(locked.proxy.httpProxyPort)"
            proto.providerConfiguration = [
                "proxy_host": locked.proxy.proxyHost,
                "proxy_port": locked.proxy.httpProxyPort,
                "auth_token": locked.proxy.authToken,
                "locked_ip": locked.ip,
                "country": locked.countryName,
                "global_mode": globalMode
            ]

            mgr.protocolConfiguration = proto
            mgr.localizedDescription = "URHomeProxy · \(locked.countryName)家宽 (\(locked.ip))"
            mgr.isEnabled = true

            try await mgr.saveToPreferences()
            try await mgr.loadFromPreferences()
            try mgr.connection.startVPNTunnel()
            self.manager = mgr
            self.status = mgr.connection.status
            self.updateStatsPolling()
        } catch {
            self.lastError = "启动 iOS 系统代理隧道失败：\(error.localizedDescription)"
        }
    }

    public func disconnect() {
        manager?.connection.stopVPNTunnel()
        status = .disconnected
        stats = TunnelTrafficStats(activeConnections: 0, bytesUp: 0, bytesDown: 0)
        updateStatsPolling()
    }

    private func updateStatsPolling() {
        statsTimer?.invalidate()
        statsTimer = nil
        guard status == .connected else { return }
        statsTimer = Timer.scheduledTimer(withTimeInterval: 2.0, repeats: true) { [weak self] _ in
            Task { @MainActor in
                self?.pollTunnelStats()
            }
        }
    }

    private func pollTunnelStats() {
        guard let session = manager?.connection as? NETunnelProviderSession,
              status == .connected else { return }
        try? session.sendProviderMessage(Data("stats".utf8)) { [weak self] response in
            guard let response,
                  let dict = try? JSONSerialization.jsonObject(with: response) as? [String: Any] else { return }
            let active = (dict["active_connections"] as? Int) ?? 0
            let up = (dict["bytes_up"] as? Int64) ?? Int64((dict["bytes_up"] as? Int) ?? 0)
            let down = (dict["bytes_down"] as? Int64) ?? Int64((dict["bytes_down"] as? Int) ?? 0)
            Task { @MainActor in
                self?.stats = TunnelTrafficStats(activeConnections: active, bytesUp: up, bytesDown: down)
            }
        }
    }

    private func ensureManager() async throws -> NETunnelProviderManager {
        if let manager { return manager }
        let managers = try await NETunnelProviderManager.loadAllFromPreferences()
        if let first = managers.first {
            self.manager = first
            return first
        }
        let created = NETunnelProviderManager()
        self.manager = created
        return created
    }
}
