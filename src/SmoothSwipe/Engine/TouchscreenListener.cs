using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using SmoothSwipe.Models;
using SmoothSwipe.Native;

namespace SmoothSwipe.Engine;

/// <summary>
/// Listens to Windows Touchscreen raw HID input via WM_INPUT (RIDEV_INPUTSINK, Usage 0x04)
/// and emits normalized TouchFrame snapshots for touchscreen gesture detection.
/// </summary>
public sealed class TouchscreenListener : IDisposable
{
    private sealed class DeviceInfo : IDisposable
    {
        public nint PreparsedData;
        public List<ushort> ContactLinkCollections = [];
        public int MinX, MaxX = 1;
        public int MinY, MaxY = 1;
        public int PhysMinX, PhysMaxX;
        public int PhysMinY, PhysMaxY;
        public double AspectRatio = 16.0 / 9.0;

        public void Dispose()
        {
            if (PreparsedData != 0)
            {
                Marshal.FreeHGlobal(PreparsedData);
                PreparsedData = 0;
            }
        }
    }

    private readonly Dictionary<nint, DeviceInfo> _devices = new();
    private readonly List<TouchContact> _pendingContacts = new(8);
    private readonly List<TouchContact> _activeContacts = new(8);
    private readonly ushort[] _usageBuf = new ushort[16];
    private nint _rawInputBuffer;
    private int _rawInputBufferSize;
    private byte[] _reportBuffer = new byte[64];
    private int _expectedContactsRemaining;
    private long _lastReportTimestampTicks;
    private readonly DateTime _clockAnchorUtc = DateTime.UtcNow;
    private readonly long _stopwatchAnchorTicks = Stopwatch.GetTimestamp();
    private DateTime _lastEmittedUtc = DateTime.MinValue;
    private HwndSource? _hwndSource;
    private bool _isRegistered;

    public bool IsTouchscreenDetected { get; private set; }
    public bool IsEnabled { get; set; } = true;

    public event Action<TouchFrame>? FrameReceived;

    public void Start()
    {
        IsTouchscreenDetected = HidTouchpadInterop.HasTouchscreen();

        var parameters = new HwndSourceParameters("SmoothSwipeTouchscreenSink")
        {
            Width = 0,
            Height = 0,
            WindowStyle = 0
        };
        _hwndSource = new HwndSource(parameters);
        _hwndSource.AddHook(WndProc);

        var rid = new[]
        {
            new HidTouchpadInterop.RAWINPUTDEVICE
            {
                usUsagePage = HidTouchpadInterop.HID_USAGE_PAGE_DIGITIZER,
                usUsage = HidTouchpadInterop.HID_USAGE_DIGITIZER_TOUCH_SCREEN,
                dwFlags = HidTouchpadInterop.RIDEV_INPUTSINK,
                hwndTarget = _hwndSource.Handle
            }
        };

        _isRegistered = HidTouchpadInterop.RegisterRawInputDevices(
            rid,
            1,
            (uint)Marshal.SizeOf<HidTouchpadInterop.RAWINPUTDEVICE>());
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        const int WM_DEVICECHANGE = 0x0219;
        if (msg == Win32Interop.WM_INPUT && IsEnabled)
        {
            ProcessRawInput(lParam);
        }
        else if (msg == WM_DEVICECHANGE)
        {
            RefreshDevices();
        }
        return 0;
    }

    private void RefreshDevices()
    {
        IsTouchscreenDetected = HidTouchpadInterop.HasTouchscreen();
        foreach (var dev in _devices.Values)
        {
            dev.Dispose();
        }
        _devices.Clear();
    }

