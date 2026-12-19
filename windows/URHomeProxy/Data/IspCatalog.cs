using URHomeProxy.Models;

namespace URHomeProxy.Data;

public static class IspCatalog
{
    public static readonly string[] DatacenterKeywords =
    [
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
    ];

    public static readonly HashSet<string> DatacenterHotspotCities = new(StringComparer.OrdinalIgnoreCase)
    {
        "ashburn", "fremont", "secaucus", "clifton", "piscataway", "north bergen",
        "manassas", "reston", "sterling", "santa clara", "council bluffs",
        "the dalles", "hillsboro", "boardman", "quincy", "falkenstein",
        "nuremberg", "gravelines", "roubaix", "strasbourg"
    };

    public static bool IsDatacenterHotspot(string? city, string? region)
    {
        if (!string.IsNullOrWhiteSpace(city) && DatacenterHotspotCities.Contains(city.Trim()))
            return true;
        return false;
    }

    public static readonly HashSet<string> KnownDatacenterIps = new(StringComparer.OrdinalIgnoreCase)
    {
        "23.246.184.30",
        "23.246.184.33"
    };

    // Residential ISPs that proxycheck.io sometimes classifies as Business
    public static readonly string[] HomeBusinessAllowlist =
    [
        "cox", "comcast", "charter", "spectrum", "verizon", "at&t", "frontier",
        "centurylink", "lumen", "t-mobile", "optimum", "altice", "windstream",
        "mediacom", "rcn", "wow", "suddenlink", "cable one", "sparklight",
        "consolidated", "tds", "brightspeed", "astound", "google fiber", "ziply", "metronet",
        "ntt", "kddi", "softbank", "chunghwa", "hinet", "kt corporation", "sk broadband",
        "bt", "virgin media", "deutsche telekom", "vodafone", "orange", "rogers", "bell canada", "telstra"
    ];

    public static readonly Dictionary<string, IspPreset[]> ByCountry = new(StringComparer.OrdinalIgnoreCase)
    {
        ["US"] =
        [
            new("AT&T", ["at&t", "att", "at&t internet"], ["California", "Texas", "Florida", "Georgia", "Illinois", "Michigan", "Ohio", "Indiana", "Wisconsin", "Missouri", "North Carolina"], true),
            new("Comcast Xfinity", ["comcast", "xfinity"], ["California", "Florida", "Illinois", "Pennsylvania", "Washington", "Colorado", "Minnesota", "Massachusetts", "New Jersey", "Virginia", "Maryland", "Oregon"], true),
            new("Spectrum / Charter", ["spectrum", "charter", "time warner cable"], ["New York", "California", "Texas", "Ohio", "North Carolina", "Wisconsin", "Florida", "Missouri", "Kentucky"], true),
            new("Verizon Fios", ["verizon", "fios"], ["New York", "New Jersey", "Pennsylvania", "Virginia", "Maryland", "Massachusetts", "Connecticut"], true),
            new("Cox", ["cox communications", "cox"], ["Virginia", "Arizona", "Nevada", "Oklahoma", "California", "Florida"], false),
            new("Frontier", ["frontier"], ["California", "Texas", "Florida", "Connecticut", "New York"], false),
            new("CenturyLink / Lumen", ["centurylink", "lumen", "qwest"], ["Colorado", "Arizona", "Washington", "Oregon", "Minnesota", "Utah"], false),
            new("T-Mobile Home", ["t-mobile"], [], false),
        ],
        ["JP"] =
        [
            new("NTT", ["ntt", "nippon telegraph"], [], true),
            new("au / KDDI", ["kddi", "au one net"], [], true),
            new("SoftBank", ["softbank"], [], true),
            new("J:COM", ["j:com", "jcom", "jupiter telecommunication"], [], false),
            new("Sony NURO", ["nuro", "so-net", "sony network"], [], false),
        ],
        ["KR"] =
        [
            new("KT", ["kt corporation", "korea telecom"], [], true),
            new("SK Broadband", ["sk broadband", "sk telecom"], [], true),
            new("LG U+", ["lg u+", "lg dacomm"], [], true),
        ],
        ["TW"] =
        [
            new("中华电信 HiNet", ["chunghwa telecom", "hinet"], [], true),
            new("台湾大哥大", ["taiwan mobile"], [], false),
            new("远传电信", ["far eastone", "fareastone"], [], false),
        ],
        ["HK"] =
        [
            new("HKT / PCCW", ["hong kong telecommunications", "hkt", "pccw"], [], true),
            new("HKBN 香港宽频", ["hkbn", "hong kong broadband"], [], true),
            new("HGC 环球全域电讯", ["hgc", "hutchison"], [], false),
        ],
        ["SG"] =
        [
            new("Singtel", ["singtel", "singapore telecommunications"], [], true),
            new("StarHub", ["starhub"], [], true),
            new("M1", ["m1 limited", "m1 "], [], false),
            new("MyRepublic", ["myrepublic"], [], false),
        ],
        ["GB"] =
        [
            new("BT", ["british telecommunications", "bt "], [], true),
            new("Virgin Media", ["virgin media"], [], true),
            new("Sky UK", ["sky uk", "british sky"], [], false),
            new("TalkTalk", ["talktalk"], [], false),
        ],
        ["DE"] =
        [
            new("Deutsche Telekom", ["deutsche telekom", "telekom deutschland"], [], true),
            new("Vodafone", ["vodafone", "kabel deutschland"], [], true),
            new("1&1", ["1&1", "1und1"], [], false),
            new("o2 / Telefonica", ["telefonica", "o2 germany"], [], false),
        ],
        ["CA"] =
        [
            new("Rogers", ["rogers"], ["Ontario", "New Brunswick"], true),
            new("Bell Canada", ["bell canada"], ["Ontario", "Quebec"], true),
            new("Telus", ["telus"], ["British Columbia", "Alberta"], false),
        ],
        ["AU"] =
        [
            new("Telstra", ["telstra"], [], true),
            new("Optus", ["optus"], [], false),
            new("TPG", ["tpg"], [], false),
        ],
        ["FR"] =
        [
            new("Orange", ["orange", "france telecom"], [], true),
            new("Free", ["free sas", "proxad"], [], true),
            new("SFR", ["sfr"], [], false),
            new("Bouygues", ["bouygues"], [], false),
        ],
    };

