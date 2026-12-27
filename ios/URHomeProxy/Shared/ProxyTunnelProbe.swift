import Darwin
import Foundation
import Network

public struct ProxyProbeResult: Sendable {
    public let statusCode: Int
    public let body: String
    public let elapsedMs: Double
}

/// Non-blocking Darwin loopback client socket driven strictly on a single serial DispatchQueue.
/// Avoids NWListener's `requiredLocalEndpoint` + `.any` POSIX EINVAL (error 22) bug on iOS devices.
final class LoopbackClientSocket {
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
                if e == EAGAIN || e == EWOULDBLOCK {
                    return
                }
                if e == EINTR {
                    continue
                }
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
                if e == EINTR {
                    continue
                }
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

/// Race-free ephemeral loopback HTTP CONNECT relay strictly bound to 127.0.0.1 via BSD socket.
/// Injects URnetwork's preemptive Proxy-Authorization: Basic base64(auth_token:x) header upstream
/// so Apple's native URLSession handles TLS 1.3, SNI, HTTP/2, chunking, and concurrent probes cleanly.
public final class LocalProxyBridge: @unchecked Sendable {
    private let acceptSource: DispatchSourceRead
    private let queue: DispatchQueue
    private let stopLock = NSLock()
    private var stopped = false
    private let upstreamHost: String
    private let upstreamPort: UInt16
    private let authHeader: String
    private var activeClients: [ObjectIdentifier: LoopbackClientSocket] = [:]
    public let localPort: Int

    private init(
        acceptSource: DispatchSourceRead,
        queue: DispatchQueue,
        localPort: Int,
        upstreamHost: String,
        upstreamPort: UInt16,
        authHeader: String
    ) {
        self.acceptSource = acceptSource
        self.queue = queue
        self.localPort = localPort
        self.upstreamHost = upstreamHost
        self.upstreamPort = upstreamPort
        self.authHeader = authHeader
    }

    public static func start(upstream: ProxyEndpoint) async throws -> LocalProxyBridge {
        guard let endpoint = upstream.tlsEndpoint, let upPort = UInt16(exactly: endpoint.port) else {
            throw URNetworkError.network("缺少有效的 HTTPS 代理地址，请重新优选节点")
        }

        let listenFd = Darwin.socket(AF_INET, SOCK_STREAM, 0)
        guard listenFd >= 0 else {
            let e = errno
            throw URNetworkError.network("创建本地探测桥 socket 失败：errno=\(e) (\(String(cString: strerror(e))))")
        }

        var yes: Int32 = 1
        Darwin.setsockopt(listenFd, SOL_SOCKET, SO_REUSEADDR, &yes, socklen_t(MemoryLayout<Int32>.size))
        Darwin.setsockopt(listenFd, SOL_SOCKET, SO_NOSIGPIPE, &yes, socklen_t(MemoryLayout<Int32>.size))

        var addr = sockaddr_in()
        addr.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        addr.sin_family = sa_family_t(AF_INET)
        addr.sin_port = 0
        addr.sin_addr = in_addr(s_addr: UInt32(0x7f000001).bigEndian)

        let bindResult = withUnsafePointer(to: &addr) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.bind(listenFd, $0, socklen_t(MemoryLayout<sockaddr_in>.size))
            }
        }
        guard bindResult == 0 else {
            let e = errno
            Darwin.close(listenFd)
            throw URNetworkError.network("绑定 127.0.0.1 失败：errno=\(e) (\(String(cString: strerror(e))))")
        }

        guard Darwin.listen(listenFd, 64) == 0 else {
            let e = errno
            Darwin.close(listenFd)
            throw URNetworkError.network("监听本地探测桥失败：errno=\(e) (\(String(cString: strerror(e))))")
        }

