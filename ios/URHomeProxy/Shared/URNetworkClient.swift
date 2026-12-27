import Foundation

public enum URNetworkError: LocalizedError {
    case auth(String)
    case slotFull(String)
    case rateLimited(String)
    case upgradeRequired(String)
    case noProSupply(String)
    case api(String)
    case network(String)

    public var errorDescription: String? {
        switch self {
        case .auth(let m), .slotFull(let m), .rateLimited(let m), .upgradeRequired(let m), .noProSupply(let m), .api(let m), .network(let m):
            return m
        }
    }
}

public final class URNetworkClient: Sendable {
    public static let baseUrl = "https://api.bringyour.com"
    private let session: URLSession

    public init() {
        let cfg = URLSessionConfiguration.ephemeral
        cfg.timeoutIntervalForRequest = 25
        cfg.timeoutIntervalForResource = 35
        self.session = URLSession(configuration: cfg)
    }

    public func fetchLocations() async throws -> [CountryOption] {
        let dict = try await requestJSON(method: "GET", path: "/network/provider-locations", token: nil, body: nil)
        guard let list = dict["locations"] as? [[String: Any]] else { return [] }
        var byCode: [String: CountryOption] = [:]
        for item in list {
            guard (item["location_type"] as? String)?.lowercased() == "country",
                  let locId = item["location_id"] as? String, !locId.isEmpty,
                  let cc = (item["country_code"] as? String)?.uppercased(), cc.count == 2 else { continue }
            let name = (item["name"] as? String) ?? (item["country"] as? String) ?? cc
            let count = (item["provider_count"] as? Int) ?? Int((item["provider_count"] as? Double) ?? 0)
            let opt = CountryOption(
                locationId: locId,
                countryCode: cc,
                name: name,
                chineseName: CountryCatalog.chineseName(for: cc, fallback: name),
                providerCount: count,
                pinned: CountryCatalog.pinnedCodes.contains(cc)
            )
            if let old = byCode[cc], old.providerCount >= opt.providerCount { continue }
            byCode[cc] = opt
        }
        return CountryCatalog.sort(Array(byCode.values))
    }

    public func searchLocations(query: String, rankMode: String = "speed") async throws -> [CountryOption] {
        let dict = try await requestJSON(
            method: "POST",
            path: "/network/find-provider-locations",
            token: nil,
            body: ["query": query.trimmingCharacters(in: .whitespacesAndNewlines), "rank_mode": rankMode]
        )
        guard let list = dict["locations"] as? [[String: Any]] else { return [] }
        var results: [CountryOption] = []
        for item in list {
            let locType = ((item["location_type"] as? String) ?? "").lowercased()
            guard locType == "country" || locType == "region" || locType == "city",
                  let locId = item["location_id"] as? String, !locId.isEmpty,
                  let cc = (item["country_code"] as? String)?.uppercased(), cc.count == 2 else { continue }
            let name = (item["name"] as? String) ?? cc
            let region = item["region"] as? String
            let count = (item["provider_count"] as? Int) ?? Int((item["provider_count"] as? Double) ?? 0)
            let cnBase = CountryCatalog.chineseName(for: cc, fallback: (item["country"] as? String) ?? name)
            let label: String
            switch locType {
            case "region": label = "\(cnBase) · \(name)"
            case "city": label = region.map { "\(cnBase) · \(name), \($0)" } ?? "\(cnBase) · \(name)"
            default: label = cnBase
            }
            results.append(CountryOption(
                locationId: locId,
                countryCode: cc,
                name: name,
                chineseName: label,
                providerCount: count,
                pinned: locType == "country" && CountryCatalog.pinnedCodes.contains(cc),
                locationType: locType,
                region: region
            ))
        }
        return results.sorted {
            if ($0.locationType == "country") != ($1.locationType == "country") {
                return $0.locationType == "country"
            }
            return $0.providerCount > $1.providerCount
        }
    }

    public func createAutoAccount() async throws -> AccountProfile {
        let chars = Array("abcdefghijklmnopqrstuvwxyz0123456789")
        let suffix = String((0..<8).compactMap { _ in chars.randomElement() })
        let name = "urhp\(suffix)"
        let dict = try await requestJSON(
            method: "POST",
            path: "/auth/network-create",
            token: nil,
            body: ["terms": true, "network_name": name, "user_name": name, "product_updates": false]
        )
        guard let net = dict["network"] as? [String: Any],
              let jwt = net["by_jwt"] as? String, !jwt.isEmpty else {
            throw URNetworkError.api("自动注册免费账号失败（可能触发频率限制）")
        }
        let seed = dict["seedphrase"] as? String
        let netName = (net["network_name"] as? String) ?? name
        let finalToken = (try? await createApiKey(jwt: jwt, name: "URHomeProxy-iOS-Pool")) ?? jwt
        let bal = await fetchBalance(token: finalToken)
        return AccountProfile(
            name: netName,
            authMode: "auto",
            token: finalToken,
            seedPhrase: seed,
            planPro: false,
            balanceAvailableBytes: bal?.availableBytes,
            balanceTotalBytes: bal?.totalBytes
        )
    }

