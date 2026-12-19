import Foundation
import Network
import NetworkExtension

/// Native iOS NetworkExtension PacketTunnelProvider.
/// Binds strictly to 127.0.0.1:<ephemeral> inside the extension process, transparently injects
/// URnetwork's preemptive Proxy-Authorization header upstream, and attaches NEProxySettings so
/// iOS system HTTP/HTTPS traffic flows cleanly through the locked residential IP with zero auth popups.
final class PacketTunnelProvider: NEPacketTunnelProvider {
    private var listener: NWListener?
    private let queue = DispatchQueue(label: "com.urhomeproxy.tunnel.relay", qos: .userInitiated)
    private let statsLock = NSLock()
    private var upstreamHost = ""
    private var upstreamPort: UInt16 = 0
    private var authHeader = ""
    private var lockedIp = ""
    private var killSwitchBlocked = false
    private var activeConnections = 0
    private var bytesUp: Int64 = 0
    private var bytesDown: Int64 = 0

    override func startTunnel(options: [String: NSObject]?, completionHandler: @escaping (Error?) -> Void) {
        guard let proto = protocolConfiguration as? NETunnelProviderProtocol,
              let cfg = proto.providerConfiguration,
              let host = cfg["proxy_host"] as? String, !host.isEmpty,
              let portInt = cfg["proxy_port"] as? Int, portInt > 0 && portInt <= 65535,
              let token = cfg["auth_token"] as? String, !token.isEmpty else {
            completionHandler(NSError(
                domain: "URHomeProxyTunnel",
                code: 1,
                userInfo: [NSLocalizedDescriptionKey: "缺少已锁定的家宽代理配置，请先在主 App 中优选家宽"]
            ))
            return
        }

        self.upstreamHost = host
        self.upstreamPort = UInt16(portInt)
        self.authHeader = "Basic " + Data("\(token):x".utf8).base64EncodedString()
        self.lockedIp = (cfg["locked_ip"] as? String) ?? ""
        let globalMode = (cfg["global_mode"] as? Bool) ?? false

        do {
            let params = NWParameters.tcp
            params.allowLocalEndpointReuse = true
            // Strictly bind loopback only (never expose proxy on Wi-Fi or trigger Local Network prompt)
            params.requiredLocalEndpoint = NWEndpoint.hostPort(host: .ipv4(.loopback), port: .any)

            let nwListener = try NWListener(using: params)
            self.listener = nwListener

            var completed = false
            nwListener.stateUpdateHandler = { [weak self] state in
                guard let self else { return }
                switch state {
                case .ready:
                    guard !completed, let localPort = nwListener.port?.rawValue else { return }
                    completed = true
                    self.applyNetworkSettings(localProxyPort: Int(localPort), globalMode: globalMode, completion: completionHandler)
                case .failed(let err):
                    if !completed {
                        completed = true
                        completionHandler(err)
                    }
                default:
                    break
                }
            }

            nwListener.newConnectionHandler = { [weak self] clientConn in
                self?.handleClientConnection(clientConn)
            }
            nwListener.start(queue: queue)
        } catch {
            completionHandler(error)
        }
    }

