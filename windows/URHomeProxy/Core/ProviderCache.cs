using System.Text.Json;
using URHomeProxy.Data;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

public sealed record CachedProviderEntry(
    string ProviderClientId,
    string CountryCode,
    string Verdict,
    string Reason,
    long ExpiresAtUnix);

/// <summary>
/// Provider cache and bad-batch tracker inspired by Muse-UR:
/// - Skips providers with reputation_failed_names
/// - Detects crowded batches (same 7-char client_id prefix >= 6 -> deprioritized)
/// - Auto-skips remaining providers in a batch after 2 failures and 0 successes
/// - Persists datacenter / blacklist / dead verdicts with verdict-specific TTLs
/// </summary>
public sealed class ProviderCache
{
    public const int CrowdThreshold = 6;
    public const int BadBatchThreshold = 2;

    private static readonly Dictionary<string, TimeSpan> VerdictTtls = new(StringComparer.OrdinalIgnoreCase)
    {
        ["datacenter"] = TimeSpan.FromDays(7),
        ["high_risk"] = TimeSpan.FromDays(7),
        ["blacklist"] = TimeSpan.FromDays(7),
        ["isp_mismatch"] = TimeSpan.FromDays(3),
        ["country_mismatch"] = TimeSpan.FromDays(7),
        ["dead"] = TimeSpan.FromHours(6),
        ["unstable"] = TimeSpan.FromHours(24),
        ["detector_failed"] = TimeSpan.FromHours(24),
        ["qualified"] = TimeSpan.FromDays(14),
    };

    private readonly string? _persistPath;
    private readonly object _lock = new();
    private readonly Dictionary<string, CachedProviderEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _batchBad = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _batchGood = new(StringComparer.OrdinalIgnoreCase);

    public ProviderCache(string? persistPath = null)
    {
        _persistPath = persistPath;
        Load();
    }

    public static string BatchPrefix(string clientId) =>
        string.IsNullOrEmpty(clientId) ? "" : (clientId.Length <= 7 ? clientId : clientId[..7]);

    public void ResetBatchTracker()
    {
        lock (_lock)
        {
            _batchBad.Clear();
            _batchGood.Clear();
        }
    }

    public void MarkBadBatch(string? providerClientId)
    {
        if (string.IsNullOrEmpty(providerClientId)) return;
        var prefix = BatchPrefix(providerClientId);
        lock (_lock)
            _batchBad[prefix] = _batchBad.GetValueOrDefault(prefix) + 1;
    }

    public void MarkQualifiedBatch(string? providerClientId)
    {
        if (string.IsNullOrEmpty(providerClientId)) return;
        var prefix = BatchPrefix(providerClientId);
        lock (_lock)
            _batchGood[prefix] = _batchGood.GetValueOrDefault(prefix) + 1;
    }

    public bool IsBadBatch(string? providerClientId)
    {
        if (string.IsNullOrEmpty(providerClientId)) return false;
        var prefix = BatchPrefix(providerClientId);
        lock (_lock)
            return _batchBad.GetValueOrDefault(prefix) >= BadBatchThreshold && _batchGood.GetValueOrDefault(prefix) == 0;
    }

    public void Record(string? providerClientId, string countryCode, string verdict, string reason)
    {
        if (string.IsNullOrEmpty(providerClientId)) return;
        var ttl = VerdictTtls.TryGetValue(verdict, out var t) ? t : TimeSpan.FromHours(24);
        var exp = DateTimeOffset.UtcNow.Add(ttl).ToUnixTimeSeconds();
        lock (_lock)
        {
            _entries[providerClientId] = new CachedProviderEntry(providerClientId, countryCode, verdict, reason, exp);
        }
        Save();
    }

