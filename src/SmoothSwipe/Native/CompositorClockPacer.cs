using System.Diagnostics;
using System.Runtime.InteropServices;

namespace SmoothSwipe.Native;

/// <summary>
/// Bounded, zero-stall 120Hz/240Hz hardware compositor frame pacer.
///
/// Replaces legacy unbounded <c>DwmFlush()</c> (which blocks for 100ms–1000ms+ on Windows 11
/// Dynamic Refresh Rate / Panel Self-Refresh / throttled DWM MIL channels) with:
/// 1. <c>DCompositionBoostCompositorClock</c> to immediately ramp Windows 11 DRR / PSR panels
///    out of 24Hz/60Hz idle to full 120Hz/240Hz refresh rate while a transition is active.
/// 2. <c>DCompositionWaitForCompositorClock</c> with an optional preemption wake handle (~13 µs
///    reversal wakeup) and a strict hard timeout ceiling (default 20ms) so DWM throttling can
///    never freeze the animation thread or delay deferred native window actions.
/// 3. Automatic fallback to a kernel <c>CREATE_WAITABLE_TIMER_HIGH_RESOLUTION</c> (~0.5ms resolution)
///    timer on Windows 10 or headless/RDP sessions where the compositor clock is unavailable.
/// </summary>
internal sealed unsafe class CompositorClockPacer : IDisposable
{
    public const uint DefaultMaxWaitMs = 20;

    private static readonly delegate* unmanaged[Stdcall]<int, int> BoostClockPtr;
    private static readonly delegate* unmanaged[Stdcall]<uint, nint*, uint, uint> WaitClockPtr;

    static CompositorClockPacer()
    {
        if (NativeLibrary.TryLoad("dcomp.dll", out nint dcompLib))
        {
            if (NativeLibrary.TryGetExport(dcompLib, "DCompositionBoostCompositorClock", out nint pBoost))
            {
                BoostClockPtr = (delegate* unmanaged[Stdcall]<int, int>)pBoost;
            }

            if (NativeLibrary.TryGetExport(dcompLib, "DCompositionWaitForCompositorClock", out nint pWait))
            {
                WaitClockPtr = (delegate* unmanaged[Stdcall]<uint, nint*, uint, uint>)pWait;
            }
        }
    }

    public static bool IsHardwareCompositorClockSupported => WaitClockPtr != null;
    public static bool IsCompositorClockBoostSupported => BoostClockPtr != null;

    private readonly bool _forceFallbackTimer;
    private nint _waitableTimer;
    private bool _isBoosted;
    private bool _disposed;
    private int _fastSpinStreak;
    private long _lastFrameReturnTicks;
    private long _lastRefreshQueryTicks;
    private long _targetFrame100ns = 83_333; // 120 Hz default (8.333ms in 100ns units)

    public bool IsBoosted => _isBoosted;

    public CompositorClockPacer(bool forceFallbackTimer = false)
    {
        _forceFallbackTimer = forceFallbackTimer;
        _lastFrameReturnTicks = Stopwatch.GetTimestamp();
    }

    public void ResetFrameAnchor()
    {
        _fastSpinStreak = 0;
        _lastFrameReturnTicks = Stopwatch.GetTimestamp();
    }

    public void SetBoost(bool enable)
    {
        if (_disposed)
            enable = false;

        if (enable == _isBoosted)
            return;

        if (BoostClockPtr != null)
        {
            _ = BoostClockPtr(enable ? 1 : 0);
        }

        _isBoosted = enable;
        _lastRefreshQueryTicks = 0;
    }

    /// <summary>
    /// Waits for the next hardware compositor vblank (or high-resolution timer frame), waking
    /// immediately if <paramref name="wakeHandle"/> is signaled and bounded strictly by
    /// <paramref name="maxTimeoutMs"/> so the caller thread can never stall.
    /// Returns <c>true</c> if woken early by <paramref name="wakeHandle"/>.
    /// </summary>
    public bool WaitNextFrame(
        nint wakeHandle = 0,
        Func<bool>? shouldAbortOnWake = null,
        uint maxTimeoutMs = DefaultMaxWaitMs)
    {
        long enterTicks = Stopwatch.GetTimestamp();

        if (!_forceFallbackTimer && WaitClockPtr != null)
        {
            uint res;
            uint count;
            if (wakeHandle != 0)
            {
                nint h = wakeHandle;
                count = 1;
                res = WaitClockPtr(1, &h, maxTimeoutMs);
            }
            else
            {
                count = 0;
                res = WaitClockPtr(0, null, maxTimeoutMs);
            }

            if (count == 1 && res == Win32Interop.WAIT_OBJECT_0)
            {
                if (shouldAbortOnWake is null || shouldAbortOnWake())
                {
                    _lastFrameReturnTicks = Stopwatch.GetTimestamp();
                    return true;
                }

                // Spurious wake signal with no pending cancellation: wait remaining vblank budget without handle
                double spentMs = (Stopwatch.GetTimestamp() - enterTicks) * 1000.0 / Stopwatch.Frequency;
                uint remMs = spentMs >= maxTimeoutMs ? 1u : Math.Max(1u, maxTimeoutMs - (uint)spentMs);
                res = WaitClockPtr(0, null, remMs);
                count = 0;
            }

            if (res == Win32Interop.WAIT_OBJECT_0 + count)
            {
                long nowTicks = Stopwatch.GetTimestamp();
                double waitedMs = (nowTicks - enterTicks) * 1000.0 / Stopwatch.Frequency;
                if (waitedMs >= 0.30)
                {
                    _fastSpinStreak = 0;
                    _lastFrameReturnTicks = nowTicks;
                    return false;
                }

                _fastSpinStreak++;
                if (_fastSpinStreak < 4)
                {
                    _lastFrameReturnTicks = nowTicks;
                    return false;
                }
                // >= 4 consecutive <0.30ms returns (e.g. headless/RDP permanently signaled clock): pace via high-res timer
            }
            else if (res == Win32Interop.WAIT_TIMEOUT)
            {
                _fastSpinStreak = 0;
                _lastFrameReturnTicks = Stopwatch.GetTimestamp();
                return false;
            }
        }

        return WaitFallbackHighResTimer(enterTicks, wakeHandle, maxTimeoutMs);
    }

