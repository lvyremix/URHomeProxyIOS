using System.Text.Json;
using URHomeProxy.Models;

namespace URHomeProxy.Core;

/// <summary>
/// Persists previously verified residential provider nodes so users can reconnect
/// to high-purity home exits in one click without re-rolling.
/// </summary>
public sealed class FavoriteStore
{
    private const int MaxEntries = 50;
    private readonly string? _persistPath;
    private readonly object _lock = new();
    private readonly List<FavoriteNode> _items = [];

    public FavoriteStore(string? persistPath = null)
    {
        _persistPath = persistPath;
        Load();
    }

    public List<FavoriteNode> List()
    {
        lock (_lock) return _items.ToList();
    }

    public FavoriteNode? Get(string providerClientId)
    {
        lock (_lock)
            return _items.FirstOrDefault(x => string.Equals(x.ProviderClientId, providerClientId, StringComparison.OrdinalIgnoreCase));
    }

    public void Upsert(FavoriteNode node)
    {
        if (string.IsNullOrWhiteSpace(node.ProviderClientId)) return;
        lock (_lock)
        {
            _items.RemoveAll(x => string.Equals(x.ProviderClientId, node.ProviderClientId, StringComparison.OrdinalIgnoreCase));
            _items.Insert(0, node);
            if (_items.Count > MaxEntries)
                _items.RemoveRange(MaxEntries, _items.Count - MaxEntries);
        }
        Save();
    }

    public bool Remove(string providerClientId)
    {
        bool removed;
        lock (_lock)
        {
            removed = _items.RemoveAll(x => string.Equals(x.ProviderClientId, providerClientId, StringComparison.OrdinalIgnoreCase)) > 0;
        }
        if (removed) Save();
        return removed;
    }

    public void Clear()
    {
        lock (_lock) _items.Clear();
        Save();
    }

    private void Load()
    {
        if (string.IsNullOrEmpty(_persistPath) || !File.Exists(_persistPath)) return;
        try
        {
            var json = File.ReadAllText(_persistPath);
            var list = JsonSerializer.Deserialize<List<FavoriteNode>>(json);
            if (list is null) return;
            lock (_lock)
            {
                _items.Clear();
                foreach (var item in list.Take(MaxEntries))
                {
                    if (!string.IsNullOrWhiteSpace(item.ProviderClientId))
                        _items.Add(item);
                }
            }
        }
        catch { }
    }

    private void Save()
    {
        if (string.IsNullOrEmpty(_persistPath)) return;
        try
        {
            var dir = Path.GetDirectoryName(_persistPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            List<FavoriteNode> snapshot;
            lock (_lock) snapshot = _items.ToList();
            var tmp = _persistPath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _persistPath, overwrite: true);
        }
        catch { }
    }
}