    public func fetchBalance(token: String) async -> AccountBalance? {
        guard let dict = try? await requestJSON(method: "GET", path: "/subscription/balance", token: token, body: nil) else {
            return nil
        }
        func asInt64(_ v: Any?) -> Int64 {
            if let i = v as? Int64 { return i }
            if let i = v as? Int { return Int64(i) }
            if let d = v as? Double { return Int64(d) }
            return 0
        }
        let total = asInt64(dict["start_balance_byte_count"])
        let left = asInt64(dict["balance_byte_count"])
        let open = asInt64(dict["open_transfer_byte_count"])
        let planLabel = (dict["plan_label"] as? String) ?? ((dict["price_tier"] as? [String: Any])?["name"] as? String)
        return AccountBalance(
            availableBytes: max(0, left - open),
            totalBytes: total,
            openTransferBytes: open,
            planLabel: planLabel
        )
    }

    public func redeemAuthCode(_ code: String) async throws -> String {
        let cleaned = code.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !cleaned.isEmpty else { throw URNetworkError.auth("授权码不能为空") }
        let dict = try await requestJSON(
            method: "POST",
            path: "/auth/code-login",
            token: nil,
            body: ["auth_code": cleaned]
        )
        let jwt = extractByJwt(dict)
        guard !jwt.isEmpty else {
            let keys = dict.keys.sorted().joined(separator: ",")
            throw URNetworkError.auth("授权码无效或已过期（返回字段：\(keys.isEmpty ? "empty" : keys)）")
        }
        return jwt
    }

    public func loginWithPassword(userAuth: String, password: String) async throws -> String {
        let ua = userAuth.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !ua.isEmpty, !password.isEmpty else {
            throw URNetworkError.auth("请输入账号（邮箱/用户名）和密码")
        }
        let dict = try await requestJSON(
            method: "POST",
            path: "/auth/login-with-password",
            token: nil,
            body: ["user_auth": ua, "password": password]
        )
        if let vr = dict["verification_required"], !(vr is NSNull) {
            throw URNetworkError.auth("该账号需要额外验证（2FA/邮箱验证），请前往 ur.io 网页登录后使用授权码或 API Key")
        }
        let jwt = extractByJwt(dict)
        guard !jwt.isEmpty else {
            let keys = dict.keys.sorted().joined(separator: ",")
            throw URNetworkError.auth("账号密码登录失败：返回中缺少 by_jwt（字段：\(keys.isEmpty ? "empty" : keys)）")
        }
        return jwt
    }

    public func createApiKey(jwt: String, name: String = "URHomeProxy-iOS") async throws -> String {
        let dict = try await requestJSON(
            method: "POST",
            path: "/account/api-key",
            token: jwt,
            body: ["name": name]
        )
        let key = extractApiKey(dict)
        guard !key.isEmpty else {
            let keys = dict.keys.sorted().joined(separator: ",")
            throw URNetworkError.api("换取长期 API Key 失败：返回中缺少 api_key（字段：\(keys.isEmpty ? "empty" : keys)）")
        }
        return key
    }

    private func extractByJwt(_ dict: [String: Any]) -> String {
        if let jwt = dict["by_jwt"] as? String {
            let t = jwt.trimmingCharacters(in: .whitespacesAndNewlines)
            if !t.isEmpty { return t }
        }
        if let net = dict["network"] as? [String: Any], let jwt = net["by_jwt"] as? String {
            let t = jwt.trimmingCharacters(in: .whitespacesAndNewlines)
            if !t.isEmpty { return t }
        }
        return ""
    }

    private func extractApiKey(_ dict: [String: Any]) -> String {
        if let key = dict["api_key"] as? String {
            let t = key.trimmingCharacters(in: .whitespacesAndNewlines)
            if !t.isEmpty { return t }
        }
        if let ak = dict["api_key"] as? [String: Any] {
            for field in ["api_key", "key", "secret"] {
                if let val = ak[field] as? String {
                    let t = val.trimmingCharacters(in: .whitespacesAndNewlines)
                    if !t.isEmpty { return t }
                }
            }
        }
        for field in ["key", "secret"] {
            if let val = dict[field] as? String {
                let t = val.trimmingCharacters(in: .whitespacesAndNewlines)
                if !t.isEmpty { return t }
            }
        }
        return ""
    }