    private bool WaitFallbackHighResTimer(long enterTicks, nint wakeHandle, uint maxTimeoutMs)
    {
        EnsureWaitableTimer();
        RefreshTargetFrameIntervalIfNeeded(enterTicks);

        long sinceLastFrameTicks = Math.Max(0, enterTicks - _lastFrameReturnTicks);
        long spent100ns = (long)(sinceLastFrameTicks * 10_000_000.0 / Stopwatch.Frequency);
        long remaining100ns = Math.Clamp(_targetFrame100ns - spent100ns, 10_000, 166_667); // 1.0ms .. 16.67ms

        if (_waitableTimer != 0)
        {
            long dueTime = -remaining100ns;
            if (Win32Interop.SetWaitableTimer(_waitableTimer, ref dueTime, 0, 0, 0, false))
            {
                uint waitRes;
                if (wakeHandle != 0)
                {
                    nint* handles = stackalloc nint[2];
                    handles[0] = wakeHandle;
                    handles[1] = _waitableTimer;
                    waitRes = Win32Interop.WaitForMultipleObjects(2, handles, false, maxTimeoutMs);
                    _lastFrameReturnTicks = Stopwatch.GetTimestamp();
                    return waitRes == Win32Interop.WAIT_OBJECT_0;
                }

                _ = Win32Interop.WaitForSingleObject(_waitableTimer, maxTimeoutMs);
                _lastFrameReturnTicks = Stopwatch.GetTimestamp();
                return false;
            }
        }

        int sleepMs = Math.Clamp((int)(remaining100ns / 10_000), 1, (int)Math.Min(maxTimeoutMs, 16u));
        if (wakeHandle != 0)
        {
            uint r = Win32Interop.WaitForSingleObject(wakeHandle, (uint)sleepMs);
            _lastFrameReturnTicks = Stopwatch.GetTimestamp();
            return r == Win32Interop.WAIT_OBJECT_0;
        }

        Thread.Sleep(sleepMs);
        _lastFrameReturnTicks = Stopwatch.GetTimestamp();
        return false;
    }

    private void EnsureWaitableTimer()
    {
        if (_waitableTimer != 0 || _disposed)
            return;

        _waitableTimer = Win32Interop.CreateWaitableTimerEx(
            0,
            null,
            Win32Interop.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
            Win32Interop.TIMER_ALL_ACCESS);

        if (_waitableTimer == 0)
        {
            _waitableTimer = Win32Interop.CreateWaitableTimer(0, false, null);
        }
    }

    private void RefreshTargetFrameIntervalIfNeeded(long nowTicks)
    {
        if (_lastRefreshQueryTicks != 0 &&
            (nowTicks - _lastRefreshQueryTicks) < Stopwatch.Frequency * 2)
        {
            return;
        }

        _lastRefreshQueryTicks = nowTicks;
        int hz = 120;
        nint hdc = Win32Interop.GetDC(0);
        if (hdc != 0)
        {
            try
            {
                int queried = Win32Interop.GetDeviceCaps(hdc, Win32Interop.VREFRESH);
                if (queried > 1)
                {
                    // On Windows 11 DRR panels, GetDeviceCaps reports 60Hz before boost finishes ramping to 120Hz
                    hz = (_isBoosted && IsCompositorClockBoostSupported && queried == 60)
                        ? 120
                        : Math.Clamp(queried, 60, 360);
                }
            }
            finally
            {
                _ = Win32Interop.ReleaseDC(0, hdc);
            }
        }

        _targetFrame100ns = Math.Clamp(10_000_000L / hz, 27_777L, 166_667L);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        SetBoost(false);
        _disposed = true;

        if (_waitableTimer != 0)
        {
            _ = Win32Interop.CloseHandle(_waitableTimer);
            _waitableTimer = 0;
        }
    }
}