    private void ProcessRawInput(nint hRawInput)
    {
        uint headerSize = (uint)Marshal.SizeOf<HidTouchpadInterop.RAWINPUTHEADER>();
        uint dwSize = 0;
        if (HidTouchpadInterop.GetRawInputData(hRawInput, HidTouchpadInterop.RID_INPUT, 0, ref dwSize, headerSize) != 0 || dwSize == 0)
            return;

        if (dwSize > _rawInputBufferSize)
        {
            if (_rawInputBuffer != 0)
            {
                Marshal.FreeHGlobal(_rawInputBuffer);
            }
            _rawInputBuffer = Marshal.AllocHGlobal((int)dwSize);
            _rawInputBufferSize = (int)dwSize;
        }

        try
        {
            if (HidTouchpadInterop.GetRawInputData(hRawInput, HidTouchpadInterop.RID_INPUT, _rawInputBuffer, ref dwSize, headerSize) != dwSize)
                return;

            var header = Marshal.PtrToStructure<HidTouchpadInterop.RAWINPUTHEADER>(_rawInputBuffer);
            if (header.dwType != HidTouchpadInterop.RIM_TYPEHID)
                return;

            IsTouchscreenDetected = true;

            var devInfo = GetOrCreateDeviceInfo(header.hDevice);
            if (devInfo is null || devInfo.ContactLinkCollections.Count == 0)
                return;

            int rawHidOffset = (int)headerSize;
            var rawHid = Marshal.PtrToStructure<HidTouchpadInterop.RAWHID>(_rawInputBuffer + rawHidOffset);
            if (rawHid.dwSizeHid == 0 || rawHid.dwCount == 0)
                return;

            int dataStart = rawHidOffset + Marshal.SizeOf<HidTouchpadInterop.RAWHID>();
            if (_reportBuffer.Length < rawHid.dwSizeHid)
            {
                _reportBuffer = new byte[rawHid.dwSizeHid];
            }

            for (uint r = 0; r < rawHid.dwCount; r++)
            {
                int offset = dataStart + (int)(r * rawHid.dwSizeHid);
                if (offset + rawHid.dwSizeHid > dwSize) break;
                Marshal.Copy(_rawInputBuffer + offset, _reportBuffer, 0, (int)rawHid.dwSizeHid);
                ParseHidReport(devInfo, _reportBuffer, (int)rawHid.dwSizeHid);
            }
        }
        catch
        {
            // Ignore malformed HID packets gracefully
        }
    }

