import Foundation

public struct CountryOption: Identifiable, Codable, Hashable, Sendable {
    public var id: String { locationId }
    public let locationId: String
    public let countryCode: String
    public let name: String
    public let chineseName: String
    public let providerCount: Int
    public let pinned: Bool
    public let locationType: String
    public let region: String?

    public init(
        locationId: String,
        countryCode: String,
        name: String,
        chineseName: String,
        providerCount: Int,
        pinned: Bool,
        locationType: String = "country",
        region: String? = nil
    ) {
        self.locationId = locationId
        self.countryCode = countryCode
        self.name = name
        self.chineseName = chineseName
        self.providerCount = providerCount
        self.pinned = pinned
        self.locationType = locationType
        self.region = region
    }

    public var flag: String {
        CountryCatalog.flagEmoji(countryCode)
    }

    public var displayTitle: String {
        let typeTag: String
        switch locationType {
        case "region": typeTag = " [州/省]"
        case "city": typeTag = " [城市]"
        default: typeTag = ""
        }
        return "\(flag) \(chineseName)\(typeTag) · \(providerCount) 节点"
    }
}

public struct AccountBalance: Codable, Hashable, Sendable {
    public let availableBytes: Int64
    public let totalBytes: Int64
    public let openTransferBytes: Int64
    public let planLabel: String?
}

public struct AccountProfile: Identifiable, Codable, Hashable, Sendable {
    public let id: String
    public var name: String
    public var authMode: String
    public var token: String
    public var seedPhrase: String?
    public var planPro: Bool
    public var balanceAvailableBytes: Int64?
    public var balanceTotalBytes: Int64?

    public init(
        id: String = UUID().uuidString,
        name: String,
        authMode: String,
        token: String,
        seedPhrase: String? = nil,
        planPro: Bool = false,
        balanceAvailableBytes: Int64? = nil,
        balanceTotalBytes: Int64? = nil
    ) {
        self.id = id
        self.name = name
        self.authMode = authMode
        self.token = token
        self.seedPhrase = seedPhrase
        self.planPro = planPro
        self.balanceAvailableBytes = balanceAvailableBytes
        self.balanceTotalBytes = balanceTotalBytes
    }
}

public struct FavoriteNode: Identifiable, Codable, Hashable, Sendable {
    public var id: String { providerClientId }
    public let providerClientId: String
    public let countryLocationId: String
    public let countryCode: String
    public let countryName: String
    public let region: String?
    public let city: String?
    public let isp: String?
    public let asn: String?
    public let lastIp: String
    public let purityScore: Int
    public let purityTier: String
    public let isNative: Bool?
    public let latencyMs: Double
    public let speedKbps: Double?
    public let savedAt: Date
}

public struct IspPreset: Identifiable, Hashable, Sendable {
    public var id: String { name }
    public let name: String
    public let keywords: [String]
    public let regions: [String]
    public let recommended: Bool
}

public struct ProviderCandidate: Codable, Hashable, Sendable {
    public let clientId: String
    public let tier: Int
    public let estimatedBytesPerSecond: Int64
    public let reputationFailedNames: [String]
    public let region: String?
    public let city: String?
    public let countryCode: String?
}

public struct ProxyEndpoint: Codable, Hashable, Sendable {
    public let clientId: String
    public let proxyHost: String
    public let httpProxyPort: Int
    public let httpsProxyPort: Int?
    public let authToken: String
    public let httpsProxyUrl: String?
    public let httpProxyUrl: String?
    public let description: String?
    public let providerClientId: String?

    // Preserve the signed hostname for both TLS certificate validation and SNI.
    public var tlsEndpoint: (host: String, port: Int)? {
        let base = proxyHost.lowercased()
        guard !base.isEmpty, !authToken.isEmpty else { return nil }
        if let raw = httpsProxyUrl, !raw.isEmpty {
            guard let url = URLComponents(string: raw), url.scheme?.lowercased() == "https",
                  let host = url.host?.lowercased(), host == base || host.hasSuffix("." + base),
                  url.user == nil, url.password == nil, url.query == nil, url.fragment == nil,
                  url.path.isEmpty || url.path == "/" else { return nil }
            let port = url.port ?? 443
            guard (1...65535).contains(port) else { return nil }
            return (host, port)
        }
        guard let port = httpsProxyPort, (1...65535).contains(port) else { return nil }
        return (base, port)
    }

