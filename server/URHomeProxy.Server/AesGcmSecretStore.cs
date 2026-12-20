using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace URHomeProxy.Server;

/// <summary>
/// Cross-platform AES-256-GCM encrypted file store for Linux/Docker/Windows/macOS.
/// Key comes from URHOME_MASTER_KEY env var (SHA-256 derived) or a persistent 0600 random key file.
/// </summary>
public sealed class AesGcmSecretStore
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] Magic = "URHGCM01"u8.ToArray();

    private readonly byte[] _key;

    public AesGcmSecretStore(string dataDir, string? envMasterKey = null)
    {
        Directory.CreateDirectory(dataDir);
        if (!string.IsNullOrWhiteSpace(envMasterKey))
        {
            _key = SHA256.HashData(Encoding.UTF8.GetBytes(envMasterKey));
            return;
        }

        var keyPath = Path.Combine(dataDir, ".master.key");
        if (File.Exists(keyPath))
        {
            var raw = File.ReadAllBytes(keyPath);
            if (raw.Length == 32)
            {
                _key = raw;
                return;
            }
        }

        _key = RandomNumberGenerator.GetBytes(32);
        WriteFileAtomic(keyPath, _key);
        TryRestrictPermissions(keyPath);
    }

    public byte[] Protect(byte[] plaintext)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[TagSize];

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plaintext, ciphertext, tag, Magic);

        var output = new byte[Magic.Length + NonceSize + TagSize + ciphertext.Length];
        Buffer.BlockCopy(Magic, 0, output, 0, Magic.Length);
        Buffer.BlockCopy(nonce, 0, output, Magic.Length, NonceSize);
        Buffer.BlockCopy(tag, 0, output, Magic.Length + NonceSize, TagSize);
        Buffer.BlockCopy(ciphertext, 0, output, Magic.Length + NonceSize + TagSize, ciphertext.Length);
        return output;
    }

    public byte[] Unprotect(byte[] blob)
    {
        var headerLen = Magic.Length + NonceSize + TagSize;
        if (blob.Length < headerLen || !blob.AsSpan(0, Magic.Length).SequenceEqual(Magic))
            throw new CryptographicException("Invalid encrypted file header");

        var nonce = blob.AsSpan(Magic.Length, NonceSize);
        var tag = blob.AsSpan(Magic.Length + NonceSize, TagSize);
        var ciphertext = blob.AsSpan(headerLen);
        var plaintext = new byte[ciphertext.Length];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(nonce, ciphertext, tag, plaintext, Magic);
        return plaintext;
    }

    public void SaveObject<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(value));
        var blob = Protect(json);
        WriteFileAtomic(path, blob);
        TryRestrictPermissions(path);
    }

    public T? LoadObject<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            var blob = File.ReadAllBytes(path);
            if (blob.Length == 0) return null;
            var json = Unprotect(blob);
            return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(json));
        }
        catch
        {
            return null;
        }
    }

    public static void WriteFileAtomic(string path, byte[] content)
    {
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, content);
        File.Move(tmp, path, overwrite: true);
    }

    public static void TryRestrictPermissions(string path)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS()) return;
        try
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
        catch { }
    }
}

public sealed class ServerAuthConfig
{
    public string PasswordSaltBase64 { get; set; } = "";
    public string PasswordHashBase64 { get; set; } = "";
    public string SubToken { get; set; } = "";
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public static class ServerAuthManager
{
    private const int Pbkdf2Iterations = 120_000;

    public static (ServerAuthConfig Config, string? GeneratedPlainPassword) LoadOrCreate(string path, string? envPassword)
    {
        ServerAuthConfig? existing = null;
        if (File.Exists(path))
        {
            try
            {
                existing = JsonSerializer.Deserialize<ServerAuthConfig>(File.ReadAllText(path));
            }
            catch { }
        }

        string? generated = null;
        var cfg = existing ?? new ServerAuthConfig();
        var dirty = false;

        if (string.IsNullOrWhiteSpace(cfg.SubToken))
        {
            cfg.SubToken = GenerateToken(24);
            dirty = true;
        }

        if (!string.IsNullOrWhiteSpace(envPassword))
        {
            if (string.IsNullOrWhiteSpace(cfg.PasswordHashBase64) || !VerifyPassword(cfg, envPassword))
            {
                SetPassword(cfg, envPassword);
                dirty = true;
            }
        }
        else if (string.IsNullOrWhiteSpace(cfg.PasswordHashBase64))
        {
            generated = GenerateReadablePassword(14);
            SetPassword(cfg, generated);
            dirty = true;
        }

        if (dirty)
        {
            cfg.UpdatedAt = DateTimeOffset.UtcNow;
            Save(path, cfg);
        }

        return (cfg, generated);
    }

    public static void Save(string path, ServerAuthConfig cfg)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = JsonSerializer.Serialize(cfg, new JsonSerializerOptions { WriteIndented = true });
        AesGcmSecretStore.WriteFileAtomic(path, Encoding.UTF8.GetBytes(json));
        AesGcmSecretStore.TryRestrictPermissions(path);
    }

    public static void SetPassword(ServerAuthConfig cfg, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, 32);
        cfg.PasswordSaltBase64 = Convert.ToBase64String(salt);
        cfg.PasswordHashBase64 = Convert.ToBase64String(hash);
    }

    public static bool VerifyPassword(ServerAuthConfig cfg, string supplied)
    {
        if (string.IsNullOrEmpty(supplied) || string.IsNullOrEmpty(cfg.PasswordSaltBase64) || string.IsNullOrEmpty(cfg.PasswordHashBase64))
            return false;
        try
        {
            var salt = Convert.FromBase64String(cfg.PasswordSaltBase64);
            var expected = Convert.FromBase64String(cfg.PasswordHashBase64);
            var actual = Rfc2898DeriveBytes.Pbkdf2(supplied, salt, Pbkdf2Iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch
        {
            return false;
        }
    }

    public static bool ConstantTimeEquals(string? a, string? b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b)) return false;
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }

    public static string GenerateToken(int bytes = 24) =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(bytes))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');

    private static string GenerateReadablePassword(int length)
    {
        const string alphabet = "abcdefghjkmnpqrstuvwxyzABCDEFGHJKLMNPQRSTUVWXYZ23456789";
        var chars = new char[length];
        for (var i = 0; i < length; i++)
            chars[i] = alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)];
        return new string(chars);
    }
}