    public bool ShouldSkip(string? providerClientId, bool skipCached)
    {
        if (!skipCached || string.IsNullOrEmpty(providerClientId)) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_lock)
        {
            if (_entries.TryGetValue(providerClientId, out var entry))
            {
                if (entry.ExpiresAtUnix <= now)
                {
                    _entries.Remove(providerClientId);
                    return false;
                }
                // Never skip previously verified residential providers!
                if (string.Equals(entry.Verdict, "qualified", StringComparison.OrdinalIgnoreCase))
                    return false;
                return true;
            }
        }
        return false;
    }

    public bool IsPreviouslyQualified(string? providerClientId)
    {
        if (string.IsNullOrEmpty(providerClientId)) return false;
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        lock (_lock)
        {
            return _entries.TryGetValue(providerClientId, out var entry)
                && entry.ExpiresAtUnix > now
                && string.Equals(entry.Verdict, "qualified", StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
            _batchBad.Clear();
            _batchGood.Clear();
        }
        Save();
    }

    public int Count
    {
        get { lock (_lock) return _entries.Count; }
    }

    public List<ProviderCandidate> FilterAndSort(
        IEnumerable<ProviderCandidate> providers,
        string countryCode,
        string? regionFilter,
        string? preferredIsp,
        bool skipCached)
    {
        var list = providers.ToList();
        var prefixCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in list)
        {
            var pref = BatchPrefix(p.ClientId);
            prefixCounts[pref] = prefixCounts.GetValueOrDefault(pref) + 1;
        }

        var kept = new List<ProviderCandidate>();
        foreach (var p in list)
        {
            if (p.ReputationFailedNames.Length > 0) continue;
            if (ShouldSkip(p.ClientId, skipCached)) continue;
            if (IsBadBatch(p.ClientId)) continue;
            if (!string.IsNullOrWhiteSpace(regionFilter) &&
                !string.Equals(p.Region, regionFilter, StringComparison.OrdinalIgnoreCase))
                continue;
            kept.Add(p);
        }

        kept.Sort((a, b) =>
        {
            var crowdA = prefixCounts.GetValueOrDefault(BatchPrefix(a.ClientId)) >= CrowdThreshold ? 1 : 0;
            var crowdB = prefixCounts.GetValueOrDefault(BatchPrefix(b.ClientId)) >= CrowdThreshold ? 1 : 0;
            if (crowdA != crowdB) return crowdA.CompareTo(crowdB);

            var qualA = IsPreviouslyQualified(a.ClientId) ? 0 : 1;
            var qualB = IsPreviouslyQualified(b.ClientId) ? 0 : 1;
            if (qualA != qualB) return qualA.CompareTo(qualB);

            if (string.IsNullOrWhiteSpace(regionFilter))
            {
                var hotA = IspCatalog.IsDatacenterHotspot(a.City, a.Region) ? 1 : 0;
                var hotB = IspCatalog.IsDatacenterHotspot(b.City, b.Region) ? 1 : 0;
                if (hotA != hotB) return hotA.CompareTo(hotB);
            }

            var regA = IspCatalog.RegionPreferenceScore(preferredIsp, a.Region, countryCode);
            var regB = IspCatalog.RegionPreferenceScore(preferredIsp, b.Region, countryCode);
            if (regA != regB) return regB.CompareTo(regA);

            if (a.Tier != b.Tier) return a.Tier.CompareTo(b.Tier);

            return b.EstimatedBytesPerSecond.CompareTo(a.EstimatedBytesPerSecond);
        });

        return kept;
    }

    private void Load()
    {
        if (string.IsNullOrWhiteSpace(_persistPath) || !File.Exists(_persistPath)) return;
        try
        {
            var json = File.ReadAllText(_persistPath);
            var items = JsonSerializer.Deserialize<List<CachedProviderEntry>>(json);
            if (items is null) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lock (_lock)
            {
                foreach (var e in items)
                {
                    if (e.ExpiresAtUnix > now)
                        _entries[e.ProviderClientId] = e;
                }
            }
        }
        catch { }
    }

    private void Save()
    {
        if (string.IsNullOrWhiteSpace(_persistPath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_persistPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            List<CachedProviderEntry> snapshot;
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            lock (_lock)
            {
                snapshot = _entries.Values.Where(e => e.ExpiresAtUnix > now).ToList();
            }
            var tmp = _persistPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
            File.Move(tmp, _persistPath, overwrite: true);
        }
        catch { }
    }
}
