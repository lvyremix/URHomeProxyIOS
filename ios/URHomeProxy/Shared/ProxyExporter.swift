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
        let raw = "\(r.proxy.authToken):x@\(r.proxy.proxyHost):\(r.proxy.httpProxyPort)"
        let b64 = urlSafeBase64NoPad(raw)
        let remark = asciiNodeName(r).addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "URHome"
        return "http://\(b64)?remarks=\(remark)"
    }

    public static func shadowrocketDeepLink(_ r: LockedResidentialResult) -> URL? {
        return URL(string: "shadowrocket://add/\(shadowrocketNodeUri(r))")
    }

    public static func standardUriLine(_ r: LockedResidentialResult) -> String {
        let remark = nodeName(r).addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "URHome"
        let tok = r.proxy.authToken.addingPercentEncoding(withAllowedCharacters: .urlUserAllowed) ?? r.proxy.authToken
        return "http://\(tok):x@\(r.proxy.proxyHost):\(r.proxy.httpProxyPort)#\(remark)"
    }

    public static func httpsProxyUrl(_ r: LockedResidentialResult) -> String {
        if let u = r.proxy.httpsProxyUrl, !u.isEmpty { return u }
        return r.proxy.basicHttpUrl
    }

    public static func clashYaml(_ r: LockedResidentialResult) -> String {
        clashYamlPool([r])
    }

    public static func surgeLine(_ r: LockedResidentialResult) -> String {
        "\(nodeName(r)) = http, \(r.proxy.proxyHost), \(r.proxy.httpProxyPort), username=\(r.proxy.authToken), password=x"
    }

    public static func loonLine(_ r: LockedResidentialResult) -> String {
        "\(nodeName(r)) = http, \(r.proxy.proxyHost), \(r.proxy.httpProxyPort), \(r.proxy.authToken), \"x\""
    }

    public static func quantumultXLine(_ r: LockedResidentialResult) -> String {
        "http=\(r.proxy.proxyHost):\(r.proxy.httpProxyPort), username=\(r.proxy.authToken), password=x, over-tls=false, tag=\(nodeName(r))"
    }

    public static func singBoxJson(_ nodes: [LockedResidentialResult]) -> String {
        var outbounds: [[String: Any]] = nodes.map { r in
            [
                "type": "http",
                "tag": nodeName(r),
                "server": r.proxy.proxyHost,
                "server_port": r.proxy.httpProxyPort,
                "username": r.proxy.authToken,
                "password": "x"
            ]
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
            "# URHomeProxy v1.1.1 多国家宽聚合配置",
            "mixed-port: 7890",
            "allow-lan: false",
            "mode: rule",
            "log-level: info",
            "proxies:"
        ]
        var names: [String] = []
        for (idx, r) in nodes.enumerated() {
            let n = nodes.count > 1 ? "\(nodeName(r))-\(idx + 1)" : nodeName(r)
            names.append(n)
            lines += [
                "  - name: \"\(n)\"",
                "    type: http",
                "    server: \(r.proxy.proxyHost)",
                "    port: \(r.proxy.httpProxyPort)",
                "    username: \"\(r.proxy.authToken)\"",
                "    password: \"x\"",
                "    tls: false"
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
        let lines = nodes.map { r in
            let remark = nodeName(r).addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "URHome"
            let tok = r.proxy.authToken.addingPercentEncoding(withAllowedCharacters: .urlUserAllowed) ?? r.proxy.authToken
            return "http://\(tok):x@\(r.proxy.proxyHost):\(r.proxy.httpProxyPort)#\(remark)"
        }
        return Data(lines.joined(separator: "\n").utf8).base64EncodedString()
    }
}
