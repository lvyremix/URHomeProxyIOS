import Darwin
import Foundation
import Network
import NetworkExtension

/// Non-blocking Darwin loopback client socket for PacketTunnelProvider.
/// Avoids NWListener's `requiredLocalEndpoint` + `.any` POSIX EINVAL (error 22) bug on iOS devices.
private final class TunnelLoopbackSocket {
    private struct WriteItem {
        let data: Data
        var offset: Int
        let completion: ((Bool) -> Void)?
    }

    private let fd: Int32
    private let queue: DispatchQueue
    private var readSource: DispatchSourceRead?
    private var writeSource: DispatchSourceWrite?
    private var activeSources = 0
    private var fdClosed = false
    private var isClosed = false
    private var writeQueue: [WriteItem] = []
    private var readBuffer = Data()
    private var onReadChunk: ((Data?, Bool) -> Void)?
    private var onClosed: (() -> Void)?

    init(fd: Int32, queue: DispatchQueue, onClosed: (() -> Void)? = nil) {
        self.fd = fd
        self.queue = queue
        self.onClosed = onClosed

        var noSig: Int32 = 1
        Darwin.setsockopt(fd, SOL_SOCKET, SO_NOSIGPIPE, &noSig, socklen_t(MemoryLayout<Int32>.size))
        let flags = Darwin.fcntl(fd, F_GETFL, 0)
        if flags >= 0 {
            _ = Darwin.fcntl(fd, F_SETFL, flags | O_NONBLOCK)
        }

        let source = DispatchSource.makeReadSource(fileDescriptor: fd, queue: queue)
        self.readSource = source
        self.activeSources = 1
        source.setEventHandler { [weak self] in
            self?.drainRead()
        }
        source.setCancelHandler { [weak self] in
            self?.sourceDidCancel()
        }
        source.resume()
    }

    func setReadHandler(_ handler: @escaping (Data?, Bool) -> Void) {
        onReadChunk = handler
        if !readBuffer.isEmpty {
            let buffered = readBuffer
            readBuffer.removeAll(keepingCapacity: false)
            handler(buffered, false)
        }
    }

    func clearReadHandler() {
        onReadChunk = nil
    }

    func send(_ data: Data, completion: ((Bool) -> Void)? = nil) {
        guard !isClosed else {
            completion?(false)
            return
        }
        if data.isEmpty {
            completion?(true)
            return
        }
        writeQueue.append(WriteItem(data: data, offset: 0, completion: completion))
        flushWrites()
    }

    func close() {
        guard !isClosed else { return }
        isClosed = true
        onReadChunk = nil
        readBuffer.removeAll(keepingCapacity: false)

        let pending = writeQueue
        writeQueue.removeAll(keepingCapacity: false)

        if let rs = readSource {
            readSource = nil
            rs.cancel()
        }
        if let ws = writeSource {
            writeSource = nil
            ws.cancel()
        }

        for item in pending {
            item.completion?(false)
        }
        let cb = onClosed
        onClosed = nil
        cb?()
    }

    private func drainRead() {
        guard !isClosed else { return }
        var temp = [UInt8](repeating: 0, count: 16384)
        while !isClosed {
            let count = temp.withUnsafeMutableBytes { rawBuf -> Int in
                guard let base = rawBuf.baseAddress else { return -1 }
                return Darwin.recv(fd, base, rawBuf.count, 0)
            }
            if count > 0 {
                let chunk = Data(bytes: temp, count: count)
                if let handler = onReadChunk {
                    handler(chunk, false)
                } else {
                    if readBuffer.count + chunk.count > 1_048_576 {
                        close()
                        return
                    }
                    readBuffer.append(chunk)
                }
            } else if count == 0 {
                if let handler = onReadChunk {
                    onReadChunk = nil
                    handler(nil, true)
                }
                close()
                return
            } else {
                let e = errno
                if e == EAGAIN || e == EWOULDBLOCK { return }
                if e == EINTR { continue }
                if let handler = onReadChunk {
                    onReadChunk = nil
                    handler(nil, true)
                }
                close()
                return
            }
        }
    }