    public var basicAuthHeader: String {
        let raw = Data("\(authToken):x".utf8).base64EncodedString()
        return "Basic \(raw)"
    }

    public var basicHttpUrl: String {
        let encoded = authToken.addingPercentEncoding(withAllowedCharacters: .urlUserAllowed) ?? authToken
        return "http://\(encoded):x@\(proxyHost):\(httpProxyPort)"
    }

    public var maskedToken: String {
        guard authToken.count > 8 else { return "****" }
        return "\(authToken.prefix(4))****\(authToken.suffix(4))"
    }
}

public enum QualityPreset: String, CaseIterable, Identifiable, Sendable {
    case standard = "标准家宽"
    case strict = "严选原生纯净"
    case fast = "极速低延迟"

    public var id: String { rawValue }
}

public enum BatchExhaustedPolicy: String, CaseIterable, Identifiable, Codable, Sendable {
    case ask = "ask"
    case auto = "auto"
    case stop = "stop"

    public var id: String { rawValue }
    public var title: String {
        switch self {
        case .ask: return "满轮询问"
        case .auto: return "无限续航"
        case .stop: return "到限停止"
        }
    }
}

public struct HuntCheckpointInfo: Sendable {
    public let attempts: Int
    public let currentLimit: Int
    public let batchSize: Int
    public let totalScanned: Int
    public let remainingCount: Int
    public let summary: String
    public let canRelax: Bool
    public let relaxDescription: String?

    public init(
        attempts: Int,
        currentLimit: Int,
        batchSize: Int,
        totalScanned: Int,
        remainingCount: Int,
        summary: String,
        canRelax: Bool,
        relaxDescription: String?
    ) {
        self.attempts = attempts
        self.currentLimit = currentLimit
        self.batchSize = batchSize
        self.totalScanned = totalScanned
        self.remainingCount = remainingCount
        self.summary = summary
        self.canRelax = canRelax
        self.relaxDescription = relaxDescription
    }
}

public struct UnlockCheckItem: Identifiable, Codable, Hashable, Sendable {
    public var id: String { service }
    public let service: String
    public let status: String // "unlocked" | "originals_only" | "blocked" | "unknown"
    public let region: String?
    public let summary: String
    public let latencyMs: Double

    public init(service: String, status: String, region: String?, summary: String, latencyMs: Double) {
        self.service = service
        self.status = status
        self.region = region
        self.summary = summary
        self.latencyMs = latencyMs
    }
}

public struct HuntConfig: Codable, Sendable {
    public var countryLocationId: String
    public var countryCode: String
    public var countryName: String
    public var mode: String // "fixed" | "random"
    public var requireResidential: Bool
    public var requireNative: Bool
    public var requireCleanBlacklist: Bool
    public var requireNotProxy: Bool
    public var fraudMax: Int
    public var latencyMaxMs: Int
    public var maxAttempts: Int
    public var warmupSeconds: Int
    public var confirmWaitSeconds: Int
    public var replaceExistingProxy: Bool
    public var skipCached: Bool
    public var preferredIsp: String?
    public var proxyCheckApiKey: String?
    public var minSpeedKbps: Int
    public var proNativeLock: Bool
    public var onBatchExhausted: String

    public init(
        countryLocationId: String,
        countryCode: String,
        countryName: String,
        mode: String,
        requireResidential: Bool,
        requireNative: Bool,
        requireCleanBlacklist: Bool,
        requireNotProxy: Bool,
        fraudMax: Int,
        latencyMaxMs: Int,
        maxAttempts: Int,
        warmupSeconds: Int,
        confirmWaitSeconds: Int,
        replaceExistingProxy: Bool,
        skipCached: Bool,
        preferredIsp: String?,
        proxyCheckApiKey: String?,
        minSpeedKbps: Int = 0,
        proNativeLock: Bool = false,
        onBatchExhausted: String = "ask"
    ) {
        self.countryLocationId = countryLocationId
        self.countryCode = countryCode
        self.countryName = countryName
        self.mode = mode
        self.requireResidential = requireResidential
        self.requireNative = requireNative
        self.requireCleanBlacklist = requireCleanBlacklist
        self.requireNotProxy = requireNotProxy
        self.fraudMax = fraudMax
        self.latencyMaxMs = latencyMaxMs
        self.maxAttempts = maxAttempts
        self.warmupSeconds = warmupSeconds
        self.confirmWaitSeconds = confirmWaitSeconds
        self.replaceExistingProxy = replaceExistingProxy
        self.skipCached = skipCached
        self.preferredIsp = preferredIsp
        self.proxyCheckApiKey = proxyCheckApiKey
        self.minSpeedKbps = minSpeedKbps
        self.proNativeLock = proNativeLock
        self.onBatchExhausted = onBatchExhausted
    }