        var assigned = sockaddr_in()
        var assignedLen = socklen_t(MemoryLayout<sockaddr_in>.size)
        let nameResult = withUnsafeMutablePointer(to: &assigned) {
            $0.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                Darwin.getsockname(listenFd, $0, &assignedLen)
            }
        }
        guard nameResult == 0 else {
            let e = errno
            Darwin.close(listenFd)
            throw URNetworkError.network("读取本地探测端口失败：errno=\(e)")
        }

        let boundPort = Int(UInt16(bigEndian: assigned.sin_port))
        guard boundPort > 0 && boundPort <= 65535 else {
            Darwin.close(listenFd)
            throw URNetworkError.network("本地中继端口分配无效：\(boundPort)")
        }

        let flags = Darwin.fcntl(listenFd, F_GETFL, 0)
        if flags >= 0 {
            _ = Darwin.fcntl(listenFd, F_SETFL, flags | O_NONBLOCK)
        }

        let queue = DispatchQueue(label: "com.urhomeproxy.bridge.\(UUID().uuidString)", qos: .userInitiated)
        let acceptSource = DispatchSource.makeReadSource(fileDescriptor: listenFd, queue: queue)
        acceptSource.setCancelHandler {
            Darwin.close(listenFd)
        }

        let bridge = LocalProxyBridge(
            acceptSource: acceptSource,
            queue: queue,
            localPort: boundPort,
            upstreamHost: endpoint.host,
            upstreamPort: upPort,
            authHeader: upstream.basicAuthHeader
        )

        acceptSource.setEventHandler { [weak bridge] in
            guard let bridge else { return }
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
                bridge.handleClient(fd: clientFd)
            }
        }
        acceptSource.resume()
        return bridge
    }

    public func makeURLSession(timeoutSeconds: Double = 10.0) -> URLSession {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = timeoutSeconds
        cfg.timeoutIntervalForResource = timeoutSeconds + 2.0
        cfg.requestCachePolicy = .reloadIgnoringLocalCacheData
        // Use CFNetwork string literal keys so iOS SDK compiles cleanly (kCFNetworkProxiesHTTPSEnable is macOS-only in headers)
        cfg.connectionProxyDictionary = [
            "HTTPEnable": 1,
            "HTTPProxy": "127.0.0.1",
            "HTTPPort": localPort,
            "HTTPSEnable": 1,
            "HTTPSProxy": "127.0.0.1",
            "HTTPSPort": localPort
        ]
        return URLSession(configuration: cfg)
    }

    public func stop() {
        stopLock.lock()
        guard !stopped else {
            stopLock.unlock()
            return
        }
        stopped = true
        stopLock.unlock()

        acceptSource.cancel()
        queue.async { [weak self] in
            guard let self else { return }
            let clients = Array(self.activeClients.values)
            self.activeClients.removeAll()
            for client in clients {
                client.close()
            }
        }
    }

    deinit {
        stopLock.lock()
        let alreadyStopped = stopped
        stopped = true
        stopLock.unlock()
        if !alreadyStopped {
            acceptSource.cancel()
        }
    }

    private func handleClient(fd: Int32) {
        var clientBox: LoopbackClientSocket?
        let client = LoopbackClientSocket(fd: fd, queue: queue) { [weak self] in
            guard let self, let cb = clientBox else { return }
            self.activeClients.removeValue(forKey: ObjectIdentifier(cb))
        }
        clientBox = client
        activeClients[ObjectIdentifier(client)] = client

        readHttpHead(from: client) { [weak self] head, leftover in
            guard let self, let head, !head.isEmpty,
                  let text = String(data: head, encoding: .isoLatin1),
                  let firstLine = text.components(separatedBy: "\r\n").first else {
                client.close()
                return
            }
            let parts = firstLine.split(separator: " ")
            guard parts.count >= 3 else { client.close(); return }
            let method = String(parts[0]).uppercased()
            let target = String(parts[1])

            if method == "CONNECT" {
                self.connectUpstream(client: client, authority: target, leftover: leftover)
            } else {
                self.forwardPlainHttp(client: client, lines: text.components(separatedBy: "\r\n"), leftover: leftover)
            }
        }
    }

    private static func isHttp200StatusLine(_ line: String) -> Bool {
        let parts = line.split(separator: " ", omittingEmptySubsequences: true)
        return parts.count >= 2 && parts[1] == "200"
    }

    private func connectUpstream(client: LoopbackClientSocket, authority: String, leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else {
            client.close()
            return
        }
        let upstream = NWConnection(host: NWEndpoint.Host(upstreamHost), port: upPort, using: .tls)
        upstream.stateUpdateHandler = { [weak self] state in
            guard let self else { return }
            switch state {
            case .ready:
                let req =
                    "CONNECT \(authority) HTTP/1.1\r\n" +
                    "Host: \(authority)\r\n" +
                    "Proxy-Authorization: \(self.authHeader)\r\n" +
                    "Proxy-Connection: keep-alive\r\n\r\n"
                upstream.send(content: Data(req.utf8), completion: .contentProcessed { err in
                    if err != nil { client.close(); upstream.cancel(); return }
                    self.readHttpHead(from: upstream, buffer: Data()) { respHead, upLeftover in
                        guard let respHead,
                              let statusLine = String(data: respHead, encoding: .isoLatin1)?.components(separatedBy: "\r\n").first,
                              Self.isHttp200StatusLine(statusLine) else {
                            let bad = Data("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n".utf8)
                            client.send(bad) { _ in
                                client.close()
                                upstream.cancel()
                            }
                            return
                        }
                        let ok = Data("HTTP/1.1 200 Connection Established\r\n\r\n".utf8)
                        client.send(ok) { sentOk in
                            guard sentOk else { client.close(); upstream.cancel(); return }
                            if !leftover.isEmpty { upstream.send(content: leftover, completion: .idempotent) }
                            if !upLeftover.isEmpty { client.send(upLeftover) }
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

    private func forwardPlainHttp(client: LoopbackClientSocket, lines: [String], leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else {
            client.close()
            return
        }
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
                let data = Data((rebuilt.joined(separator: "\r\n") + "\r\n\r\n").utf8) + leftover
                upstream.send(content: data, completion: .contentProcessed { err in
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

    private func readHttpHead(from client: LoopbackClientSocket, completion: @escaping (Data?, Data) -> Void) {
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

    private func readHttpHead(from conn: NWConnection, buffer: Data, completion: @escaping (Data?, Data) -> Void) {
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
            self.readHttpHead(from: conn, buffer: acc, completion: completion)
        }
    }

    private func pipe(client: LoopbackClientSocket, upstream: NWConnection) {
        client.setReadHandler { data, isClosed in
            if let data, !data.isEmpty {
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

    private func pipeUpstreamToClient(from src: NWConnection, to dst: LoopbackClientSocket) {
        src.receive(minimumIncompleteLength: 1, maximumLength: 16384) { [weak self] data, _, isComplete, error in
            if let data, !data.isEmpty {
                dst.send(data) { sentOk in
                    if !sentOk || isComplete || error != nil {
                        src.cancel()
                        dst.close()
                    } else {
                        self?.pipeUpstreamToClient(from: src, to: dst)
                    }
                }
            } else {
                src.cancel()
                dst.close()
            }
        }
    }
}

public enum ProxyTunnelProbe {
    public static func httpsGet(
        via session: URLSession,
        targetHost: String,
        path: String = "/",
        extraHeaders: [String: String] = [:]
    ) async throws -> ProxyProbeResult {
        guard let url = URL(string: "https://\(targetHost)\(path)") else {
            throw URNetworkError.network("无效目标 URL")
        }
        var req = URLRequest(url: url)
        req.httpMethod = "GET"
        req.setValue("curl/8.7.1", forHTTPHeaderField: "User-Agent")
        for (k, v) in extraHeaders {
            req.setValue(v, forHTTPHeaderField: k)
        }

        let start = CFAbsoluteTimeGetCurrent()
        let (data, response) = try await session.data(for: req)
        let elapsed = (CFAbsoluteTimeGetCurrent() - start) * 1000.0
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        let body = String(data: data, encoding: .utf8) ?? ""
        return ProxyProbeResult(statusCode: status, body: body, elapsedMs: elapsed)
    }

    public static func httpsDownloadBenchmark(
        via session: URLSession,
        targetHost: String = "speed.cloudflare.com",
        path: String = "/__down?bytes=524288"
    ) async -> Double? {
        guard let url = URL(string: "https://\(targetHost)\(path)") else { return nil }
        var req = URLRequest(url: url)
        req.httpMethod = "GET"
        req.timeoutInterval = 12
        let start = CFAbsoluteTimeGetCurrent()
        guard let (data, resp) = try? await session.data(for: req),
              (resp as? HTTPURLResponse)?.statusCode == 200,
              data.count >= 16384 else {
            return nil
        }
        let secs = max(0.05, CFAbsoluteTimeGetCurrent() - start)
        return (Double(data.count) / 1024.0) / secs
    }

    public static func httpsGetViaProxy(
        proxy: ProxyEndpoint,
        targetHost: String,
        path: String = "/",
        timeoutSeconds: Double = 9.0,
        extraHeaders: [String: String] = [:]
    ) async throws -> ProxyProbeResult {
        let bridge = try await LocalProxyBridge.start(upstream: proxy)
        let session = bridge.makeURLSession(timeoutSeconds: timeoutSeconds)
        defer {
            session.invalidateAndCancel()
            bridge.stop()
        }
        return try await httpsGet(via: session, targetHost: targetHost, path: path, extraHeaders: extraHeaders)
    }
}
