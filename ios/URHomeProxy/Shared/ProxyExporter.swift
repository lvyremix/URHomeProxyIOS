import Foundation

public enum ProxyExporter {
    public static func nodeName(_ r: LockedResidentialResult) -> String {
        let ispClean = (r.isp ?? "Home").filter { $0.isLetter || $0.isNumber || $0 == "-" }.prefix(14)
        let tag = (r.isNative == true) ? "原生家宽" : "家宽"
        return "UR-\(r.countryCode)-\(tag)-\(ispClean.isEmpty ? "Home" : String(ispClean))-\(r.ip)"
    }

    public static func asciiNodeName(_ r: LockedResidentialResult) -> String {
        let ispClean = (r.isp ?? "Home").filter { $0.isASCII && ($0.isLetter || $0.isNumber || $0 == "-") }.prefix(12)
        return "UR-\(r.countryCode)-\(ispClean.isEmpty ? "Home" : String(ispClean))-\(r.ip)"
    }

    public static func urlSafeBase64NoPad(_ text: String) -> String {
        Data(text.utf8).base64EncodedString()
            .replacingOccurrences(of: "+", with: "-")
            .replacingOccurrences(of: "/", with: "_")
            .trimmingCharacters(in: CharacterSet(charactersIn: "="))
    }

    public static func shadowrocketNodeUri(_ r: LockedResidentialResult) -> String {
        guard let ep = r.proxy.tlsEndpoint else { return "" }
        let raw = "\(r.proxy.authToken):x@\(ep.host):\(ep.port)"
        let b64 = urlSafeBase64NoPad(raw)
        let remark = asciiNodeName(r).addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "URHome"
        return "https://\(b64)?remarks=\(remark)"
    }

    public static func shadowrocketDeepLink(_ r: LockedResidentialResult) -> URL? {
        guard r.proxy.tlsEndpoint != nil else { return nil }
        return URL(string: "shadowrocket://add/\(shadowrocketNodeUri(r))")
    }

    public static func standardUriLine(_ r: LockedResidentialResult) -> String {
        let remark = nodeName(r).addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "URHome"
        let address = httpsProxyUrl(r)
        return address.isEmpty ? "" : "\(address)#\(remark)"
    }

    public static func httpsProxyUrl(_ r: LockedResidentialResult) -> String {
        guard let ep = r.proxy.tlsEndpoint else { return "" }
        var components = URLComponents()
        components.scheme = "https"
        components.host = ep.host
        components.port = ep.port
        components.user = r.proxy.authToken
        components.password = "x"
        return components.string ?? ""
    }

    public static func clashYaml(_ r: LockedResidentialResult) -> String {
        clashYamlPool([r])
    }

    public static func surgeLine(_ r: LockedResidentialResult) -> String {
        guard let ep = r.proxy.tlsEndpoint else { return "" }
        return "\(nodeName(r)) = https, \(ep.host), \(ep.port), username=\(r.proxy.authToken), password=x"
    }

    public static func loonLine(_ r: LockedResidentialResult) -> String {
        guard let ep = r.proxy.tlsEndpoint else { return "" }
        return "\(nodeName(r)) = https, \(ep.host), \(ep.port), \(r.proxy.authToken), \"x\""
    }

    public static func quantumultXLine(_ r: LockedResidentialResult) -> String {
        guard let ep = r.proxy.tlsEndpoint else { return "" }
        return "http=\(ep.host):\(ep.port), username=\(r.proxy.authToken), password=x, over-tls=true, tls-verification=true, tag=\(nodeName(r))"
    }

    public static func singBoxJson(_ nodes: [LockedResidentialResult]) -> String {
        guard !nodes.isEmpty else { return "" }
        var outbounds: [[String: Any]] = []
        for r in nodes {
            guard let ep = r.proxy.tlsEndpoint else { return "" }
            outbounds.append([
                "type": "http",
                "tag": nodeName(r),
                "server": ep.host,
                "server_port": ep.port,
                "username": r.proxy.authToken,
                "password": "x",
                "tls": ["enabled": true, "server_name": ep.host] as [String: Any]
            ])
        }
        outbounds.append(["type": "direct", "tag": "direct"])
        let obj: [String: Any] = ["outbounds": outbounds]
        guard let data = try? JSONSerialization.data(withJSONObject: obj, options: [.prettyPrinted, .sortedKeys]),
              let str = String(data: data, encoding: .utf8) else {
            return "{}"
        }
        return str
    }

    public static func clashYamlPool(_ nodes: [LockedResidentialResult]) -> String {
        guard !nodes.isEmpty else { return "" }
        var lines = [
            "# URHomeProxy v1.2.2 HTTPS 多国家宽聚合配置",
            "mixed-port: 7890",
            "allow-lan: false",
            "mode: rule",
            "log-level: info",
            "proxies:"
        ]
        var names: [String] = []
        for (idx, r) in nodes.enumerated() {
            guard let ep = r.proxy.tlsEndpoint else { return "" }
            let n = nodes.count > 1 ? "\(nodeName(r))-\(idx + 1)" : nodeName(r)
            names.append(n)
            lines += [
                "  - name: \"\(n)\"",
                "    type: http",
                "    server: \(ep.host)",
                "    port: \(ep.port)",
                "    username: \"\(r.proxy.authToken)\"",
                "    password: \"x\"",
                "    tls: true"
            ]
        }
        lines += [
            "proxy-groups:",
            "  - name: \"UR-家宽手动选择\"",
            "    type: select",
            "    proxies:"
        ]
        if names.count > 1 { lines.append("      - \"UR-家宽自动优选\"") }
        for n in names { lines.append("      - \"\(n)\"") }
        lines.append("      - DIRECT")
        if names.count > 1 {
            lines += [
                "  - name: \"UR-家宽自动优选\"",
                "    type: url-test",
                "    url: https://www.gstatic.com/generate_204",
                "    interval: 300",
                "    proxies:"
            ]
            for n in names { lines.append("      - \"\(n)\"") }
        }
        lines += [
            "rules:",
            "  - IP-CIDR,127.0.0.0/8,DIRECT,no-resolve",
            "  - IP-CIDR,10.0.0.0/8,DIRECT,no-resolve",
            "  - IP-CIDR,172.16.0.0/12,DIRECT,no-resolve",
            "  - IP-CIDR,192.168.0.0/16,DIRECT,no-resolve",
            "  - DOMAIN-SUFFIX,local,DIRECT",
            "  - MATCH,UR-家宽手动选择"
        ]
        return lines.joined(separator: "\n")
    }

    public static func base64SubscriptionPool(_ nodes: [LockedResidentialResult]) -> String {
        guard !nodes.isEmpty, nodes.allSatisfy({ $0.proxy.tlsEndpoint != nil }) else { return "" }
        let lines = nodes.map { shadowrocketNodeUri($0) }
        return Data(lines.joined(separator: "\n").utf8).base64EncodedString()
    }
}
