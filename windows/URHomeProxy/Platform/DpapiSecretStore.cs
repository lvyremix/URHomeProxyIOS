using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using URHomeProxy.Models;

namespace URHomeProxy.Platform;

/// <summary>
/// Encrypts/decrypts local credentials using Windows DPAPI (crypt32.dll CryptProtectData).
/// Zero external NuGet packages required; credentials can only be decrypted by the same Windows user account.
/// </summary>
public sealed class DpapiSecretStore
{
    private readonly string _path;

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        IntPtr pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    public DpapiSecretStore(string path)
    {
        _path = path;
    }

    public static byte[] Protect(byte[] plain)
    {
        var inPtr = Marshal.AllocHGlobal(plain.Length);
        try
        {
            Marshal.Copy(plain, 0, inPtr, plain.Length);
            var inBlob = new DataBlob { Size = plain.Length, Data = inPtr };
            if (!CryptProtectData(ref inBlob, "URHomeProxy", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var outBlob))
                throw new InvalidOperationException($"DPAPI 加密失败 (Win32={Marshal.GetLastWin32Error()})");
            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally
            {
                if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }

    public static byte[] Unprotect(byte[] cipher)
    {
        var inPtr = Marshal.AllocHGlobal(cipher.Length);
        try
        {
            Marshal.Copy(cipher, 0, inPtr, cipher.Length);
            var inBlob = new DataBlob { Size = cipher.Length, Data = inPtr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 1, out var outBlob))
                throw new InvalidOperationException($"DPAPI 解密失败 (Win32={Marshal.GetLastWin32Error()})");
            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally
            {
                if (outBlob.Data != IntPtr.Zero) LocalFree(outBlob.Data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inPtr);
        }
    }

    public void Save(SavedCredentials creds)
    {
        var dir = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(creds));
        var protectedBytes = Protect(jsonBytes);
        var tmp = _path + ".tmp";
        File.WriteAllBytes(tmp, protectedBytes);
        File.Move(tmp, _path, overwrite: true);
    }

    public SavedCredentials? Load()
    {
        if (!File.Exists(_path)) return null;
        try
        {
            var cipher = File.ReadAllBytes(_path);
            if (cipher.Length == 0) return null;
            var plain = Unprotect(cipher);
            return JsonSerializer.Deserialize<SavedCredentials>(Encoding.UTF8.GetString(plain));
        }
        catch
        {
            return null;
        }
    }

    public void Clear()
    {
        try { if (File.Exists(_path)) File.Delete(_path); } catch { }
    }

    public static void SaveObject<T>(string path, T obj)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var jsonBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(obj));
        var protectedBytes = Protect(jsonBytes);
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, protectedBytes);
        File.Move(tmp, path, overwrite: true);
    }

    public static T? LoadObject<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        try
        {
            var cipher = File.ReadAllBytes(path);
            if (cipher.Length == 0) return null;
            var plain = Unprotect(cipher);
            return JsonSerializer.Deserialize<T>(Encoding.UTF8.GetString(plain));
        }
        catch
        {
            return null;
        }
    }
}
