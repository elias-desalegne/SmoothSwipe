using System.Runtime.InteropServices;
using SmoothSwipe.Native;

namespace SmoothSwipe.Actions;

public readonly record struct ScreenRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
    public int CenterX => Left + Width / 2;
    public int CenterY => Top + Height / 2;

    public bool Contains(int x, int y) => x >= Left && x < Right && y >= Top && y < Bottom;
}

/// <summary>
/// Thin platform abstraction over Win32 window queries and commands so
/// window selection, minimize/restore state, snapping, monitor throw, shelf, and spotlight are fully unit-testable.
/// </summary>
public interface IWindowPlatform
{
    IReadOnlyList<nint> EnumerateTopLevelWindows();
    nint GetForegroundWindow();
    bool IsWindow(nint hwnd);
    bool IsWindowVisible(nint hwnd);
    bool IsWindowCloaked(nint hwnd);
    bool IsIconic(nint hwnd);
    bool IsZoomed(nint hwnd);
    long GetWindowStyle(nint hwnd);
    long GetWindowExStyle(nint hwnd);
    bool SetWindowExStyle(nint hwnd, long newExStyle);
    bool TryGetLayeredAlpha(nint hwnd, out byte alpha);
    bool SetLayeredAlpha(nint hwnd, byte alpha);
    nint GetOwnerWindow(nint hwnd);
    nint GetRootOwnerWindow(nint hwnd);
    string GetWindowClassName(nint hwnd);
    string GetWindowTitle(nint hwnd);
    string GetForegroundProcessName();
    bool PostSysCommand(nint hwnd, nint command);
    bool PostClose(nint hwnd);
    bool SetTopMost(nint hwnd, bool topMost);
    bool ShowWindow(nint hwnd, int nCmdShow);
    bool GetWindowRect(nint hwnd, out ScreenRect rect);
    bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags);
    bool TryGetMonitorWorkArea(nint hwnd, out ScreenRect workArea);
    IReadOnlyList<ScreenRect> GetAllMonitorWorkAreas();
    void AllowSetForegroundWindow();
    bool ForceForegroundWindow(nint hwnd);
    void SendNavigationKey(bool forward, bool useBrowserKey);
    void SendTabSwitch(bool previous);
    void SendTabSwitch(bool previous, bool usePageKeys) => SendTabSwitch(previous);
    DateTime UtcNow { get; }
}

internal sealed class Win32WindowPlatform : IWindowPlatform
{
    public IReadOnlyList<nint> EnumerateTopLevelWindows()
    {
        var list = new List<nint>(64);
        Win32Interop.EnumWindows((hwnd, _) =>
        {
            list.Add(hwnd);
            return true;
        }, 0);
        return list;
    }