    private void ParseHidReport(DeviceInfo dev, byte[] report, int reportLength)
    {
        uint reportLen = (uint)reportLength;
        long nowTicks = Stopwatch.GetTimestamp();
        if (_expectedContactsRemaining > 0 && _lastReportTimestampTicks > 0)
        {
            double gapMs = (nowTicks - _lastReportTimestampTicks) * 1000.0 / Stopwatch.Frequency;
            if (gapMs > 40.0)
            {
                _pendingContacts.Clear();
                _expectedContactsRemaining = 0;
            }
        }
        _lastReportTimestampTicks = nowTicks;

        bool hasContactCount = HidTouchpadInterop.HidP_GetUsageValue(
            HidTouchpadInterop.HIDP_REPORT_TYPE.HidP_Input,
            HidTouchpadInterop.HID_USAGE_PAGE_DIGITIZER,
            0,
            HidTouchpadInterop.HID_USAGE_DIGITIZER_CONTACT_COUNT,
            out uint contactCount,
            dev.PreparsedData,
            report,
            reportLen) == HidTouchpadInterop.HIDP_STATUS_SUCCESS;

        if (hasContactCount)
        {
            if (contactCount > 0)
            {
                _pendingContacts.Clear();
                _expectedContactsRemaining = (int)contactCount;
            }
            else if (_expectedContactsRemaining == 0)
            {
                // Explicit 0-contact report on lift
                EmitFrame(dev.AspectRatio);
                return;
            }
        }

        foreach (ushort link in dev.ContactLinkCollections)
        {
            if (HidTouchpadInterop.HidP_GetUsageValue(
                HidTouchpadInterop.HIDP_REPORT_TYPE.HidP_Input,
                HidTouchpadInterop.HID_USAGE_PAGE_DIGITIZER,
                link,
                HidTouchpadInterop.HID_USAGE_DIGITIZER_CONTACT_ID,
                out uint contactId,
                dev.PreparsedData,
                report,
                reportLen) != HidTouchpadInterop.HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            if (HidTouchpadInterop.HidP_GetUsageValue(
                HidTouchpadInterop.HIDP_REPORT_TYPE.HidP_Input,
                HidTouchpadInterop.HID_USAGE_PAGE_GENERIC,
                link,
                HidTouchpadInterop.HID_USAGE_GENERIC_X,
                out uint rawX,
                dev.PreparsedData,
                report,
                reportLen) != HidTouchpadInterop.HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            if (HidTouchpadInterop.HidP_GetUsageValue(
                HidTouchpadInterop.HIDP_REPORT_TYPE.HidP_Input,
                HidTouchpadInterop.HID_USAGE_PAGE_GENERIC,
                link,
                HidTouchpadInterop.HID_USAGE_GENERIC_Y,
                out uint rawY,
                dev.PreparsedData,
                report,
                reportLen) != HidTouchpadInterop.HIDP_STATUS_SUCCESS)
            {
                continue;
            }

            bool tipSwitch = false;
            uint usageLen = (uint)_usageBuf.Length;
            if (HidTouchpadInterop.HidP_GetUsages(
                HidTouchpadInterop.HIDP_REPORT_TYPE.HidP_Input,
                HidTouchpadInterop.HID_USAGE_PAGE_DIGITIZER,
                link,
                _usageBuf,
                ref usageLen,
                dev.PreparsedData,
                report,
                reportLen) == HidTouchpadInterop.HIDP_STATUS_SUCCESS)
            {
                for (int i = 0; i < usageLen; i++)
                {
                    if (_usageBuf[i] == HidTouchpadInterop.HID_USAGE_DIGITIZER_TIP_SWITCH)
                    {
                        tipSwitch = true;
                        break;
                    }
                }
            }

            double normX = Math.Clamp((double)((int)rawX - dev.MinX) / Math.Max(1, dev.MaxX - dev.MinX), 0.0, 1.0);
            double normY = Math.Clamp((double)((int)rawY - dev.MinY) / Math.Max(1, dev.MaxY - dev.MinY), 0.0, 1.0);

            if (_expectedContactsRemaining > 0)
            {
                _pendingContacts.Add(new TouchContact(contactId, normX, normY, tipSwitch));
                _expectedContactsRemaining--;
                if (_expectedContactsRemaining == 0)
                {
                    EmitFrame(dev.AspectRatio);
                    break;
                }
            }
            else if (!hasContactCount)
            {
                // Fallback for single-contact-per-report touchscreens without ContactCount
                _pendingContacts.Add(new TouchContact(contactId, normX, normY, tipSwitch));
                EmitFrame(dev.AspectRatio);
                break;
            }
        }
    }

    private void EmitFrame(double aspectRatio)
    {
        _activeContacts.Clear();
        for (int i = 0; i < _pendingContacts.Count; i++)
        {
            if (_pendingContacts[i].TipSwitch)
                _activeContacts.Add(_pendingContacts[i]);
        }
        _pendingContacts.Clear();

        long elapsedTicks = Stopwatch.GetTimestamp() - _stopwatchAnchorTicks;
        double elapsedSeconds = (double)elapsedTicks / Stopwatch.Frequency;
        DateTime monotonicUtc = _clockAnchorUtc.AddSeconds(elapsedSeconds);
        if (monotonicUtc <= _lastEmittedUtc)
        {
            monotonicUtc = _lastEmittedUtc.AddTicks(TimeSpan.TicksPerMillisecond / 2);
        }
        _lastEmittedUtc = monotonicUtc;

        FrameReceived?.Invoke(new TouchFrame(monotonicUtc, _activeContacts.ToArray(), aspectRatio));
    }

    private DeviceInfo? GetOrCreateDeviceInfo(nint hDevice)
    {
        if (_devices.TryGetValue(hDevice, out var cached))
            return cached;

        uint preparsedSize = 0;
        if (HidTouchpadInterop.GetRawInputDeviceInfo(hDevice, HidTouchpadInterop.RIDI_PREPARSEDDATA, 0, ref preparsedSize) != 0 || preparsedSize == 0)
            return null;

        nint preparsed = Marshal.AllocHGlobal((int)preparsedSize);
        if (HidTouchpadInterop.GetRawInputDeviceInfo(hDevice, HidTouchpadInterop.RIDI_PREPARSEDDATA, preparsed, ref preparsedSize) == uint.MaxValue)
        {
            Marshal.FreeHGlobal(preparsed);
            return null;
        }

        if (HidTouchpadInterop.HidP_GetCaps(preparsed, out var caps) != HidTouchpadInterop.HIDP_STATUS_SUCCESS)
        {
            Marshal.FreeHGlobal(preparsed);
            return null;
        }

        ushort valCapCount = caps.NumberInputValueCaps;
        var valCaps = new HidTouchpadInterop.HIDP_VALUE_CAPS[valCapCount];
        if (HidTouchpadInterop.HidP_GetValueCaps(HidTouchpadInterop.HIDP_REPORT_TYPE.HidP_Input, valCaps, ref valCapCount, preparsed) != HidTouchpadInterop.HIDP_STATUS_SUCCESS)
        {
            Marshal.FreeHGlobal(preparsed);
            return null;
        }

        var info = new DeviceInfo { PreparsedData = preparsed };
        var links = new SortedSet<ushort>();
        foreach (var vc in valCaps)
        {
            if (vc.LinkCollection == 0) continue;

            if (vc.UsagePage == HidTouchpadInterop.HID_USAGE_PAGE_DIGITIZER &&
                vc.UsageMin == HidTouchpadInterop.HID_USAGE_DIGITIZER_CONTACT_ID)
            {
                links.Add(vc.LinkCollection);
            }
            else if (vc.UsagePage == HidTouchpadInterop.HID_USAGE_PAGE_GENERIC &&
                     vc.UsageMin == HidTouchpadInterop.HID_USAGE_GENERIC_X)
            {
                info.MinX = vc.LogicalMin;
                info.MaxX = vc.LogicalMax > vc.LogicalMin ? vc.LogicalMax : 1000;
                info.PhysMinX = vc.PhysicalMin;
                info.PhysMaxX = vc.PhysicalMax;
            }
            else if (vc.UsagePage == HidTouchpadInterop.HID_USAGE_PAGE_GENERIC &&
                     vc.UsageMin == HidTouchpadInterop.HID_USAGE_GENERIC_Y)
            {
                info.MinY = vc.LogicalMin;
                info.MaxY = vc.LogicalMax > vc.LogicalMin ? vc.LogicalMax : 1000;
                info.PhysMinY = vc.PhysicalMin;
                info.PhysMaxY = vc.PhysicalMax;
            }
        }

        double physW = info.PhysMaxX - info.PhysMinX;
        double physH = info.PhysMaxY - info.PhysMinY;
        if (physW > 0 && physH > 0)
        {
            info.AspectRatio = Math.Clamp(physW / physH, 1.0, 2.5);
        }
        else
        {
            double logW = info.MaxX - info.MinX;
            double logH = info.MaxY - info.MinY;
            info.AspectRatio = logH > 0 ? Math.Clamp(logW / logH, 1.0, 2.5) : 16.0 / 9.0;
        }

        info.ContactLinkCollections = [.. links];
        _devices[hDevice] = info;
        return info;
    }

    public void Dispose()
    {
        if (_isRegistered && _hwndSource is not null)
        {
            var rid = new[]
            {
                new HidTouchpadInterop.RAWINPUTDEVICE
                {
                    usUsagePage = HidTouchpadInterop.HID_USAGE_PAGE_DIGITIZER,
                    usUsage = HidTouchpadInterop.HID_USAGE_DIGITIZER_TOUCH_SCREEN,
                    dwFlags = HidTouchpadInterop.RIDEV_REMOVE,
                    hwndTarget = 0
                }
            };
            HidTouchpadInterop.RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<HidTouchpadInterop.RAWINPUTDEVICE>());
            _isRegistered = false;
        }

        foreach (var d in _devices.Values) d.Dispose();
        _devices.Clear();

        if (_rawInputBuffer != 0)
        {
            Marshal.FreeHGlobal(_rawInputBuffer);
            _rawInputBuffer = 0;
            _rawInputBufferSize = 0;
        }

        _hwndSource?.Dispose();
        _hwndSource = null;
    }
}