    public static IspPreset[] GetPresets(string countryCode) =>
        ByCountry.TryGetValue(countryCode?.Trim() ?? "", out var presets) ? presets : [];

    public static string? FindDatacenterKeyword(string? isp, string? org, string? asn)
    {
        var combined = $"{isp} {org} {asn}".Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(combined)) return null;
        foreach (var kw in DatacenterKeywords)
        {
            if (combined.Contains(kw, StringComparison.Ordinal))
                return kw;
        }
        return null;
    }

    public static bool IsAllowedHomeBusinessIsp(string? provider)
    {
        if (string.IsNullOrWhiteSpace(provider)) return false;
        var lowered = provider.ToLowerInvariant();
        return HomeBusinessAllowlist.Any(kw => lowered.Contains(kw, StringComparison.Ordinal));
    }

    public static bool MatchesSelectedIsps(string? isp, string? org, string? asn, IReadOnlyList<string>? selected, string countryCode)
    {
        if (selected is null || selected.Count == 0) return true;
        if (selected.Any(s => string.IsNullOrWhiteSpace(s) || s.Equals("不限", StringComparison.OrdinalIgnoreCase) || s.Equals("any", StringComparison.OrdinalIgnoreCase)))
            return true;

        var haystack = $"{isp} {org} {asn}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(haystack)) return false;

        var presets = GetPresets(countryCode);
        foreach (var sel in selected)
        {
            var trimmed = sel.Trim();
            if (string.IsNullOrEmpty(trimmed)) continue;
            var preset = presets.FirstOrDefault(p => p.Name.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
            if (preset is not null)
            {
                if (preset.Keywords.Any(kw => haystack.Contains(kw, StringComparison.Ordinal)))
                    return true;
            }
            else if (haystack.Contains(trimmed.ToLowerInvariant(), StringComparison.Ordinal))
            {
                return true;
            }
        }
        return false;
    }

    public static int RegionPreferenceScore(string? ispName, string? region, string countryCode)
    {
        if (string.IsNullOrWhiteSpace(ispName) || string.IsNullOrWhiteSpace(region)) return 0;
        var presets = GetPresets(countryCode);
        var preset = presets.FirstOrDefault(p =>
            p.Name.Equals(ispName, StringComparison.OrdinalIgnoreCase) ||
            p.Keywords.Any(kw => ispName.Contains(kw, StringComparison.OrdinalIgnoreCase)));
        if (preset is null || preset.Regions.Length == 0) return 0;
        return preset.Regions.Any(r => r.Equals(region, StringComparison.OrdinalIgnoreCase)) ? 1 : 0;
    }
}