    public nint GetForegroundWindow() => Win32Interop.GetForegroundWindow();
    public bool IsWindow(nint hwnd) => Win32Interop.IsWindow(hwnd);
    public bool IsWindowVisible(nint hwnd) => Win32Interop.IsWindowVisible(hwnd);
    public bool IsWindowCloaked(nint hwnd) => Win32Interop.IsWindowCloaked(hwnd);
    public bool IsIconic(nint hwnd) => Win32Interop.IsIconic(hwnd);
    public bool IsZoomed(nint hwnd) => Win32Interop.IsZoomed(hwnd);
    public long GetWindowStyle(nint hwnd) => Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_STYLE);
    public long GetWindowExStyle(nint hwnd) => Win32Interop.GetWindowLongPtr(hwnd, Win32Interop.GWL_EXSTYLE);
    public bool SetWindowExStyle(nint hwnd, long newExStyle) => Win32Interop.TrySetWindowExStyle(hwnd, newExStyle);
    public bool TryGetLayeredAlpha(nint hwnd, out byte alpha)
    {
        if (Win32Interop.GetLayeredWindowAttributes(hwnd, out _, out byte a, out uint flags) &&
            (flags & Win32Interop.LWA_ALPHA) != 0)
        {
            alpha = a;
            return true;
        }
        alpha = 255;
        return false;
    }
    public bool SetLayeredAlpha(nint hwnd, byte alpha) =>
        Win32Interop.SetLayeredWindowAttributes(hwnd, 0, alpha, Win32Interop.LWA_ALPHA);
    public nint GetOwnerWindow(nint hwnd) => Win32Interop.GetWindow(hwnd, Win32Interop.GW_OWNER);
    public nint GetRootOwnerWindow(nint hwnd) => Win32Interop.GetAncestor(hwnd, Win32Interop.GA_ROOTOWNER);
    public string GetWindowClassName(nint hwnd) => Win32Interop.GetWindowClassName(hwnd);
    public string GetWindowTitle(nint hwnd) => Win32Interop.GetWindowTitle(hwnd);
    public string GetForegroundProcessName() => Win32Interop.GetForegroundProcessName();
    public bool PostSysCommand(nint hwnd, nint command) => Win32Interop.PostMessage(hwnd, Win32Interop.WM_SYSCOMMAND, command, 0);
    public bool PostClose(nint hwnd) => Win32Interop.PostMessage(hwnd, Win32Interop.WM_CLOSE, 0, 0);
    public bool SetTopMost(nint hwnd, bool topMost) => Win32Interop.SetWindowPos(
        hwnd,
        topMost ? Win32Interop.HWND_TOPMOST : Win32Interop.HWND_NOTOPMOST,
        0, 0, 0, 0,
        Win32Interop.SWP_NOMOVE | Win32Interop.SWP_NOSIZE | Win32Interop.SWP_NOACTIVATE);
    public bool ShowWindow(nint hwnd, int nCmdShow) => Win32Interop.ShowWindow(hwnd, nCmdShow);
    public bool GetWindowRect(nint hwnd, out ScreenRect rect)
    {
        if (Win32Interop.GetWindowRect(hwnd, out var r))
        {
            rect = new ScreenRect(r.Left, r.Top, r.Right, r.Bottom);
            return true;
        }
        rect = default;
        return false;
    }
    public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags) =>
        Win32Interop.SetWindowPos(hwnd, insertAfter, x, y, width, height, flags);
    public bool TryGetMonitorWorkArea(nint hwnd, out ScreenRect workArea)
    {
        nint monitor = Win32Interop.MonitorFromWindow(hwnd, Win32Interop.MONITOR_DEFAULTTONEAREST);
        var mi = new Win32Interop.MONITORINFO { cbSize = Marshal.SizeOf<Win32Interop.MONITORINFO>() };
        if (Win32Interop.GetMonitorInfo(monitor, ref mi))
        {
            workArea = new ScreenRect(mi.rcWork.Left, mi.rcWork.Top, mi.rcWork.Right, mi.rcWork.Bottom);
            return true;
        }
        workArea = default;
        return false;
    }
    public IReadOnlyList<ScreenRect> GetAllMonitorWorkAreas() =>
        Win32Interop.GetAllMonitorWorkAreas()
            .Select(r => new ScreenRect(r.Left, r.Top, r.Right, r.Bottom))
            .ToList();
    public void AllowSetForegroundWindow() => _ = Win32Interop.AllowSetForegroundWindow(Win32Interop.ASFW_ANY);
    public bool ForceForegroundWindow(nint hwnd) => Win32Interop.ForceForegroundWindow(hwnd);
    public void SendNavigationKey(bool forward, bool useBrowserKey)
    {
        if (useBrowserKey)
        {
            Win32Interop.SendCleanKey(forward ? Win32Interop.VK_BROWSER_FORWARD : Win32Interop.VK_BROWSER_BACK);
        }
        else
        {
            Win32Interop.SendCleanAltArrow(forward);
        }
    }
    public void SendTabSwitch(bool previous) => Win32Interop.SendCleanTabSwitch(previous, usePageKeys: false);
    public void SendTabSwitch(bool previous, bool usePageKeys) => Win32Interop.SendCleanTabSwitch(previous, usePageKeys);
    public DateTime UtcNow => DateTime.UtcNow;
}