    public static func standard(country: CountryOption) -> HuntConfig {
        HuntConfig(
            countryLocationId: country.locationId,
            countryCode: country.countryCode,
            countryName: country.chineseName,
            mode: "fixed",
            requireResidential: true,
            requireNative: false,
            requireCleanBlacklist: true,
            requireNotProxy: true,
            fraudMax: 30,
            latencyMaxMs: 3500,
            maxAttempts: 25,
            warmupSeconds: 4,
            confirmWaitSeconds: 12,
            replaceExistingProxy: true,
            skipCached: true,
            preferredIsp: nil,
            proxyCheckApiKey: nil,
            minSpeedKbps: 0,
            proNativeLock: false
        )
    }
}

public struct StageOutcome: Codable, Hashable, Sendable {
    public let stage: String
    public let status: String // pass | fail | info | degraded
    public let summary: String
}

public struct ExitDiagnostics: Codable, Hashable, Sendable {
    public let ipApiHosting: Bool?
    public let ipApiProxy: Bool?
    public let ipPureResidential: Bool?
    public let ipPureBroadcast: Bool?
    public let ipPureFraudScore: Int?
    public let proxyCheckType: String?
    public let proxyCheckProxy: String?
    public let proxyCheckRisk: Int?
    public let scamalyticsScore: Int?
    public let scamalyticsBlacklists: [String]
    public let rdapPort43: String?
}

public struct LockedResidentialResult: Identifiable, Codable, Hashable, Sendable {
    public var id: String { "\(ip)-\(proxy.clientId)" }
    public let lockedAt: Date
    public let ip: String
    public let countryCode: String
    public let countryName: String
    public let region: String?
    public let city: String?
    public let isp: String?
    public let asn: String?
    public let latencyMs: Double
    public let purityScore: Int
    public let purityTier: String
    public let speedKbps: Double?
    public let isResidential: Bool
    public let isNative: Bool?
    public let singleExitProbes: String
    public let diagnostics: ExitDiagnostics
    public let proxy: ProxyEndpoint
    public let unlocks: [UnlockCheckItem]?

    public init(
        lockedAt: Date,
        ip: String,
        countryCode: String,
        countryName: String,
        region: String?,
        city: String?,
        isp: String?,
        asn: String?,
        latencyMs: Double,
        purityScore: Int,
        purityTier: String? = nil,
        speedKbps: Double? = nil,
        isResidential: Bool,
        isNative: Bool?,
        singleExitProbes: String,
        diagnostics: ExitDiagnostics,
        proxy: ProxyEndpoint,
        unlocks: [UnlockCheckItem]? = nil
    ) {
        self.lockedAt = lockedAt
        self.ip = ip
        self.countryCode = countryCode
        self.countryName = countryName
        self.region = region
        self.city = city
        self.isp = isp
        self.asn = asn
        self.latencyMs = latencyMs
        self.purityScore = purityScore
        self.purityTier = purityTier ?? Self.computePurityTier(score: purityScore, isResidential: isResidential)
        self.speedKbps = speedKbps
        self.isResidential = isResidential
        self.isNative = isNative
        self.singleExitProbes = singleExitProbes
        self.diagnostics = diagnostics
        self.proxy = proxy
        self.unlocks = unlocks
    }

    public static func computePurityTier(score: Int, isResidential: Bool) -> String {
        guard isResidential else { return "宽容级" }
        if score >= 90 { return "💎 珍藏级家宽" }
        if score >= 80 { return "✅ 优选级家宽" }
        if score >= 65 { return "🏠 标准级家宽" }
        return "宽容级"
    }
}

public struct CachedProviderRecord: Codable, Sendable {
    public let providerClientId: String
    public let countryCode: String
    public let verdict: String
    public let reason: String
    public let expiresAt: TimeInterval
}

public enum CountryCatalog {
    public static let pinnedCodes: Set<String> = ["US", "JP", "KR", "SG", "HK", "TW", "GB", "DE"]

