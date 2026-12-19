using System.Text.Json.Serialization;

namespace URHomeProxy.Models;

public sealed record CountryOption(
    [property: JsonPropertyName("location_id")] string LocationId,
    [property: JsonPropertyName("country_code")] string CountryCode,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("chinese_name")] string ChineseName,
    [property: JsonPropertyName("provider_count")] int ProviderCount,
    [property: JsonPropertyName("pinned")] bool Pinned = false);

public sealed record IspPreset(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("keywords")] string[] Keywords,
    [property: JsonPropertyName("regions")] string[] Regions,
    [property: JsonPropertyName("recommended")] bool Recommended);

public sealed record ProviderCandidate(
    string ClientId,
    int Tier,
    long EstimatedBytesPerSecond,
    string[] ReputationFailedNames,
    string? Region,
    string? City,
    string? CountryCode);

public sealed record ProxyEndpoint(
    [property: JsonPropertyName("client_id")] string ClientId,
    [property: JsonPropertyName("proxy_host")] string ProxyHost,
    [property: JsonPropertyName("http_proxy_port")] int HttpProxyPort,
    [property: JsonPropertyName("https_proxy_port")] int? HttpsProxyPort,
    [property: JsonPropertyName("auth_token")] string AuthToken,
    [property: JsonPropertyName("https_proxy_url")] string? HttpsProxyUrl,
    [property: JsonPropertyName("http_proxy_url")] string? HttpProxyUrl,
    [property: JsonPropertyName("description")] string? Description = null,
    [property: JsonPropertyName("provider_client_id")] string? ProviderClientId = null)
{
    public string BasicHttpUrl => $"http://{Uri.EscapeDataString(AuthToken)}:x@{ProxyHost}:{HttpProxyPort}";

    public string MaskedToken =>
        AuthToken.Length <= 8
            ? "****"
            : $"{AuthToken[..4]}****{AuthToken[^4..]}";
}

public sealed record AccountInfo(
    [property: JsonPropertyName("connected")] bool Connected,
    [property: JsonPropertyName("auth_mode")] string AuthMode,
    [property: JsonPropertyName("email_masked")] string? EmailMasked,
    [property: JsonPropertyName("network_name")] string? NetworkName,
    [property: JsonPropertyName("plan_pro")] bool PlanPro,
    [property: JsonPropertyName("slot_limit")] int SlotLimit,
    [property: JsonPropertyName("active_proxy_count")] int ActiveProxyCount,
    [property: JsonPropertyName("persist_credentials")] bool PersistCredentials);

public sealed class HuntRequest
{
    [JsonPropertyName("country_location_id")]
    public string CountryLocationId { get; set; } = "";

    [JsonPropertyName("country_code")]
    public string CountryCode { get; set; } = "US";

    [JsonPropertyName("country_name")]
    public string CountryName { get; set; } = "美国";

    [JsonPropertyName("mode")]
    public string Mode { get; set; } = "fixed"; // "fixed" (provider-lock) | "random" (single-exit country lock)

    [JsonPropertyName("region")]
    public string? Region { get; set; }

    [JsonPropertyName("isps")]
    public List<string> Isps { get; set; } = [];

    [JsonPropertyName("require_residential")]
    public bool RequireResidential { get; set; } = true;

    [JsonPropertyName("require_native")]
    public bool RequireNative { get; set; } = false;

    [JsonPropertyName("require_clean_blacklist")]
    public bool RequireCleanBlacklist { get; set; } = true;

    [JsonPropertyName("require_not_proxy")]
    public bool RequireNotProxy { get; set; } = true;

    [JsonPropertyName("fraud_max")]
    public int FraudMax { get; set; } = 30;

    [JsonPropertyName("latency_max_ms")]
    public int LatencyMaxMs { get; set; } = 3500;

    [JsonPropertyName("max_attempts")]
    public int MaxAttempts { get; set; } = 25;

    [JsonPropertyName("warmup_seconds")]
    public int WarmupSeconds { get; set; } = 4;

    [JsonPropertyName("confirm_wait_sec")]
    public int ConfirmWaitSec { get; set; } = 12;

    [JsonPropertyName("skip_cached")]
    public bool SkipCached { get; set; } = true;

    [JsonPropertyName("replace_existing_proxy")]
    public bool ReplaceExistingProxy { get; set; } = true;

    [JsonPropertyName("auto_connect_proxy")]
    public bool AutoConnectProxy { get; set; } = true;

    [JsonPropertyName("auto_enable_system_proxy")]
    public bool AutoEnableSystemProxy { get; set; } = true;

    [JsonPropertyName("proxycheck_api_key")]
    public string? ProxyCheckApiKey { get; set; }
}

public sealed record StageOutcome(
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("status")] string Status, // pass | fail | info | degraded | error | skipped
    [property: JsonPropertyName("reason")] string? Reason,
    [property: JsonPropertyName("summary")] string Summary,
    [property: JsonPropertyName("data")] Dictionary<string, object?> Data);

