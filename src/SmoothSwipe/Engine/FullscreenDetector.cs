using System.Runtime.InteropServices;
using SmoothSwipe.Native;

namespace SmoothSwipe.Engine;

/// <summary>
/// Detects exclusive Direct3D and borderless fullscreen applications/games
/// so SmoothSwipe can automatically pause gestures during gameplay.
/// </summary>
public static class FullscreenDetector
{
    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman",
        "WorkerW",
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "Windows.UI.Core.CoreWindow"
    };

    public static bool IsFullscreenAppActive()
    {
        // 1. Check Windows Shell notification state (catches exclusive DirectX / Vulkan fullscreen games)
        if (Win32Interop.SHQueryUserNotificationState(out var state) == 0)
        {
            if (state == Win32Interop.QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN)
                return true;
        }

        // 2. Check borderless fullscreen foreground window
        nint fg = Win32Interop.GetForegroundWindow();
        if (fg == 0 || fg == Win32Interop.GetShellWindow())
            return false;

        string cls = Win32Interop.GetWindowClassName(fg);
        if (IgnoredClasses.Contains(cls))
            return false;

        if (!Win32Interop.GetWindowRect(fg, out var rect))
            return false;

        nint monitor = Win32Interop.MonitorFromWindow(fg, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (!Win32Interop.GetMonitorInfo(monitor, ref mi))
            return false;

        bool coversMonitor =
            rect.Left <= mi.rcMonitor.Left &&
            rect.Top <= mi.rcMonitor.Top &&
            rect.Right >= mi.rcMonitor.Right &&
            rect.Bottom >= mi.rcMonitor.Bottom;

        // Exclude maximized normal desktop windows (they have a caption/border or stay inside work area)
        // Borderless fullscreen covers the entire monitor including taskbar area
        if (!coversMonitor) return false;

        // Ignore browsers/editors/explorer if user just pressed F11? Usually games are borderless fullscreen;
        // check style has no WS_CAPTION (0x00C00000) to avoid false positives on regular windows.
        long style = Win32Interop.GetWindowLongPtr(fg, Win32Interop.GWL_STYLE);
        bool hasCaption = (style & 0x00C00000) == 0x00C00000;
        return !hasCaption;
    }
}