    override func stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void) {
        listener?.cancel()
        listener = nil
        completionHandler()
    }

    override func handleAppMessage(_ messageData: Data, completionHandler: ((Data?) -> Void)?) {
        let cmd = String(data: messageData, encoding: .utf8) ?? ""
        statsLock.lock()
        if cmd == "block" { killSwitchBlocked = true }
        else if cmd == "unblock" { killSwitchBlocked = false }
        let payload: [String: Any] = [
            "locked_ip": lockedIp,
            "kill_switch_blocked": killSwitchBlocked,
            "active_connections": activeConnections,
            "bytes_up": bytesUp,
            "bytes_down": bytesDown
        ]
        statsLock.unlock()
        let data = try? JSONSerialization.data(withJSONObject: payload)
        completionHandler?(data)
    }

    private func isBlockedByKillSwitch() -> Bool {
        statsLock.lock()
        defer { statsLock.unlock() }
        return killSwitchBlocked
    }

    private func applyNetworkSettings(localProxyPort: Int, globalMode: Bool, completion: @escaping (Error?) -> Void) {
        let settings = NEPacketTunnelNetworkSettings(tunnelRemoteAddress: "127.0.0.1")

        let ipv4 = NEIPv4Settings(addresses: ["198.18.0.1"], subnetMasks: ["255.255.255.0"])
        ipv4.includedRoutes = [NEIPv4Route(destinationAddress: "198.18.0.0", subnetMask: "255.255.255.0")]
        settings.ipv4Settings = ipv4
        settings.mtu = 1400

        let proxy = NEProxySettings()
        let server = NEProxyServer(address: "127.0.0.1", port: localProxyPort)
        proxy.httpEnabled = true
        proxy.httpServer = server
        proxy.httpsEnabled = true
        proxy.httpsServer = server
        proxy.matchDomains = [""]

        var exceptions = [
            "localhost", "127.0.0.1", "*.local",
            "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16",
            "api.bringyour.com", "*.bringyour.com", "ur.io"
        ]
        if !globalMode {
            exceptions += [
                "*.cn", "*.baidu.com", "*.qq.com", "*.weixin.qq.com",
                "*.taobao.com", "*.tmall.com", "*.alipay.com", "*.jd.com",
                "*.bilibili.com", "*.douyin.com", "*.163.com", "*.zhihu.com",
                "*.xiaohongshu.com", "*.meituan.com"
            ]
        }
        proxy.exceptionList = exceptions
        settings.proxySettings = proxy

        setTunnelNetworkSettings(settings) { err in
            completion(err)
        }
    }

    // MARK: - Loopback Auth-Injecting HTTP CONNECT Relay

    private func handleClientConnection(_ client: NWConnection) {
        adjustActive(delta: 1)
        client.start(queue: queue)
        readHttpRequestHead(from: client, buffer: Data()) { [weak self] headData, leftover in
            guard let self else { client.cancel(); return }
            guard let headData, !headData.isEmpty,
                  let headText = String(data: headData, encoding: .isoLatin1) else {
                self.closePair(client, nil)
                return
            }
            let lines = headText.components(separatedBy: "\r\n")
            guard let first = lines.first else { self.closePair(client, nil); return }
            let parts = first.split(separator: " ")
            guard parts.count >= 3 else { self.closePair(client, nil); return }
            let method = String(parts[0]).uppercased()
            let target = String(parts[1])

            if isBlockedByKillSwitch() {
                let blocked = Data("HTTP/1.1 503 Kill Switch Active\r\nConnection: close\r\n\r\n".utf8)
                client.send(content: blocked, completion: .contentProcessed { _ in
                    self.closePair(client, nil)
                })
                return
            }

            if method == "CONNECT" {
                self.openUpstreamConnect(client: client, authority: target, leftover: leftover)
            } else {
                self.forwardPlainHttp(client: client, lines: lines, leftover: leftover)
            }
        }
    }

    private func openUpstreamConnect(client: NWConnection, authority: String, leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else {
            closePair(client, nil)
            return
        }
        let upstream = NWConnection(host: NWEndpoint.Host(upstreamHost), port: upPort, using: .tcp)
        upstream.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready:
                let connectFrame =
                    "CONNECT \(authority) HTTP/1.1\r\n" +
                    "Host: \(authority)\r\n" +
                    "Proxy-Authorization: \(self.authHeader)\r\n" +
                    "Proxy-Connection: keep-alive\r\n\r\n"
                upstream.send(content: Data(connectFrame.utf8), completion: .contentProcessed { err in
                    if err != nil { self.closePair(client, upstream); return }
                    self.readHttpRequestHead(from: upstream, buffer: Data()) { respHead, upLeftover in
                        guard let respHead,
                              let line = String(data: respHead, encoding: .isoLatin1)?.components(separatedBy: "\r\n").first,
                              line.contains(" 200 ") else {
                            let fail = Data("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n".utf8)
                            client.send(content: fail, completion: .contentProcessed { _ in
                                self.closePair(client, upstream)
                            })
                            return
                        }
                        let ok = Data("HTTP/1.1 200 Connection Established\r\n\r\n".utf8)
                        client.send(content: ok, completion: .contentProcessed { sendErr in
                            if sendErr != nil { self.closePair(client, upstream); return }
                            if !leftover.isEmpty {
                                self.addBytes(up: leftover.count, down: 0)
                                upstream.send(content: leftover, completion: .idempotent)
                            }
                            if !upLeftover.isEmpty {
                                self.addBytes(up: 0, down: upLeftover.count)
                                client.send(content: upLeftover, completion: .idempotent)
                            }
                            self.pipe(from: client, to: upstream, isUpload: true, peerToRelease: true)
                            self.pipe(from: upstream, to: client, isUpload: false, peerToRelease: false)
                        })
                    }
                })
            case .failed:
                self.closePair(client, upstream)
            default:
                break
            }
        }
        upstream.start(queue: queue)
    }

    private func forwardPlainHttp(client: NWConnection, lines: [String], leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else { closePair(client, nil); return }
        let upstream = NWConnection(host: NWEndpoint.Host(upstreamHost), port: upPort, using: .tcp)
        upstream.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready:
                var rebuilt = [lines[0], "Proxy-Authorization: \(self.authHeader)"]
                for line in lines.dropFirst() where !line.isEmpty {
                    if !line.lowercased().hasPrefix("proxy-authorization:") {
                        rebuilt.append(line)
                    }
                }
                let reqBytes = Data((rebuilt.joined(separator: "\r\n") + "\r\n\r\n").utf8) + leftover
                self.addBytes(up: reqBytes.count, down: 0)
                upstream.send(content: reqBytes, completion: .contentProcessed { err in
                    if err != nil { self.closePair(client, upstream); return }
                    self.pipe(from: client, to: upstream, isUpload: true, peerToRelease: true)
                    self.pipe(from: upstream, to: client, isUpload: false, peerToRelease: false)
                })
            case .failed:
                self.closePair(client, upstream)
            default:
                break
            }
        }
        upstream.start(queue: queue)
    }

    private func readHttpRequestHead(from conn: NWConnection, buffer: Data, completion: @escaping (Data?, Data) -> Void) {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 8192) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            var acc = buffer
            if let data { acc.append(data) }
            if let sep = acc.range(of: Data("\r\n\r\n".utf8)) {
                let head = Data(acc[..<sep.lowerBound])
                let rest = Data(acc[sep.upperBound...])
                completion(head, rest)
                return
            }
            if isComplete || error != nil || acc.count > 32768 {
                completion(nil, Data())
                return
            }
            self.readHttpRequestHead(from: conn, buffer: acc, completion: completion)
        }
    }

    private func pipe(from src: NWConnection, to dst: NWConnection, isUpload: Bool, peerToRelease: Bool) {
        src.receive(minimumIncompleteLength: 1, maximumLength: 16384) { [weak self] data, _, isComplete, error in
            guard let self else { src.cancel(); dst.cancel(); return }
            if let data, !data.isEmpty {
                self.addBytes(up: isUpload ? data.count : 0, down: isUpload ? 0 : data.count)
                dst.send(content: data, completion: .contentProcessed { sendErr in
                    if sendErr != nil || isComplete || error != nil {
                        if peerToRelease { self.closePair(src, dst) }
                        else { src.cancel(); dst.cancel() }
                    } else {
                        self.pipe(from: src, to: dst, isUpload: isUpload, peerToRelease: peerToRelease)
                    }
                })
            } else {
                if peerToRelease { self.closePair(src, dst) }
                else { src.cancel(); dst.cancel() }
            }
        }
    }

    private func closePair(_ client: NWConnection, _ upstream: NWConnection?) {
        client.cancel()
        upstream?.cancel()
        adjustActive(delta: -1)
    }

    private func adjustActive(delta: Int) {
        statsLock.lock()
        activeConnections = max(0, activeConnections + delta)
        statsLock.unlock()
    }

    private func addBytes(up: Int, down: Int) {
        statsLock.lock()
        bytesUp += Int64(up)
        bytesDown += Int64(down)
        statsLock.unlock()
    }
}