public sealed record ExitDiagnostics(
    [property: JsonPropertyName("ipapi_hosting")] bool? IpApiHosting,
    [property: JsonPropertyName("ipapi_proxy")] bool? IpApiProxy,
    [property: JsonPropertyName("ipapi_mobile")] bool? IpApiMobile,
    [property: JsonPropertyName("ippure_residential")] bool? IpPureResidential,
    [property: JsonPropertyName("ippure_broadcast")] bool? IpPureBroadcast,
    [property: JsonPropertyName("ippure_fraud_score")] int? IpPureFraudScore,
    [property: JsonPropertyName("proxycheck_type")] string? ProxyCheckType,
    [property: JsonPropertyName("proxycheck_proxy")] string? ProxyCheckProxy,
    [property: JsonPropertyName("proxycheck_risk")] int? ProxyCheckRisk,
    [property: JsonPropertyName("scamalytics_score")] int? ScamalyticsScore,
    [property: JsonPropertyName("scamalytics_blacklists")] string[] ScamalyticsBlacklists,
    [property: JsonPropertyName("scamalytics_server")] bool? ScamalyticsServer,
    [property: JsonPropertyName("rdap_port43")] string? RdapPort43,
    [property: JsonPropertyName("rdap_network")] string? RdapNetwork);

public sealed record LockedResidentialResult(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("locked_at")] DateTimeOffset LockedAt,
    [property: JsonPropertyName("ip")] string Ip,
    [property: JsonPropertyName("country_code")] string CountryCode,
    [property: JsonPropertyName("country_name")] string CountryName,
    [property: JsonPropertyName("region")] string? Region,
    [property: JsonPropertyName("city")] string? City,
    [property: JsonPropertyName("isp")] string? Isp,
    [property: JsonPropertyName("org")] string? Org,
    [property: JsonPropertyName("asn")] string? Asn,
    [property: JsonPropertyName("latency_ms")] double LatencyMs,
    [property: JsonPropertyName("purity_score")] int PurityScore,
    [property: JsonPropertyName("is_residential")] bool IsResidential,
    [property: JsonPropertyName("is_native")] bool? IsNative,
    [property: JsonPropertyName("single_exit_probes")] string SingleExitProbes,
    [property: JsonPropertyName("diagnostics")] ExitDiagnostics Diagnostics,
    [property: JsonPropertyName("stages")] Dictionary<string, StageOutcome> Stages,
    [property: JsonPropertyName("proxy")] ProxyEndpoint Proxy);

public sealed record HuntStats(
    [property: JsonPropertyName("attempts")] int Attempts,
    [property: JsonPropertyName("rejected")] int Rejected,
    [property: JsonPropertyName("qualified")] int Qualified,
    [property: JsonPropertyName("candidates_total")] int CandidatesTotal,
    [property: JsonPropertyName("by_verdict")] Dictionary<string, int> ByVerdict);

public sealed record HuntEventMessage(
    [property: JsonPropertyName("seq")] long Seq,
    [property: JsonPropertyName("time")] long UnixMs,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("level")] string Level,
    [property: JsonPropertyName("message")] string Message,
    [property: JsonPropertyName("data")] object? Data = null);

public sealed record LocalProxyStatus(
    [property: JsonPropertyName("running")] bool Running,
    [property: JsonPropertyName("bind_address")] string BindAddress,
    [property: JsonPropertyName("port")] int Port,
    [property: JsonPropertyName("lan_share")] bool LanShare,
    [property: JsonPropertyName("routing_mode")] string RoutingMode, // "smart" | "global"
    [property: JsonPropertyName("system_proxy_enabled")] bool SystemProxyEnabled,
    [property: JsonPropertyName("upstream_locked_ip")] string? UpstreamLockedIp,
    [property: JsonPropertyName("upstream_country")] string? UpstreamCountry,
    [property: JsonPropertyName("active_connections")] int ActiveConnections,
    [property: JsonPropertyName("total_bytes_up")] long TotalBytesUp,
    [property: JsonPropertyName("total_bytes_down")] long TotalBytesDown,
    [property: JsonPropertyName("speed_up_bps")] long SpeedUpBps,
    [property: JsonPropertyName("speed_down_bps")] long SpeedDownBps,
    [property: JsonPropertyName("drift_status")] string DriftStatus,
    [property: JsonPropertyName("last_drift_check")] DateTimeOffset? LastDriftCheck);

public sealed class SavedCredentials
{
    public string AuthMode { get; set; } = "api_key"; // api_key | jwt | guest
    public string Token { get; set; } = "";
    public string? UpstreamSessionId { get; set; }
    public string? EmailMasked { get; set; }
    public string? NetworkName { get; set; }
    public bool PlanPro { get; set; }
}

public sealed class AppPreferences
{
    [JsonPropertyName("proxy_port")]
    public int ProxyPort { get; set; } = 18790;

    [JsonPropertyName("web_port")]
    public int WebPort { get; set; } = 18789;

    [JsonPropertyName("lan_share")]
    public bool LanShare { get; set; } = false;

    [JsonPropertyName("routing_mode")]
    public string RoutingMode { get; set; } = "smart"; // "smart" | "global"

    [JsonPropertyName("custom_bypass_domains")]
    public List<string> CustomBypassDomains { get; set; } = [];

    [JsonPropertyName("drift_watchdog_enabled")]
    public bool DriftWatchdogEnabled { get; set; } = true;

    [JsonPropertyName("drift_check_interval_sec")]
    public int DriftCheckIntervalSec { get; set; } = 180;

    [JsonPropertyName("proxycheck_api_key")]
    public string? ProxyCheckApiKey { get; set; }
}
