import Foundation

public enum ProxyExporter {
    public static func nodeName(_ r: LockedResidentialResult) -> String {
        let ispClean = (r.isp ?? "Home").filter { $0.isLetter || $0.isNumber || $0 == "-" }.prefix(14)
        let tag = (r.isNative == true) ? "原生家宽" : "家宽"
        return "UR-\(r.countryCode)-\(tag)-\(ispClean.isEmpty ? "Home" : String(ispClean))-\(r.ip)"
    }

    public static func shadowrocketDeepLink(_ r: LockedResidentialResult) -> URL? {
        let raw = "\(r.proxy.authToken):x@\(r.proxy.proxyHost):\(r.proxy.httpProxyPort)"
        let b64 = Data(raw.utf8).base64EncodedString()
        let remark = nodeName(r).addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? "URHome"
        return URL(string: "shadowrocket://add/http://\(b64)?remarks=\(remark)")
    }

    public static func httpsProxyUrl(_ r: LockedResidentialResult) -> String {
        if let u = r.proxy.httpsProxyUrl, !u.isEmpty { return u }
        return r.proxy.basicHttpUrl
    }

    public static func clashYaml(_ r: LockedResidentialResult) -> String {
        let name = nodeName(r)
        return """
        proxies:
          - name: "\(name)"
            type: http
            server: \(r.proxy.proxyHost)
            port: \(r.proxy.httpProxyPort)
            username: "\(r.proxy.authToken)"
            password: "x"
            tls: false
        proxy-groups:
          - name: "UR-家宽锁定"
            type: select
            proxies:
              - "\(name)"
              - DIRECT
        """
    }

    public static func surgeLine(_ r: LockedResidentialResult) -> String {
        "\(nodeName(r)) = http, \(r.proxy.proxyHost), \(r.proxy.httpProxyPort), username=\(r.proxy.authToken), password=x"
    }

    public static func loonLine(_ r: LockedResidentialResult) -> String {
        "\(nodeName(r)) = http, \(r.proxy.proxyHost), \(r.proxy.httpProxyPort), \(r.proxy.authToken), x"
    }

    public static func quantumultXLine(_ r: LockedResidentialResult) -> String {
        "http=\(r.proxy.proxyHost):\(r.proxy.httpProxyPort), username=\(r.proxy.authToken), password=x, tag=\(nodeName(r))"
    }
}