    public func createGuestJwt() async throws -> String {
        let dict = try await requestJSON(
            method: "POST",
            path: "/auth/network-create",
            token: nil,
            body: ["terms": true]
        )
        if let net = dict["network"] as? [String: Any],
           let jwt = net["by_jwt"] as? String, !jwt.isEmpty {
            return jwt
        }
        throw URNetworkError.auth("无法申请访客凭证，请使用 ur.io 免费账号授权码登录")
    }

    public func listProxies(token: String) async throws -> (proxies: [ProxyEndpoint], planPro: Bool) {
        let dict = try await requestJSON(method: "GET", path: "/network/proxies", token: token, body: nil)
        let plan = dict["plan"] as? [String: Any]
        let planPro = (plan?["pro"] as? Bool) ?? false
        let clients = (dict["clients"] as? [[String: Any]]) ?? []
        var result: [ProxyEndpoint] = []
        for entry in clients {
            guard let pc = entry["proxy_client"] as? [String: Any] else { continue }
            let cid = (entry["client_id"] as? String) ?? (pc["client_id"] as? String) ?? ""
            guard !cid.isEmpty else { continue }
            let host = (pc["proxy_host"] as? String) ?? ""
            let httpPort = (pc["http_proxy_port"] as? Int) ?? 0
            let httpsPort = pc["https_proxy_port"] as? Int
            let authTok = (pc["auth_token"] as? String) ?? ""
            result.append(ProxyEndpoint(
                clientId: cid,
                proxyHost: host,
                httpProxyPort: httpPort,
                httpsProxyPort: httpsPort,
                authToken: authTok,
                httpsProxyUrl: pc["https_proxy_url"] as? String,
                httpProxyUrl: pc["http_proxy_url"] as? String,
                description: entry["description"] as? String,
                providerClientId: nil
            ))
        }
        return (result, planPro)
    }

    public func findProviders(
        token: String,
        locationId: String,
        excludeClientIds: [String] = [],
        count: Int = 200
    ) async throws -> [ProviderCandidate] {
        let body: [String: Any] = [
            "specs": [["location_id": locationId]],
            "count": count,
            "exclude_client_ids": excludeClientIds
        ]
        let dict = try await requestJSON(method: "POST", path: "/network/find-providers2", token: token, body: body)
        guard let arr = dict["providers"] as? [[String: Any]] else { return [] }
        return arr.compactMap { p in
            guard let cid = p["client_id"] as? String, !cid.isEmpty else { return nil }
            let tier = (p["tier"] as? Int) ?? 999
            let bw = (p["estimated_bytes_per_second"] as? Int64) ?? Int64((p["estimated_bytes_per_second"] as? Int) ?? 0)
            let rep = (p["reputation_failed_names"] as? [String]) ?? []
            let loc = p["location"] as? [String: Any]
            return ProviderCandidate(
                clientId: cid,
                tier: tier,
                estimatedBytesPerSecond: bw,
                reputationFailedNames: rep,
                region: loc?["region"] as? String,
                city: loc?["city"] as? String,
                countryCode: (loc?["country_code"] as? String)?.uppercased()
            )
        }
    }

