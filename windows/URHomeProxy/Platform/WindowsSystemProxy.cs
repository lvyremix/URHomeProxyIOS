using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace URHomeProxy.Platform;

public sealed record WinProxySettings(uint Flags, string Server, string Bypass, string Pac)
{
    public bool Matches(WinProxySettings other) =>
        Flags == other.Flags &&
        string.Equals(Server, other.Server, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(Bypass, other.Bypass, StringComparison.OrdinalIgnoreCase) &&
        ((Flags & WindowsSystemProxy.ProxyTypeAutoConfig) == 0 || string.Equals(Pac, other.Pac, StringComparison.Ordinal));
}

/// <summary>
/// Safe Windows System Proxy controller using wininet.dll InternetQueryOptionW / InternetSetOptionW.
/// Spawns a lightweight --proxy-watch child connected by stdin pipe so if the main app crashes or is killed,
/// the original Windows proxy configuration is automatically restored.
/// </summary>
public sealed class WindowsSystemProxy : IDisposable
{
    private const uint InternetOptionPerConnectionOption = 75;
    private const uint InternetOptionSettingsChanged = 39;
    private const uint InternetOptionRefresh = 37;
    private const uint InternetPerConnFlags = 1;
    private const uint InternetPerConnProxyServer = 2;
    private const uint InternetPerConnProxyBypass = 3;
    private const uint InternetPerConnAutoConfigUrl = 4;
    private const uint InternetPerConnFlagsUi = 10;

    public const uint ProxyTypeDirect = 1;
    public const uint ProxyTypeManual = 2;
    public const uint ProxyTypeAutoConfig = 4;
    public const uint ProxyTypeAutoDetect = 8;

    private readonly object _lock = new();
    private Process? _watchProcess;
    private StreamWriter? _watchPipe;
    private WinProxySettings? _before;
    private WinProxySettings? _active;

    public bool IsEnabled { get; private set; }

    [StructLayout(LayoutKind.Sequential)]
    private struct InternetPerConnOption
    {
        public uint Option;
        public IntPtr Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InternetPerConnOptionList
    {
        public uint Size;
        public IntPtr Connection;
        public uint OptionCount;
        public uint OptionError;
        public IntPtr Options;
    }