    public static let chineseNames: [String: String] = [
        "AR": "阿根廷", "AU": "澳大利亚", "AT": "奥地利", "BE": "比利时", "BR": "巴西",
        "BG": "保加利亚", "CA": "加拿大", "CL": "智利", "CN": "中国", "CO": "哥伦比亚",
        "HR": "克罗地亚", "CZ": "捷克", "DK": "丹麦", "EG": "埃及", "EE": "爱沙尼亚",
        "FI": "芬兰", "FR": "法国", "DE": "德国", "GR": "希腊", "HK": "香港",
        "HU": "匈牙利", "IS": "冰岛", "IN": "印度", "ID": "印度尼西亚", "IE": "爱尔兰",
        "IL": "以色列", "IT": "意大利", "JP": "日本", "KR": "韩国", "LV": "拉脱维亚",
        "LT": "立陶宛", "LU": "卢森堡", "MO": "澳门", "MY": "马来西亚", "MX": "墨西哥",
        "NL": "荷兰", "NZ": "新西兰", "NO": "挪威", "PK": "巴基斯坦", "PE": "秘鲁",
        "PH": "菲律宾", "PL": "波兰", "PT": "葡萄牙", "RO": "罗马尼亚", "RU": "俄罗斯",
        "SA": "沙特阿拉伯", "SG": "新加坡", "SK": "斯洛伐克", "SI": "斯洛文尼亚", "ZA": "南非",
        "ES": "西班牙", "SE": "瑞典", "CH": "瑞士", "TW": "台湾", "TH": "泰国",
        "TR": "土耳其", "UA": "乌克兰", "AE": "阿联酋", "GB": "英国", "US": "美国", "VN": "越南"
    ]

    public static func chineseName(for code: String, fallback: String) -> String {
        chineseNames[code.uppercased()] ?? fallback
    }

    public static func flagEmoji(_ code: String) -> String {
        let upper = code.uppercased()
        guard upper.count == 2 else { return "🌐" }
        var scalars = String.UnicodeScalarView()
        for scalar in upper.unicodeScalars {
            if let flagScalar = UnicodeScalar(127397 + scalar.value) {
                scalars.append(flagScalar)
            }
        }
        return String(scalars)
    }

    public static func sort(_ items: [CountryOption]) -> [CountryOption] {
        items.sorted { a, b in
            if a.pinned != b.pinned { return a.pinned && !b.pinned }
            if a.providerCount != b.providerCount { return a.providerCount > b.providerCount }
            return a.countryCode < b.countryCode
        }
    }
}

public enum IspCatalog {
    public static let knownDatacenterIps: Set<String> = ["23.246.184.30", "23.246.184.33"]

    public static let datacenterKeywords: [String] = [
        "amazon", "aws", "google cloud", "google llc", "microsoft", "azure",
        "oracle", "digitalocean", "vultr", "linode", "akamai", "ovh",
        "hetzner", "gocodeit", "hosting", "datacenter", "data center",
        "leaseweb", "choopa", "colocrossing", "psychz", "quadranet",
        "alibaba", "tencent cloud", "huawei cloud", "baidu cloud",
        "dedicated", "server", "cloudflare", "fastly", "cdn",
        "m247", "tzulo", "zenlayer", "datacamp", "cogent", "frantech", "buyvm",
        "hurricane electric", "he.net", "equinix", "digital realty", "cogentco",
        "zscaler", "packethub", "velia", "hostroyale", "hostinger", "contabo",
        "ionos", "scaleway", "kamatera", "upcloud", "fly.io", "sharktech",
        "teraswitch", "performive", "datapacket", "latitude.sh", "cherry servers"
    ]

    public static let datacenterHotspotCities: Set<String> = [
        "ashburn", "fremont", "secaucus", "clifton", "piscataway", "north bergen",
        "manassas", "reston", "sterling", "santa clara", "council bluffs",
        "the dalles", "hillsboro", "boardman", "quincy", "falkenstein",
        "nuremberg", "gravelines", "roubaix", "strasbourg"
    ]

    public static func isDatacenterHotspot(city: String?) -> Bool {
        guard let c = city?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased(), !c.isEmpty else { return false }
        return datacenterHotspotCities.contains(c)
    }

