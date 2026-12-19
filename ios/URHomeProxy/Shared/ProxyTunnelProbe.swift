import Foundation
import Network

public struct ProxyProbeResult: Sendable {
    public let statusCode: Int
    public let body: String
    public let elapsedMs: Double
}

/// Race-free ephemeral loopback HTTP CONNECT relay strictly bound to 127.0.0.1.
/// Injects URnetwork's preemptive Proxy-Authorization: Basic base64(auth_token:x) header upstream
/// so Apple's native URLSession handles TLS 1.3, SNI, HTTP/2, chunking, and concurrent probes cleanly.
public final class LocalProxyBridge: @unchecked Sendable {
    private let listener: NWListener
    private let queue = DispatchQueue(label: "com.urhomeproxy.bridge.\(UUID().uuidString)", qos: .userInitiated)
    private let upstreamHost: String
    private let upstreamPort: UInt16
    private let authHeader: String
    public let localPort: Int

    private init(listener: NWListener, localPort: Int, upstreamHost: String, upstreamPort: UInt16, authHeader: String) {
        self.listener = listener
        self.localPort = localPort
        self.upstreamHost = upstreamHost
        self.upstreamPort = upstreamPort
        self.authHeader = authHeader
    }

    public static func start(upstream: ProxyEndpoint) async throws -> LocalProxyBridge {
        guard let upPort = UInt16(exactly: upstream.httpProxyPort), upPort > 0 else {
            throw URNetworkError.network("无效代理端口：\(upstream.httpProxyPort)")
        }

        let params = NWParameters.tcp
        params.allowLocalEndpointReuse = true
        params.requiredLocalEndpoint = NWEndpoint.hostPort(host: .ipv4(.loopback), port: .any)

        let listener = try NWListener(using: params)
        let queue = DispatchQueue(label: "com.urhomeproxy.bridge.accept.\(UUID().uuidString)", qos: .userInitiated)

        let boundPort: Int = try await withCheckedThrowingContinuation { continuation in
            var resumed = false
            let lock = NSLock()
            func finish(_ result: Result<Int, Error>) {
                lock.lock()
                defer { lock.unlock() }
                guard !resumed else { return }
                resumed = true
                continuation.resume(with: result)
            }

            listener.stateUpdateHandler = { state in
                switch state {
                case .ready:
                    if let p = listener.port?.rawValue {
                        finish(.success(Int(p)))
                    } else {
                        finish(.failure(URNetworkError.network("本地中继端口分配失败")))
                    }
                case .failed(let err):
                    listener.cancel()
                    finish(.failure(err))
                default:
                    break
                }
            }
            listener.start(queue: queue)
        }

        let bridge = LocalProxyBridge(
            listener: listener,
            localPort: boundPort,
            upstreamHost: upstream.proxyHost,
            upstreamPort: upPort,
            authHeader: upstream.basicAuthHeader
        )
        listener.newConnectionHandler = { [weak bridge] conn in
            bridge?.handleClient(conn)
        }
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
        listener.cancel()
    }

    deinit {
        listener.cancel()
    }

    private func handleClient(_ client: NWConnection) {
        client.start(queue: queue)
        readHttpHead(from: client, buffer: Data()) { [weak self] head, leftover in
            guard let self, let head, !head.isEmpty,
                  let text = String(data: head, encoding: .isoLatin1),
                  let firstLine = text.components(separatedBy: "\r\n").first else {
                client.cancel()
                return
            }
            let parts = firstLine.split(separator: " ")
            guard parts.count >= 3 else { client.cancel(); return }
            let method = String(parts[0]).uppercased()
            let target = String(parts[1])

            if method == "CONNECT" {
                self.connectUpstream(client: client, authority: target, leftover: leftover)
            } else {
                self.forwardPlainHttp(client: client, lines: text.components(separatedBy: "\r\n"), leftover: leftover)
            }
        }
    }

    private func connectUpstream(client: NWConnection, authority: String, leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else { client.cancel(); return }
        let upstream = NWConnection(host: NWEndpoint.Host(upstreamHost), port: upPort, using: .tcp)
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
                    if err != nil { client.cancel(); upstream.cancel(); return }
                    self.readHttpHead(from: upstream, buffer: Data()) { respHead, upLeftover in
                        guard let respHead,
                              let statusLine = String(data: respHead, encoding: .isoLatin1)?.components(separatedBy: "\r\n").first,
                              statusLine.contains(" 200 ") else {
                            let bad = Data("HTTP/1.1 502 Bad Gateway\r\nConnection: close\r\n\r\n".utf8)
                            client.send(content: bad, completion: .contentProcessed { _ in
                                client.cancel(); upstream.cancel()
                            })
                            return
                        }
                        let ok = Data("HTTP/1.1 200 Connection Established\r\n\r\n".utf8)
                        client.send(content: ok, completion: .contentProcessed { sendErr in
                            if sendErr != nil { client.cancel(); upstream.cancel(); return }
                            if !leftover.isEmpty { upstream.send(content: leftover, completion: .idempotent) }
                            if !upLeftover.isEmpty { client.send(content: upLeftover, completion: .idempotent) }
                            self.pipe(from: client, to: upstream)
                            self.pipe(from: upstream, to: client)
                        })
                    }
                })
            case .failed:
                client.cancel()
                upstream.cancel()
            default:
                break
            }
        }
        upstream.start(queue: queue)
    }

    private func forwardPlainHttp(client: NWConnection, lines: [String], leftover: Data) {
        guard let upPort = NWEndpoint.Port(rawValue: upstreamPort) else { client.cancel(); return }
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
                let data = Data((rebuilt.joined(separator: "\r\n") + "\r\n\r\n").utf8) + leftover
                upstream.send(content: data, completion: .contentProcessed { err in
                    if err != nil { client.cancel(); upstream.cancel(); return }
                    self.pipe(from: client, to: upstream)
                    self.pipe(from: upstream, to: client)
                })
            case .failed:
                client.cancel()
                upstream.cancel()
            default:
                break
            }
        }
        upstream.start(queue: queue)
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

    private func pipe(from src: NWConnection, to dst: NWConnection) {
        src.receive(minimumIncompleteLength: 1, maximumLength: 16384) { [weak self] data, _, isComplete, error in
            if let data, !data.isEmpty {
                dst.send(content: data, completion: .contentProcessed { sendErr in
                    if sendErr != nil || isComplete || error != nil {
                        src.cancel(); dst.cancel()
                    } else {
                        self?.pipe(from: src, to: dst)
                    }
                })
            } else {
                src.cancel(); dst.cancel()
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