    public func createProxy(
        token: String,
        locationId: String?,
        providerClientId: String?,
        description: String,
        proNativeResidentialLock: Bool = false
    ) async throws -> ProxyEndpoint {
        let connectTarget: [String: Any]
        if let pid = providerClientId, !pid.isEmpty {
            connectTarget = ["client_id": pid]
        } else if let lid = locationId, !lid.isEmpty {
            connectTarget = ["location_id": lid]
        } else {
            throw URNetworkError.api("必须指定国家或提供商节点")
        }

        var proxyConfig: [String: Any] = [
            "enable_wg": false,
            "initial_device_state": [
                "location": ["connect_location_id": connectTarget],
                "performance_profile": [
                    "window_type": "quality",
                    "window_size": [
                        "window_size_min": 1,
                        "window_size_max": 1,
                        "window_size_hard_max": 1
                    ]
                ]
            ]
        ]
        // Upstream strictly forbids unique_exit=true when naming a single provider client_id
        if proNativeResidentialLock && (providerClientId == nil || providerClientId?.isEmpty == true) {
            proxyConfig["unique_exit"] = true
            proxyConfig["unique_exit_replace"] = "strict"
            proxyConfig["exit_class"] = "residential"
        }

        let payload: [String: Any] = [
            "description": description,
            "device_spec": "resident proxy ios",
            "proxy_config": proxyConfig
        ]

        let dict = try await requestJSON(method: "POST", path: "/network/auth-client", token: token, body: payload)
        let res = dict["proxy_config_result"] as? [String: Any]
        let cid = (dict["client_id"] as? String) ?? (res?["client_id"] as? String) ?? ""
        let host = (res?["proxy_host"] as? String) ?? ""
        let httpPort = (res?["http_proxy_port"] as? Int) ?? 0
        let httpsPort = res?["https_proxy_port"] as? Int
        let authTok = (res?["auth_token"] as? String) ?? ""

        let hasTLS = (res?["https_proxy_url"] as? String)?.isEmpty == false || (1...65535).contains(httpsPort ?? 0)
        if !cid.isEmpty && (host.isEmpty || !hasTLS || authTok.isEmpty) {
            let (list, _) = try await listProxies(token: token)
            if let found = list.first(where: { $0.clientId == cid }), found.tlsEndpoint != nil {
                return ProxyEndpoint(
                    clientId: found.clientId,
                    proxyHost: found.proxyHost,
                    httpProxyPort: found.httpProxyPort,
                    httpsProxyPort: found.httpsProxyPort,
                    authToken: found.authToken,
                    httpsProxyUrl: found.httpsProxyUrl,
                    httpProxyUrl: found.httpProxyUrl,
                    description: found.description,
                    providerClientId: providerClientId
                )
            }
        }

        guard !cid.isEmpty, !host.isEmpty, hasTLS, !authTok.isEmpty else {
            if !cid.isEmpty { try? await removeClient(token: token, clientId: cid) }
            throw URNetworkError.api("缺少 HTTPS 连接参数，已阻止 HTTP 降级")
        }

        return ProxyEndpoint(
            clientId: cid,
            proxyHost: host,
            httpProxyPort: httpPort,
            httpsProxyPort: httpsPort,
            authToken: authTok,
            httpsProxyUrl: res?["https_proxy_url"] as? String,
            httpProxyUrl: res?["http_proxy_url"] as? String,
            description: description,
            providerClientId: providerClientId
        )
    }

    public func removeClient(token: String, clientId: String) async throws {
        _ = try await requestJSON(
            method: "POST",
            path: "/network/remove-client",
            token: token,
            body: ["client_id": clientId]
        )
    }

    private func requestJSON(
        method: String,
        path: String,
        token: String?,
        body: [String: Any]?
    ) async throws -> [String: Any] {
        guard let url = URL(string: Self.baseUrl + path) else {
            throw URNetworkError.api("无效 URL")
        }
        var req = URLRequest(url: url)
        req.httpMethod = method
        req.setValue("application/json", forHTTPHeaderField: "Accept")
        if let token, !token.isEmpty {
            req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        }
        if let body {
            req.setValue("application/json", forHTTPHeaderField: "Content-Type")
            req.httpBody = try JSONSerialization.data(withJSONObject: body)
        }

        let data: Data
        let response: URLResponse
        do {
            (data, response) = try await session.data(for: req)
        } catch {
            throw URNetworkError.network("网络请求失败：\(error.localizedDescription)")
        }

        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        let dict = (try? JSONSerialization.jsonObject(with: data) as? [String: Any]) ?? [:]
        let errMsg = extractErrorMessage(dict)

        if !errMsg.isEmpty {
            throw classifyError(errMsg, status: status)
        }
        if status >= 400 {
            let msg = (dict["message"] as? String) ?? "URnetwork 返回 HTTP \(status)"
            throw classifyError(msg, status: status)
        }
        return dict
    }

    private func extractErrorMessage(_ dict: [String: Any]) -> String {
        if let err = dict["error"] as? String { return err }
        if let err = dict["error"] as? [String: Any] {
            if (err["upgrade_required"] as? Bool) == true {
                return "upgrade_required: \((err["message"] as? String) ?? "UR Pro feature")"
            }
            if (err["no_unique_supply"] as? Bool) == true { return "no_unique_supply" }
            if (err["no_residential_supply"] as? Bool) == true { return "no_residential_supply" }
            if let m = err["message"] as? String, !m.isEmpty { return m }
            if let c = err["code"] as? String, !c.isEmpty { return c }
        }
        return ""
    }

    private func classifyError(_ msg: String, status: Int) -> URNetworkError {
        let lower = msg.lowercased()
        if lower.contains("upgrade_required") || lower.contains("ur pro feature") {
            return .upgradeRequired(msg)
        }
        if lower.contains("no_unique_supply") || lower.contains("no_residential_supply") {
            return .noProSupply(msg)
        }
        if lower.contains("active proxy is reached") || lower.contains("limit of 1 active proxy") {
            return .slotFull(msg)
        }
        if status == 429 || lower.contains("proxies a minute") || lower.contains("per minute") || lower.contains("rate limit") {
            return .rateLimited(msg)
        }
        if status == 401 || status == 403 || lower.contains("unauthorized") || lower.contains("expired") {
            return .auth(msg)
        }
        return .api(msg)
    }
}