    public static let homeBusinessAllowlist: [String] = [
        "cox", "comcast", "charter", "spectrum", "verizon", "at&t", "frontier",
        "centurylink", "lumen", "t-mobile", "optimum", "altice", "windstream",
        "mediacom", "rcn", "wow", "suddenlink", "cable one", "sparklight",
        "consolidated", "tds", "brightspeed", "astound", "google fiber", "ziply", "metronet",
        "ntt", "kddi", "softbank", "chunghwa", "hinet", "kt corporation", "sk broadband",
        "bt", "virgin media", "deutsche telekom", "vodafone", "orange", "rogers", "bell canada", "telstra"
    ]

    public static let byCountry: [String: [IspPreset]] = [
        "US": [
            IspPreset(name: "AT&T", keywords: ["at&t", "att", "at&t internet"], regions: ["California", "Texas", "Florida", "Georgia", "Illinois", "Ohio", "North Carolina"], recommended: true),
            IspPreset(name: "Comcast Xfinity", keywords: ["comcast", "xfinity"], regions: ["California", "Florida", "Illinois", "Pennsylvania", "Washington", "Colorado", "New Jersey", "Virginia"], recommended: true),
            IspPreset(name: "Spectrum / Charter", keywords: ["spectrum", "charter", "time warner cable"], regions: ["New York", "California", "Texas", "Ohio", "North Carolina", "Florida"], recommended: true),
            IspPreset(name: "Verizon Fios", keywords: ["verizon", "fios"], regions: ["New York", "New Jersey", "Pennsylvania", "Virginia", "Maryland", "Massachusetts"], recommended: true),
            IspPreset(name: "Cox", keywords: ["cox communications", "cox"], regions: ["Virginia", "Arizona", "Nevada", "California", "Florida"], recommended: false),
            IspPreset(name: "Frontier", keywords: ["frontier"], regions: ["California", "Texas", "Florida", "Connecticut"], recommended: false),
            IspPreset(name: "T-Mobile Home", keywords: ["t-mobile"], regions: [], recommended: false)
        ],
        "JP": [
            IspPreset(name: "NTT", keywords: ["ntt", "nippon telegraph"], regions: [], recommended: true),
            IspPreset(name: "au / KDDI", keywords: ["kddi", "au one net"], regions: [], recommended: true),
            IspPreset(name: "SoftBank", keywords: ["softbank"], regions: [], recommended: true),
            IspPreset(name: "Sony NURO", keywords: ["nuro", "so-net"], regions: [], recommended: false)
        ],
        "KR": [
            IspPreset(name: "KT", keywords: ["kt corporation", "korea telecom"], regions: [], recommended: true),
            IspPreset(name: "SK Broadband", keywords: ["sk broadband", "sk telecom"], regions: [], recommended: true),
            IspPreset(name: "LG U+", keywords: ["lg u+", "lg dacomm"], regions: [], recommended: true)
        ],
        "TW": [
            IspPreset(name: "中华电信 HiNet", keywords: ["chunghwa telecom", "hinet"], regions: [], recommended: true),
            IspPreset(name: "台湾大哥大", keywords: ["taiwan mobile"], regions: [], recommended: false),
            IspPreset(name: "远传电信", keywords: ["far eastone", "fareastone"], regions: [], recommended: false)
        ],
        "HK": [
            IspPreset(name: "HKT / PCCW", keywords: ["hong kong telecommunications", "hkt", "pccw"], regions: [], recommended: true),
            IspPreset(name: "HKBN 香港宽频", keywords: ["hkbn", "hong kong broadband"], regions: [], recommended: true)
        ],
        "SG": [
            IspPreset(name: "Singtel", keywords: ["singtel", "singapore telecommunications"], regions: [], recommended: true),
            IspPreset(name: "StarHub", keywords: ["starhub"], regions: [], recommended: true),
            IspPreset(name: "M1", keywords: ["m1 limited", "m1 "], regions: [], recommended: false)
        ],
        "GB": [
            IspPreset(name: "BT", keywords: ["british telecommunications", "bt "], regions: [], recommended: true),
            IspPreset(name: "Virgin Media", keywords: ["virgin media"], regions: [], recommended: true),
            IspPreset(name: "Sky UK", keywords: ["sky uk", "british sky"], regions: [], recommended: false)
        ],
        "DE": [
            IspPreset(name: "Deutsche Telekom", keywords: ["deutsche telekom", "telekom deutschland"], regions: [], recommended: true),
            IspPreset(name: "Vodafone", keywords: ["vodafone", "kabel deutschland"], regions: [], recommended: true)
        ]
    ]