    private func flushWrites() {
        while !isClosed && !writeQueue.isEmpty {
            var item = writeQueue[0]
            let remaining = item.data.count - item.offset
            let written: Int = item.data.withUnsafeBytes { rawBuf in
                guard let base = rawBuf.baseAddress else { return -1 }
                return Darwin.send(fd, base.advanced(by: item.offset), remaining, 0)
            }
            if written > 0 {
                item.offset += written
                if item.offset >= item.data.count {
                    writeQueue.removeFirst()
                    item.completion?(true)
                } else {
                    writeQueue[0] = item
                }
            } else if written < 0 {
                let e = errno
                if e == EINTR { continue }
                if e == EAGAIN || e == EWOULDBLOCK {
                    ensureWriteSource()
                    return
                }
                close()
                return
            } else {
                close()
                return
            }
        }
        if writeQueue.isEmpty, let ws = writeSource {
            writeSource = nil
            ws.cancel()
        }
    }

    private func ensureWriteSource() {
        guard !isClosed, writeSource == nil else { return }
        let source = DispatchSource.makeWriteSource(fileDescriptor: fd, queue: queue)
        self.writeSource = source
        self.activeSources += 1
        source.setEventHandler { [weak self] in
            self?.flushWrites()
        }
        source.setCancelHandler { [weak self] in
            self?.sourceDidCancel()
        }
        source.resume()
    }

    private func sourceDidCancel() {
        activeSources -= 1
        if activeSources <= 0 && !fdClosed {
            fdClosed = true
            Darwin.close(fd)
        }
    }
}

/// Native iOS NetworkExtension PacketTunnelProvider.
/// Binds strictly to 127.0.0.1:<ephemeral> inside the extension process via BSD socket, transparently injects
/// URnetwork's preemptive Proxy-Authorization header upstream, and attaches NEProxySettings so
/// iOS system HTTP/HTTPS traffic flows cleanly through the locked residential IP with zero auth popups.
final class PacketTunnelProvider: NEPacketTunnelProvider {
    private var acceptSource: DispatchSourceRead?
    private let queue = DispatchQueue(label: "com.urhomeproxy.tunnel.relay", qos: .userInitiated)
    private let statsLock = NSLock()
    private var activeClients: [ObjectIdentifier: TunnelLoopbackSocket] = [:]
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
              cfg["upstream_tls"] as? Bool == true,
              let host = cfg["proxy_host"] as? String, !host.isEmpty,
              let portInt = cfg["proxy_port"] as? Int, portInt > 0 && portInt <= 65535,
              let token = cfg["auth_token"] as? String, !token.isEmpty else {
            completionHandler(NSError(
                domain: "URHomeProxyTunnel",
                code: 1,
                userInfo: [NSLocalizedDescriptionKey: "需要 HTTPS 配置，请在主 App 中重新连接节点"]
            ))
            return
        }

        self.upstreamHost = host
        self.upstreamPort = UInt16(portInt)
        self.authHeader = "Basic " + Data("\(token):x".utf8).base64EncodedString()
        self.lockedIp = (cfg["locked_ip"] as? String) ?? ""
        let globalMode = (cfg["global_mode"] as? Bool) ?? false

        let listenFd = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        guard listenFd >= 0 else {
            let e = errno
            completionHandler(NSError(
                domain: "URHomeProxyTunnel",
                code: Int(e),
                userInfo: [NSLocalizedDescriptionKey: "创建隧道本地中继失败：errno=\(e)"]
            ))
            return
        }

