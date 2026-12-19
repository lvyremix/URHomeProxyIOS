using URHomeProxy.Models;

namespace URHomeProxy.Data;

public static class CountryCatalog
{
    public static readonly HashSet<string> PinnedCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "US", "JP", "KR", "SG", "HK", "TW", "GB", "DE"
    };

    public static readonly Dictionary<string, string> ChineseNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["AF"] = "阿富汗", ["AL"] = "阿尔巴尼亚", ["DZ"] = "阿尔及利亚", ["AD"] = "安道尔",
        ["AO"] = "安哥拉", ["AR"] = "阿根廷", ["AM"] = "亚美尼亚", ["AU"] = "澳大利亚",
        ["AT"] = "奥地利", ["AZ"] = "阿塞拜疆", ["BH"] = "巴林", ["BD"] = "孟加拉国",
        ["BY"] = "白俄罗斯", ["BE"] = "比利时", ["BO"] = "玻利维亚", ["BA"] = "波黑",
        ["BR"] = "巴西", ["BG"] = "保加利亚", ["KH"] = "柬埔寨", ["CA"] = "加拿大",
        ["CL"] = "智利", ["CN"] = "中国", ["CO"] = "哥伦比亚", ["CR"] = "哥斯达黎加",
        ["HR"] = "克罗地亚", ["CY"] = "塞浦路斯", ["CZ"] = "捷克", ["DK"] = "丹麦",
        ["DO"] = "多米尼加", ["EC"] = "厄瓜多尔", ["EG"] = "埃及", ["EE"] = "爱沙尼亚",
        ["FI"] = "芬兰", ["FR"] = "法国", ["GE"] = "格鲁吉亚", ["DE"] = "德国",
        ["GR"] = "希腊", ["GT"] = "危地马拉", ["HK"] = "香港", ["HU"] = "匈牙利",
        ["IS"] = "冰岛", ["IN"] = "印度", ["ID"] = "印度尼西亚", ["IE"] = "爱尔兰",
        ["IL"] = "以色列", ["IT"] = "意大利", ["JP"] = "日本", ["JO"] = "约旦",
        ["KZ"] = "哈萨克斯坦", ["KE"] = "肯尼亚", ["KR"] = "韩国", ["KW"] = "科威特",
        ["LV"] = "拉脱维亚", ["LT"] = "立陶宛", ["LU"] = "卢森堡", ["MO"] = "澳门",
        ["MY"] = "马来西亚", ["MT"] = "马耳他", ["MX"] = "墨西哥", ["MD"] = "摩尔多瓦",
        ["MN"] = "蒙古", ["MA"] = "摩洛哥", ["NL"] = "荷兰", ["NZ"] = "新西兰",
        ["NG"] = "尼日利亚", ["MK"] = "北马其顿", ["NO"] = "挪威", ["OM"] = "阿曼",
        ["PK"] = "巴基斯坦", ["PA"] = "巴拿马", ["PY"] = "巴拉圭", ["PE"] = "秘鲁",
        ["PH"] = "菲律宾", ["PL"] = "波兰", ["PT"] = "葡萄牙", ["PR"] = "波多黎各",
        ["QA"] = "卡塔尔", ["RO"] = "罗马尼亚", ["RU"] = "俄罗斯", ["SA"] = "沙特阿拉伯",
        ["RS"] = "塞尔维亚", ["SG"] = "新加坡", ["SK"] = "斯洛伐克", ["SI"] = "斯洛文尼亚",
        ["ZA"] = "南非", ["ES"] = "西班牙", ["LK"] = "斯里兰卡", ["SE"] = "瑞典",
        ["CH"] = "瑞士", ["TW"] = "台湾", ["TH"] = "泰国", ["TR"] = "土耳其",
        ["UA"] = "乌克兰", ["AE"] = "阿联酋", ["GB"] = "英国", ["US"] = "美国",
        ["UY"] = "乌拉圭", ["UZ"] = "乌兹别克斯坦", ["VE"] = "委内瑞拉", ["VN"] = "越南"
    };

    public static readonly Dictionary<string, string> UsStateNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Alabama"] = "阿拉巴马州", ["Alaska"] = "阿拉斯加州", ["Arizona"] = "亚利桑那州",
        ["Arkansas"] = "阿肯色州", ["California"] = "加利福尼亚州", ["Colorado"] = "科罗拉多州",
        ["Connecticut"] = "康涅狄格州", ["Delaware"] = "特拉华州", ["Florida"] = "佛罗里达州",
        ["Georgia"] = "佐治亚州", ["Hawaii"] = "夏威夷州", ["Idaho"] = "爱达荷州",
        ["Illinois"] = "伊利诺伊州", ["Indiana"] = "印第安纳州", ["Iowa"] = "艾奥瓦州",
        ["Kansas"] = "堪萨斯州", ["Kentucky"] = "肯塔基州", ["Louisiana"] = "路易斯安那州",
        ["Maine"] = "缅因州", ["Maryland"] = "马里兰州", ["Massachusetts"] = "马萨诸塞州",
        ["Michigan"] = "密歇根州", ["Minnesota"] = "明尼苏达州", ["Mississippi"] = "密西西比州",
        ["Missouri"] = "密苏里州", ["Montana"] = "蒙大拿州", ["Nebraska"] = "内布拉斯加州",
        ["Nevada"] = "内华达州", ["New Hampshire"] = "新罕布什尔州", ["New Jersey"] = "新泽西州",
        ["New Mexico"] = "新墨西哥州", ["New York"] = "纽约州", ["North Carolina"] = "北卡罗来纳州",
        ["North Dakota"] = "北达科他州", ["Ohio"] = "俄亥俄州", ["Oklahoma"] = "俄克拉何马州",
        ["Oregon"] = "俄勒冈州", ["Pennsylvania"] = "宾夕法尼亚州", ["Rhode Island"] = "罗德岛州",
        ["South Carolina"] = "南卡罗来纳州", ["South Dakota"] = "南达科他州", ["Tennessee"] = "田纳西州",
        ["Texas"] = "得克萨斯州", ["Utah"] = "犹他州", ["Vermont"] = "佛蒙特州",
        ["Virginia"] = "弗吉尼亚州", ["Washington"] = "华盛顿州", ["West Virginia"] = "西弗吉尼亚州",
        ["Wisconsin"] = "威斯康星州", ["Wyoming"] = "怀俄明州", ["District of Columbia"] = "华盛顿特区"
    };

    public static string GetChineseName(string code, string? fallback = null)
    {
        if (string.IsNullOrWhiteSpace(code)) return fallback ?? "";
        return ChineseNames.TryGetValue(code.Trim(), out var zh) ? zh : (fallback ?? code.ToUpperInvariant());
    }

    public static List<CountryOption> SortCountries(IEnumerable<CountryOption> countries)
    {
        return countries
            .OrderByDescending(c => c.Pinned)
            .ThenByDescending(c => c.ProviderCount)
            .ThenBy(c => c.CountryCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
