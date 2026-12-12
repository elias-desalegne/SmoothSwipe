using System.Runtime.InteropServices;

namespace SmoothSwipe.Native;

/// <summary>
/// Windows display brightness controller supporting:
/// 1. Built-in laptop panels via WMI (WmiMonitorBrightness / WmiMonitorBrightnessMethods)
/// 2. Kernel LCD driver fallback via DeviceIoControl (\\.\LCD IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS)
/// 3. External desktop monitors via Win32 DDC/CI (dxva2.dll) as automatic fallback.
/// </summary>
internal sealed class DisplayBrightness : IDisposable
{
    private static readonly TimeSpan RetryCooldown = TimeSpan.FromSeconds(2);

    private double _cachedBrightness = -1;
    private int _lastAppliedInt = -1;
    private int _hardwareBrightness = -1;
    private int[]? _supportedWmiLevels;
    private DateTime _lastReadUtc = DateTime.MinValue;
    private DateTime _retryAfterUtc = DateTime.MinValue;
    private readonly object _writeLock = new();
    private int _pendingWriteLevel = -1;
    private bool _writeWorkerRunning;
    private bool _lcdIoctlUnavailable;

    // Cached WMI objects (used exclusively on the serialized background write worker)
    private dynamic? _cachedWmiService;
    private readonly List<dynamic> _cachedWmiMethods = [];
    private int _readingAsync;

    public DisplayBrightness()
    {
        PrewarmAsync();
    }

    public void PrewarmAsync()
    {
        _ = Task.Run(() =>
        {
            int read = ReadCurrentBrightness();
            if (read >= 0)
            {
                _cachedBrightness = read;
                _lastAppliedInt = read;
                _hardwareBrightness = read;
                _lastReadUtc = DateTime.UtcNow;
            }
            if (_cachedWmiMethods.Count == 0)
            {
                _ = RefreshCachedWmiMethods();
            }
        });
    }

    public int AdjustBrightnessPercent(double deltaPercent)
    {
        DateTime now = DateTime.UtcNow;
        if (now < _retryAfterUtc) return -1;

        try
        {
            double current = _cachedBrightness;
            if (current < 0)
            {
                RefreshBrightnessAsync();
                return -1;
            }

            if ((now - _lastReadUtc).TotalSeconds > 12.0)
            {
                RefreshBrightnessAsync();
            }

            double next = Math.Clamp(current + deltaPercent, 0.0, 100.0);
            int targetInt = (int)Math.Round(next);

            if (targetInt != _lastAppliedInt)
            {
                _lastAppliedInt = targetInt;
                EnqueueBrightnessWrite(targetInt);
            }

            _cachedBrightness = next;
            return targetInt;
        }
        catch
        {
            _retryAfterUtc = now + RetryCooldown;
            return -1;
        }
    }