        var yes: Int32 = 1
        Darwin.setsockopt(listenFd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        Darwin.setsockopt(listenFd, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = 0
        // Strictly bind loopback only (never expose proxy on Wi-Fi or trigger Local Network prompt)
        addr.sin_addr = in_addr(s_addr: UInt32(0x7f000001).bigEndian)

        let bindOk = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(listenFd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindOk == 0 else {
            let e = errno
            Darwin.close(listenFd)
            completionHandler(NSError(
                domain: "URHomeProxyTunnel",
                code: Int(e),
                userInfo: [NSLocalizedDescriptionKey: "绑定 127.0.0.1 失败：errno=\(e)"]
            ))
            return
        }

        guard Darwin.listen(listenFd, 64) == 0 else {
            let e = errno
            Darwin.close(listenFd)
            completionHandler(NSError(
                domain: "URHomeProxyTunnel",
                code: Int(e),
                userInfo: [NSLocalizedDescriptionKey: "监听隧道本地中继失败：errno=\(e)"]
            ))
            return
        }

        var assigned = sockaddr_in()
        var assignedLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        let nameOk = withUnsafeMutablePointer(to: &assigned) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.getsockname(listenFd, $0, &assignedLen)
            }
        }
        guard nameOk == 0 else {
            let e = errno
            Darwin.close(listenFd)
            completionHandler(NSError(
                domain: "URHomeProxyTunnel",
                code: Int(e),
                userInfo: [NSLocalizedDescriptionKey: "读取隧道本地端口失败：errno=\(e)"]
            ))
            return
        }

        let localPort = Int(UInt16(bigEndian: assigned.sin_port))
        let flags = Darwin.fcntl(listenFd, F_GETFL, 0)
        if flags >= 0 {
            _ = Darwin.fcntl(listenFd, F_SETFL, flags | O_NONBLOCK)
        }

        let source = DispatchSource.makeReadSource(fileDescriptor: listenFd, queue: queue)
        self.acceptSource = source
        source.setCancelHandler {
            Darwin.close(listenFd)
        }
        source.setEventHandler { [weak self] in
            guard let self else { return }
            while true {
                var clientAddr = sockaddr_in()
                var clientLen = socklen_t(MemoryLayout<sockaddr_in>.size)
                let clientFd = withUnsafeMutablePointer(to: &clientAddr) {
                    $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                        Darwin.accept(listenFd, $0, &clientLen)
                    }
                }
                if clientFd < 0 {
                    if errno == EINTR { continue }
                    break
                }
                self.handleClientConnection(fd: clientFd)
            }
        }
        source.resume()