    [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool InternetQueryOptionW(IntPtr hInternet, uint dwOption, IntPtr lpBuffer, ref uint lpdwBufferLength);

    [DllImport("wininet.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool InternetSetOptionW(IntPtr hInternet, uint dwOption, IntPtr lpBuffer, uint dwBufferLength);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr hMem);

    public static WinProxySettings QueryCurrent()
    {
        var opts = new[]
        {
            new InternetPerConnOption { Option = InternetPerConnFlagsUi },
            new InternetPerConnOption { Option = InternetPerConnProxyServer },
            new InternetPerConnOption { Option = InternetPerConnProxyBypass },
            new InternetPerConnOption { Option = InternetPerConnAutoConfigUrl },
        };

        var optSize = Marshal.SizeOf<InternetPerConnOption>();
        var optPtr = Marshal.AllocHGlobal(optSize * opts.Length);
        var listSize = (uint)Marshal.SizeOf<InternetPerConnOptionList>();
        var listPtr = Marshal.AllocHGlobal((int)listSize);

        try
        {
            for (var i = 0; i < opts.Length; i++)
                Marshal.StructureToPtr(opts[i], optPtr + i * optSize, false);

            var list = new InternetPerConnOptionList
            {
                Size = listSize,
                Connection = IntPtr.Zero,
                OptionCount = (uint)opts.Length,
                OptionError = 0,
                Options = optPtr
            };
            Marshal.StructureToPtr(list, listPtr, false);

            if (!InternetQueryOptionW(IntPtr.Zero, InternetOptionPerConnectionOption, listPtr, ref listSize))
                throw new InvalidOperationException($"读取 Windows 系统代理失败 (Win32={Marshal.GetLastWin32Error()})");

            var results = new InternetPerConnOption[opts.Length];
            for (var i = 0; i < opts.Length; i++)
                results[i] = Marshal.PtrToStructure<InternetPerConnOption>(optPtr + i * optSize);

            string ReadAndFree(IntPtr p)
            {
                if (p == IntPtr.Zero) return "";
                try { return Marshal.PtrToStringUni(p) ?? ""; }
                finally { GlobalFree(p); }
            }

            return new WinProxySettings(
                unchecked((uint)results[0].Value.ToInt64()),
                ReadAndFree(results[1].Value),
                ReadAndFree(results[2].Value),
                ReadAndFree(results[3].Value));
        }
        finally
        {
            Marshal.FreeHGlobal(optPtr);
            Marshal.FreeHGlobal(listPtr);
        }
    }

    public static void WriteSettings(WinProxySettings settings)
    {
        var ptrServer = Marshal.StringToHGlobalUni(settings.Server ?? "");
        var ptrBypass = Marshal.StringToHGlobalUni(settings.Bypass ?? "");
        var ptrPac = Marshal.StringToHGlobalUni(settings.Pac ?? "");

        var opts = new[]
        {
            new InternetPerConnOption { Option = InternetPerConnFlags, Value = (IntPtr)settings.Flags },
            new InternetPerConnOption { Option = InternetPerConnProxyServer, Value = ptrServer },
            new InternetPerConnOption { Option = InternetPerConnProxyBypass, Value = ptrBypass },
            new InternetPerConnOption { Option = InternetPerConnAutoConfigUrl, Value = ptrPac },
        };

        var optSize = Marshal.SizeOf<InternetPerConnOption>();
        var optPtr = Marshal.AllocHGlobal(optSize * opts.Length);
        var listSize = (uint)Marshal.SizeOf<InternetPerConnOptionList>();
        var listPtr = Marshal.AllocHGlobal((int)listSize);

        try
        {
            for (var i = 0; i < opts.Length; i++)
                Marshal.StructureToPtr(opts[i], optPtr + i * optSize, false);

            var list = new InternetPerConnOptionList
            {
                Size = listSize,
                Connection = IntPtr.Zero,
                OptionCount = (uint)opts.Length,
                OptionError = 0,
                Options = optPtr
            };
            Marshal.StructureToPtr(list, listPtr, false);

            if (!InternetSetOptionW(IntPtr.Zero, InternetOptionPerConnectionOption, listPtr, listSize))
                throw new InvalidOperationException($"设置 Windows 系统代理失败 (Win32={Marshal.GetLastWin32Error()})");

            InternetSetOptionW(IntPtr.Zero, InternetOptionSettingsChanged, IntPtr.Zero, 0);
            InternetSetOptionW(IntPtr.Zero, InternetOptionRefresh, IntPtr.Zero, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(ptrServer);
            Marshal.FreeHGlobal(ptrBypass);
            Marshal.FreeHGlobal(ptrPac);
            Marshal.FreeHGlobal(optPtr);
            Marshal.FreeHGlobal(listPtr);
        }
    }

    public static bool HasOtherActiveProxy(WinProxySettings settings) =>
        (settings.Flags & (ProxyTypeManual | ProxyTypeAutoConfig | ProxyTypeAutoDetect)) != 0;

    public void Enable(string proxyAddress, bool forceTakeover = false)
    {
        lock (_lock)
        {
            if (IsEnabled && _active is not null && string.Equals(_active.Server, proxyAddress, StringComparison.OrdinalIgnoreCase))
                return;

            DisableInternal();

            var before = QueryCurrent();
            var active = new WinProxySettings(
                ProxyTypeDirect | ProxyTypeManual,
                proxyAddress,
                "localhost;127.*;10.*;172.16.*;172.17.*;172.18.*;172.19.*;172.2*;172.30.*;172.31.*;192.168.*;<local>",
                "");

            if (!forceTakeover && HasOtherActiveProxy(before) && !before.Matches(active))
            {
                throw new InvalidOperationException(
                    $"检测到系统已启用其他代理（{before.Server} / PAC={before.Pac}），为避免冲突未强制接管；如需切换请勾选强制接管或先关闭 Clash 等软件的系统代理");
            }

            StartCrashWatchdog(before, active);
            WriteSettings(active);

            _before = before;
            _active = active;
            IsEnabled = true;
        }
    }

    public void Disable()
    {
        lock (_lock) DisableInternal();
    }

    private void DisableInternal()
    {
        if (!IsEnabled) return;
        try
        {
            if (_watchPipe is not null)
            {
                _watchPipe.Dispose();
                _watchPipe = null;
                _watchProcess?.WaitForExit(3000);
            }
            else if (_before is not null && _active is not null)
            {
                var current = QueryCurrent();
                if (current.Matches(_active))
                    WriteSettings(_before);
            }
        }
        catch
        {
            try
            {
                if (_before is not null) WriteSettings(_before);
            }
            catch { }
        }
        finally
        {
            try { _watchProcess?.Dispose(); } catch { }
            _watchProcess = null;
            _before = null;
            _active = null;
            IsEnabled = false;
        }
    }

    private void StartCrashWatchdog(WinProxySettings before, WinProxySettings active)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var psi = new ProcessStartInfo(exe, "--proxy-watch")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
            };
            var proc = Process.Start(psi);
            if (proc is null) return;
            var payload = JsonSerializer.Serialize(new WatchPayload(before, active));
            proc.StandardInput.WriteLine(payload);
            proc.StandardInput.Flush();
            var ready = proc.StandardOutput.ReadLine();
            if (ready == "ready")
            {
                _watchProcess = proc;
                _watchPipe = proc.StandardInput;
            }
            else
            {
                try { proc.Kill(); proc.Dispose(); } catch { }
            }
        }
        catch
        {
            // Fallback: direct restore in Disable()
        }
    }

    public static int RunWatchdogMain()
    {
        try
        {
            var line = Console.In.ReadLine();
            if (string.IsNullOrWhiteSpace(line)) return 1;
            var payload = JsonSerializer.Deserialize<WatchPayload>(line);
            if (payload is null) return 1;

            Console.Out.WriteLine("ready");
            Console.Out.Flush();

            // Block until parent closes pipe or exits/crashes
            while (Console.In.ReadLine() is not null) { }

            var current = QueryCurrent();
            if (current.Matches(payload.Active))
                WriteSettings(payload.Before);
            return 0;
        }
        catch
        {
            return 1;
        }
    }

    public void Dispose() => Disable();

    private sealed record WatchPayload(WinProxySettings Before, WinProxySettings Active);
}