    private void RefreshBrightnessAsync()
    {
        if (Interlocked.CompareExchange(ref _readingAsync, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                int read = ReadCurrentBrightness();
                if (read >= 0)
                {
                    if (_cachedBrightness < 0)
                    {
                        _cachedBrightness = read;
                        _lastAppliedInt = read;
                        _hardwareBrightness = read;
                    }
                    _lastReadUtc = DateTime.UtcNow;
                }
                else
                {
                    _retryAfterUtc = DateTime.UtcNow + RetryCooldown;
                }
            }
            finally
            {
                Volatile.Write(ref _readingAsync, 0);
            }
        });
    }

    private void EnqueueBrightnessWrite(int targetInt)
    {
        lock (_writeLock)
        {
            _pendingWriteLevel = targetInt;
            if (_writeWorkerRunning) return;
            _writeWorkerRunning = true;
        }

        _ = Task.Run(() =>
        {
            while (true)
            {
                int target;
                lock (_writeLock)
                {
                    target = _pendingWriteLevel;
                    if (target < 0 || target == _hardwareBrightness)
                    {
                        _pendingWriteLevel = -1;
                        _writeWorkerRunning = false;
                        return;
                    }
                }

                int currentHw = _hardwareBrightness;
                int nextStep;
                if (currentHw < 0)
                {
                    nextStep = target;
                }
                else
                {
                    int diff = target - currentHw;
                    // Adaptive slew: step smoothly through intermediate 1-3% levels so rapid
                    // WMI updates never "chop" across big jumps, while still catching up fast.
                    int mag = Math.Abs(diff);
                    int stepSize = mag <= 3 ? 1 : (int)Math.Ceiling(mag / 3.0);
                    nextStep = currentHw + Math.Sign(diff) * stepSize;
                }

                if (SetBrightness(nextStep))
                {
                    _hardwareBrightness = nextStep;
                }
                else
                {
                    _retryAfterUtc = DateTime.UtcNow + RetryCooldown;
                    lock (_writeLock)
                    {
                        _pendingWriteLevel = -1;
                        _writeWorkerRunning = false;
                    }
                    return;
                }
            }
        });
    }

    private int ReadCurrentBrightness()
    {
        int wmi = ReadWmiBrightness();
        if (wmi >= 0) return wmi;

        int lcd = ReadLcdIoctlBrightness();
        if (lcd >= 0) return lcd;

        return ReadDdcBrightness();
    }

    private bool SetBrightness(int levelPercent)
    {
        if (!_lcdIoctlUnavailable)
        {
            if (SetLcdIoctlBrightness(levelPercent)) return true;
            _lcdIoctlUnavailable = true;
        }
        if (SetWmiBrightnessCached(levelPercent)) return true;
        return SetDdcBrightness(levelPercent);
    }

    private int ReadWmiBrightness()
    {
        dynamic? service = ConnectWmi();
        if (service is null) return -1;

        dynamic? items = null;
        try
        {
            items = service.ExecQuery("SELECT CurrentBrightness, Level, Active FROM WmiMonitorBrightness");

            foreach (dynamic item in items)
            {
                try
                {
                    bool isActive = true;
                    try { isActive = Convert.ToBoolean(item.Active); } catch { }

                    if (!isActive) continue;

                    int val = Math.Clamp(Convert.ToInt32(item.CurrentBrightness), 0, 100);
                    _supportedWmiLevels = ExtractLevels(item);
                    return val;
                }
                finally
                {
                    TryReleaseCom(item);
                }
            }

            return -1;
        }
        catch
        {
            return -1;
        }
        finally
        {
            TryReleaseCom(items);
            TryReleaseCom(service);
        }
    }

    private bool SetWmiBrightnessCached(int levelPercent)
    {
        int timeout = 0;
        int level = SnapToSupportedLevel(Math.Clamp(levelPercent, 0, 100), _supportedWmiLevels);

        if (_cachedWmiMethods.Count == 0 && !RefreshCachedWmiMethods())
            return false;

        bool updated = false;
        foreach (dynamic item in _cachedWmiMethods)
        {
            if (TryInvokeWmiSetBrightness(item, timeout, level))
            {
                updated = true;
            }
        }

        if (updated) return true;

        // Cached COM object may be stale (e.g. display sleep/wake) — refresh once and retry
        ReleaseCachedWmi();
        if (!RefreshCachedWmiMethods())
            return false;

        foreach (dynamic item in _cachedWmiMethods)
        {
            if (TryInvokeWmiSetBrightness(item, timeout, level))
            {
                updated = true;
            }
        }
        return updated;
    }

    private bool RefreshCachedWmiMethods()
    {
        ReleaseCachedWmi();
        dynamic? service = ConnectWmi();
        if (service is null) return false;

        dynamic? items = null;
        try
        {
            _cachedWmiService = service;
            items = service.ExecQuery("SELECT * FROM WmiMonitorBrightnessMethods");
            foreach (dynamic item in items)
            {
                bool isActive = true;
                try { isActive = Convert.ToBoolean(item.Active); } catch { }
                if (!isActive)
                {
                    TryReleaseCom(item);
                    continue;
                }
                _cachedWmiMethods.Add(item);
            }
            return _cachedWmiMethods.Count > 0;
        }
        catch
        {
            ReleaseCachedWmi();
            return false;
        }
        finally
        {
            TryReleaseCom(items);
        }
    }

    private void ReleaseCachedWmi()
    {
        foreach (var item in _cachedWmiMethods)
        {
            TryReleaseCom(item);
        }
        _cachedWmiMethods.Clear();
        TryReleaseCom(_cachedWmiService);
        _cachedWmiService = null;
    }

    private static bool TryInvokeWmiSetBrightness(dynamic item, int timeout, int level)
    {
        // 1. Standard SWbemObject direct method dispatch (Timeout=uint32/int, Brightness=uint8)
        try
        {
            item.WmiSetBrightness(timeout, (byte)level);
            return true;
        }
        catch { }

        // 2. Explicit SWbemObject.ExecMethod_ with InParameters (handles strict WMI providers)
        dynamic? methods = null;
        dynamic? method = null;
        dynamic? inParamsTemplate = null;
        dynamic? inParams = null;
        dynamic? outParams = null;
        try
        {
            methods = item.Methods_;
            method = methods.Item("WmiSetBrightness");
            inParamsTemplate = method.InParameters;
            inParams = inParamsTemplate.SpawnInstance_();
            inParams.Timeout = timeout;
            inParams.Brightness = (byte)level;
            outParams = item.ExecMethod_("WmiSetBrightness", inParams);
            return true;
        }
        catch { }
        finally
        {
            TryReleaseCom(outParams);
            TryReleaseCom(inParams);
            TryReleaseCom(inParamsTemplate);
            TryReleaseCom(method);
            TryReleaseCom(methods);
        }

        // 3. Fallback with int brightness
        try
        {
            item.WmiSetBrightness(timeout, level);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int[]? ExtractLevels(dynamic item)
    {
        try
        {
            if (item.Level is Array arr && arr.Length > 0)
            {
                var list = new int[arr.Length];
                for (int i = 0; i < arr.Length; i++)
                {
                    list[i] = Math.Clamp(Convert.ToInt32(arr.GetValue(i)), 0, 100);
                }
                Array.Sort(list);
                return list;
            }
        }
        catch { }
        return null;
    }

    internal static int SnapToSupportedLevel(int targetPercent, int[]? supportedLevels)
    {
        int clamped = Math.Clamp(targetPercent, 0, 100);
        if (supportedLevels is null || supportedLevels.Length == 0)
            return clamped;

        int best = supportedLevels[0];
        int bestDiff = Math.Abs(clamped - best);
        for (int i = 1; i < supportedLevels.Length; i++)
        {
            int diff = Math.Abs(clamped - supportedLevels[i]);
            if (diff < bestDiff)
            {
                bestDiff = diff;
                best = supportedLevels[i];
            }
        }
        return best;
    }

    // --- Kernel LCD Driver Fallback (\\.\LCD IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS) ---

    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS = 0x00230498;
    private const uint IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS = 0x0023049C;

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAY_BRIGHTNESS
    {
        public byte ucDisplayPolicy; // 1 = AC, 2 = DC, 3 = Both
        public byte ucACBrightness;
        public byte ucDCBrightness;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern nint CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        nint hDevice,
        uint dwIoControlCode,
        ref DISPLAY_BRIGHTNESS lpInBuffer,
        int nInBufferSize,
        nint lpOutBuffer,
        int nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        nint hDevice,
        uint dwIoControlCode,
        nint lpInBuffer,
        int nInBufferSize,
        out DISPLAY_BRIGHTNESS lpOutBuffer,
        int nOutBufferSize,
        out uint lpBytesReturned,
        nint lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(nint hObject);

    private static int ReadLcdIoctlBrightness()
    {
        nint hLcd = CreateFile(@"\\.\LCD", GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING, 0, 0);
        if (hLcd == -1 || hLcd == 0) return -1;
        try
        {
            if (DeviceIoControl(hLcd, IOCTL_VIDEO_QUERY_DISPLAY_BRIGHTNESS, 0, 0,
                out DISPLAY_BRIGHTNESS db, Marshal.SizeOf<DISPLAY_BRIGHTNESS>(), out _, 0))
            {
                byte val = db.ucDisplayPolicy == 2 ? db.ucDCBrightness : db.ucACBrightness;
                return Math.Clamp((int)val, 0, 100);
            }
            return -1;
        }
        finally
        {
            CloseHandle(hLcd);
        }
    }

    private static bool SetLcdIoctlBrightness(int levelPercent)
    {
        nint hLcd = CreateFile(@"\\.\LCD", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, 0, OPEN_EXISTING, 0, 0);
        if (hLcd == -1 || hLcd == 0) return false;
        try
        {
            byte lvl = (byte)Math.Clamp(levelPercent, 0, 100);
            var db = new DISPLAY_BRIGHTNESS
            {
                ucDisplayPolicy = 3,
                ucACBrightness = lvl,
                ucDCBrightness = lvl
            };
            return DeviceIoControl(hLcd, IOCTL_VIDEO_SET_DISPLAY_BRIGHTNESS, ref db, Marshal.SizeOf<DISPLAY_BRIGHTNESS>(),
                0, 0, out _, 0);
        }
        finally
        {
            CloseHandle(hLcd);
        }
    }

    // --- DDC/CI Fallback for External Desktop Monitors ---

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public nint hPhysicalMonitor;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(nint hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(nint hMonitor, uint dwPhysicalMonitorArraySize, [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetMonitorBrightness(nint hMonitor, out uint pdwMinimumBrightness, out uint pdwCurrentBrightness, out uint pdwMaximumBrightness);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetMonitorBrightness(nint hMonitor, uint dwNewBrightness);

    private static int ReadDdcBrightness()
    {
        nint fg = Win32Interop.GetForegroundWindow();
        nint hMon = Win32Interop.MonitorFromWindow(fg, Win32Interop.MONITOR_DEFAULTTONEAREST);
        if (hMon == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || count == 0)
            return -1;

        var arr = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr))
            return -1;

        try
        {
            foreach (var pm in arr)
            {
                if (GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out uint cur, out uint max) && max > min)
                {
                    return (int)Math.Round(((double)(cur - min) / (max - min)) * 100.0);
                }
            }
            return -1;
        }
        finally
        {
            DestroyPhysicalMonitors(count, arr);
        }
    }

    private static bool SetDdcBrightness(int levelPercent)
    {
        nint fg = Win32Interop.GetForegroundWindow();
        nint hMon = Win32Interop.MonitorFromWindow(fg, Win32Interop.MONITOR_DEFAULTTONEAREST);
        if (hMon == 0 || !GetNumberOfPhysicalMonitorsFromHMONITOR(hMon, out uint count) || count == 0)
            return false;

        var arr = new PHYSICAL_MONITOR[count];
        if (!GetPhysicalMonitorsFromHMONITOR(hMon, count, arr))
            return false;

        try
        {
            bool any = false;
            double frac = Math.Clamp(levelPercent, 0, 100) / 100.0;
            foreach (var pm in arr)
            {
                if (GetMonitorBrightness(pm.hPhysicalMonitor, out uint min, out _, out uint max) && max > min)
                {
                    uint target = (uint)Math.Round(min + frac * (max - min));
                    if (SetMonitorBrightness(pm.hPhysicalMonitor, target))
                        any = true;
                }
            }
            return any;
        }
        finally
        {
            DestroyPhysicalMonitors(count, arr);
        }
    }

    private static dynamic? ConnectWmi()
    {
        try
        {
            var locatorType = Type.GetTypeFromProgID("WbemScripting.SWbemLocator");
            if (locatorType is null) return null;
            dynamic? locator = Activator.CreateInstance(locatorType);
            if (locator is null) return null;
            try
            {
                return locator.ConnectServer(".", @"root\wmi");
            }
            finally
            {
                TryReleaseCom(locator);
            }
        }
        catch
        {
            return null;
        }
    }

    private static void TryReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
        {
            try { Marshal.ReleaseComObject(obj); } catch { }
        }
    }

    public void Dispose()
    {
        ReleaseCachedWmi();
    }
}