        applyNetworkSettings(localProxyPort: localPort, globalMode: globalMode, completion: completionHandler)
    }

    override func stopTunnel(with reason: NEProviderStopReason, completionHandler: @escaping () -> Void) {
        if let src = acceptSource {
            acceptSource = nil
            src.cancel()
        }
        queue.async { [weak self] in
            guard let self else {
                completionHandler()
                return
            }
            let clients = Array(self.activeClients.values)
            self.activeClients.removeAll()
            for client in clients {
                client.close()
            }
            completionHandler()
        }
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

    private func handleClientConnection(fd: Int32) {
        adjustActive(delta: 1)
        var clientBox: TunnelLoopbackSocket?
        let client = TunnelLoopbackSocket(fd: fd, queue: queue) { [weak self] in
            guard let self else { return }
            if let cb = clientBox {
                self.activeClients.removeValue(forKey: ObjectIdentifier(cb))
            }
            self.adjustActive(delta: -1)
        }
        clientBox = client
        activeClients[ObjectIdentifier(client)] = client

        readHttpRequestHead(from: client) { [weak self] headData, leftover in
            guard let self else { client.close(); return }
            guard let headData, !headData.isEmpty,
                  let headText = String(data: headData, encoding: .isoLatin1) else {
                client.close()
                return
            }
            let lines = headText.components(separatedBy: "\r\n")
            guard let first = lines.first else { client.close(); return }
            let parts = first.split(separator: " ")
            guard parts.count >= 3 else { client.close(); return }
            let method = String(parts[0]).uppercased()
            let target = String(parts[1])

            if isBlockedByKillSwitch() {
                let blocked = Data("HTTP/1.1 503 Kill Switch Active\r\nConnection: close\r\n\r\n".utf8)
                client.send(blocked) { _ in
                    client.close()
                }
                return
            }

            if method == "CONNECT" {
                self.openUpstreamConnect(client: client, authority: target, leftover: leftover)
            } else {
                self.forwardPlainHttp(client: client, lines: lines, leftover: leftover)
            }
        }
    }

    private static func isHttp200StatusLine(_ line: String) -> Bool {
        let parts = line.split(separator: " ", omittingEmptySubsequences: true)
        return parts.count >= 2 && parts[1] == "200"
    }

    private func openUpstreamConnect(client: TunnelLoopbackSocket, authority: String, leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else {
            client.close()
            return
        }
        let upstream = NWConnection(host: NWEndpoint.Host(upstreamHost), port: upPort, using: .tls)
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
                    if err != nil { client.close(); upstream.cancel(); return }
                    self.readHttpRequestHead(from: upstream, buffer: Data()) { respHead, upLeftover in
                        guard let respHead,
                              let line = String(data: respHead, encoding: .isoLatin1)?.components(separatedBy: "\r\n").first,
                              Self.isHttp200StatusLine(line) else {
                            let fail = Data("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n".utf8)
                            client.send(fail) { _ in
                                client.close()
                                upstream.cancel()
                            }
                            return
                        }
                        let ok = Data("HTTP/1.1 200 Connection Established\r\n\r\n".utf8)
                        client.send(ok) { sentOk in
                            guard sentOk else { client.close(); upstream.cancel(); return }
                            if !leftover.isEmpty {
                                self.addBytes(up: leftover.count, down: 0)
                                upstream.send(content: leftover, completion: .idempotent)
                            }
                            if !upLeftover.isEmpty {
                                self.addBytes(up: 0, down: upLeftover.count)
                                client.send(upLeftover)
                            }
                            self.pipe(client: client, upstream: upstream)
                        }
                    }
                })
            case .failed:
                client.close()
                upstream.cancel()
            default:
                break
            }
        }
        upstream.start(queue: queue)
    }

    private func forwardPlainHttp(client: TunnelLoopbackSocket, lines: [String], leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else { client.close(); return }
        let upstream = NWConnection(host: NWEndpoint.Host(upstreamHost), port: upPort, using: .tls)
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
                    if err != nil { client.close(); upstream.cancel(); return }
                    self.pipe(client: client, upstream: upstream)
                })
            case .failed:
                client.close()
                upstream.cancel()
            default:
                break
            }
        }
        upstream.start(queue: queue)
    }

    private func readHttpRequestHead(from client: TunnelLoopbackSocket, completion: @escaping (Data?, Data) -> Void) {
        var acc = Data()
        let delimiter = Data("\r\n\r\n".utf8)
        client.setReadHandler { data, isClosed in
            if let data { acc.append(data) }
            if let sep = acc.range(of: delimiter) {
                let head = Data(acc[..<sep.lowerBound])
                let rest = Data(acc[sep.upperBound...])
                client.clearReadHandler()
                completion(head, rest)
                return
            }
            if isClosed || acc.count > 32768 {
                client.clearReadHandler()
                completion(nil, Data())
            }
        }
    }

    private func readHttpRequestHead(from conn: NWConnection, buffer: Data, completion: @escaping (Data?, Data) -> Void) {
        conn.receive(minimumIncompleteLength: 1, maximumLength: 8192) { [weak self] data, _, isComplete, error in
            guard let self else { return }
            var acc = buffer
            if let data { acc.append(data) }
            if let sep = acc.range(of: Data("\r\n\r\n".utf8)) {
                completion(Data(acc[..<sep.lowerBound]), Data(acc[sep.upperBound...]))
                return
            }
            if isComplete || error != nil || acc.count > 32768 {
                completion(nil, Data())
                return
            }
            self.readHttpRequestHead(from: conn, buffer: acc, completion: completion)
        }
    }

    private func pipe(client: TunnelLoopbackSocket, upstream: NWConnection) {
        client.setReadHandler { [weak self] data, isClosed in
            guard let self else { client.close(); upstream.cancel(); return }
            if let data, !data.isEmpty {
                self.addBytes(up: data.count, down: 0)
                upstream.send(content: data, completion: .contentProcessed { sendErr in
                    if sendErr != nil {
                        client.close()
                        upstream.cancel()
                    }
                })
            } else if isClosed {
                client.close()
                upstream.cancel()
            }
        }
        pipeUpstreamToClient(from: upstream, to: client)
    }

    private func pipeUpstreamToClient(from src: NWConnection, to dst: TunnelLoopbackSocket) {
        src.receive(minimumIncompleteLength: 1, maximumLength: 16384) { [weak self] data, _, isComplete, error in
            guard let self else { src.cancel(); dst.close(); return }
            if let data, !data.isEmpty {
                self.addBytes(up: 0, down: data.count)
                dst.send(data) { sentOk in
                    if !sentOk || isComplete || error != nil {
                        src.cancel()
                        dst.close()
                    } else {
                        self.pipeUpstreamToClient(from: src, to: dst)
                    }
                }
            } else {
                src.cancel()
                dst.close()
            }
        }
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