    public static func presets(for countryCode: String) -> [IspPreset] {
        byCountry[countryCode.uppercased()] ?? []
    }

    public static func findDatacenterKeyword(isp: String?, org: String?, asn: String?) -> String? {
        let combined = [isp, org, asn].compactMap { $0 }.joined(separator: " ").lowercased()
        guard !combined.isEmpty else { return nil }
        return datacenterKeywords.first { combined.contains($0) }
    }

    public static func isAllowedHomeBusiness(_ provider: String?) -> Bool {
        guard let lower = provider?.lowercased(), !lower.isEmpty else { return false }
        return homeBusinessAllowlist.contains { lower.contains($0) }
    }

    public static func matchesSelectedIsp(isp: String?, org: String?, asn: String?, selected: String?, countryCode: String) -> Bool {
        guard let selected, !selected.trimmingCharacters(in: .whitespaces).isEmpty else { return true }
        let haystack = [isp, org, asn].compactMap { $0 }.joined(separator: " ").lowercased()
        guard !haystack.isEmpty else { return false }
        if let preset = presets(for: countryCode).first(where: { $0.name.caseInsensitiveCompare(selected) == .orderedSame }) {
            return preset.keywords.contains { haystack.contains($0) }
        }
        return haystack.contains(selected.lowercased())
    }

    public static func regionPreferenceScore(ispName: String?, region: String?, countryCode: String) -> Int {
        guard let ispName, let region, !ispName.isEmpty, !region.isEmpty else { return 0 }
        guard let preset = presets(for: countryCode).first(where: {
            $0.name.caseInsensitiveCompare(ispName) == .orderedSame
        }), !preset.regions.isEmpty else { return 0 }
        return preset.regions.contains { $0.caseInsensitiveCompare(region) == .orderedSame } ? 1 : 0
    }
}

public enum AppGroupConfig {
    public static let groupId = "group.com.urhomeproxy.app"
    public static let tunnelBundleId = "com.urhomeproxy.app.tunnel"
    private static let lockedResultKey = "urhomeproxy.locked_result"
    private static let providerCacheKey = "urhomeproxy.provider_cache"
    private static let favoritesKey = "urhomeproxy.favorites"

    public static var sharedDefaults: UserDefaults {
        UserDefaults(suiteName: groupId) ?? .standard
    }

    public static func saveLockedResult(_ result: LockedResidentialResult?) {
        if let result, let data = try? JSONEncoder().encode(result) {
            sharedDefaults.set(data, forKey: lockedResultKey)
        } else {
            sharedDefaults.removeObject(forKey: lockedResultKey)
        }
    }

    public static func loadLockedResult() -> LockedResidentialResult? {
        guard let data = sharedDefaults.data(forKey: lockedResultKey) else { return nil }
        return try? JSONDecoder().decode(LockedResidentialResult.self, from: data)
    }

    public static func loadProviderCache() -> [String: CachedProviderRecord] {
        guard let data = sharedDefaults.data(forKey: providerCacheKey),
              let list = try? JSONDecoder().decode([CachedProviderRecord].self, from: data) else {
            return [:]
        }
        let now = Date().timeIntervalSince1970
        var dict: [String: CachedProviderRecord] = [:]
        for item in list where item.expiresAt > now {
            dict[item.providerClientId] = item
        }
        return dict
    }

    public static func saveProviderCache(_ dict: [String: CachedProviderRecord]) {
        let now = Date().timeIntervalSince1970
        let active = dict.values.filter { $0.expiresAt > now }
        if let data = try? JSONEncoder().encode(Array(active)) {
            sharedDefaults.set(data, forKey: providerCacheKey)
        }
    }

    public static func clearProviderCache() {
        sharedDefaults.removeObject(forKey: providerCacheKey)
    }

    public static func loadFavorites() -> [FavoriteNode] {
        guard let data = sharedDefaults.data(forKey: favoritesKey),
              let list = try? JSONDecoder().decode([FavoriteNode].self, from: data) else {
            return []
        }
        return list
    }

    public static func saveFavorites(_ items: [FavoriteNode]) {
        if let data = try? JSONEncoder().encode(Array(items.prefix(50))) {
            sharedDefaults.set(data, forKey: favoritesKey)
        }
    }
}
