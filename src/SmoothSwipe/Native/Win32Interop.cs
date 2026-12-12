using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace SmoothSwipe.Native;

internal static class Win32Interop
{
    public const int GWL_STYLE = -16;
    public const int GWL_EXSTYLE = -20;

    public const int WS_VISIBLE = 0x10000000;
    public const int WS_POPUP = unchecked((int)0x80000000);
    public const int WS_MINIMIZE = 0x20000000;
    public const int WS_CAPTION = 0x00C00000;
    public const int WS_BORDER = 0x00800000;
    public const int WS_THICKFRAME = 0x00040000;
    public const int WS_MAXIMIZEBOX = 0x00010000;
    public const int WS_MINIMIZEBOX = 0x00020000;
    public const int WS_EX_TOOLWINDOW = 0x00000080;
    public const int WS_EX_APPWINDOW = 0x00040000;
    public const int WS_EX_TOPMOST = 0x00000008;
    public const int WS_EX_LAYERED = 0x00080000;
    public const int WS_EX_TRANSPARENT = 0x00000020;
    public const int WS_EX_NOREDIRECTIONBITMAP = 0x00200000;
    public const int WS_EX_NOACTIVATE = 0x08000000;
    public static readonly nint DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = new(-4);

    public const int WH_KEYBOARD_LL = 13;
    public const int WH_MOUSE_LL = 14;
    public const int WM_KEYDOWN = 0x0100;
    public const int WM_SYSKEYDOWN = 0x0104;
    public const int WM_LBUTTONDOWN = 0x0201;
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_RBUTTONDOWN = 0x0204;
    public const int WM_RBUTTONUP = 0x0205;
    public const int WM_MBUTTONDOWN = 0x0207;
    public const int WM_XBUTTONDOWN = 0x020B;

    public const uint ULW_ALPHA = 0x00000002;
    public const byte AC_SRC_OVER = 0x00;
    public const byte AC_SRC_ALPHA = 0x01;
    public const uint DIB_RGB_COLORS = 0;
    public const uint BI_RGB = 0;
    public const uint SRCCOPY = 0x00CC0020;
    public const uint PM_REMOVE = 0x0001;

    public const uint GW_OWNER = 4;
    public const uint GA_ROOTOWNER = 3;
    public const int ASFW_ANY = -1;

    public const uint LWA_ALPHA = 0x00000002;

    public const uint WM_SYSCOMMAND = 0x0112;
    public const uint WM_APPCOMMAND = 0x0319;
    public const uint WM_HOTKEY = 0x0312;
    public const uint WM_INPUT = 0x00FF;
    public const int WM_MOUSEMOVE = 0x0200;
    public const uint WM_CLOSE = 0x0010;
    public const uint WM_CLIPBOARDUPDATE = 0x031D;

    public const nint SC_MINIMIZE = 0xF020;
    public const nint SC_RESTORE = 0xF120;
    public const nint SC_MAXIMIZE = 0xF030;

    public const int APPCOMMAND_BROWSER_BACKWARD = 1;
    public const int APPCOMMAND_BROWSER_FORWARD = 2;
    public const int APPCOMMAND_MEDIA_PLAY_PAUSE = 14;

    public static readonly nint HWND_TOPMOST = new(-1);
    public static readonly nint HWND_NOTOPMOST = new(-2);
    public const uint SWP_NOMOVE = 0x0002;
    public const uint SWP_NOSIZE = 0x0001;
    public const uint SWP_NOZORDER = 0x0004;
    public const uint SWP_NOREDRAW = 0x0008;
    public const uint SWP_NOACTIVATE = 0x0010;
    public const uint SWP_FRAMECHANGED = 0x0020;
    public const uint SWP_SHOWWINDOW = 0x0040;
    public const uint SWP_HIDEWINDOW = 0x0080;
    public const uint SWP_NOCOPYBITS = 0x0100;
    public const uint SWP_NOOWNERZORDER = 0x0200;

    public const uint WM_ERASEBKGND = 0x0014;
    public const uint WM_NCHITTEST = 0x0084;
    public const nint HTTRANSPARENT = -1;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint TOKEN_QUERY = 0x0008;
    public const int TokenElevation = 20;

    public const int SW_HIDE = 0;
    public const int SW_SHOWNOACTIVATE = 4;
    public const int SW_SHOW = 5;
    public const int SW_RESTORE = 9;
    public const int SW_MINIMIZE = 6;
    public const int SW_MAXIMIZE = 3;
    public const uint WPF_RESTORETOMAXIMIZED = 0x0002;

    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;
    public const uint EVENT_OBJECT_DESTROY = 0x8001;
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    public const int SM_CXSIZEFRAME = 32;
    public const int SM_XVIRTUALSCREEN = 76;
    public const int SM_YVIRTUALSCREEN = 77;
    public const int SM_CXVIRTUALSCREEN = 78;
    public const int SM_CYVIRTUALSCREEN = 79;
    public const int SM_CXPADDEDBORDER = 92;
    public const int VREFRESH = 116;

    public const uint WAIT_OBJECT_0 = 0x00000000;
    public const uint WAIT_TIMEOUT = 0x00000102;
    public const uint WAIT_FAILED = 0xFFFFFFFF;
    public const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    public const uint TIMER_ALL_ACCESS = 0x001F0003;

    public const uint DWM_TNP_RECTDESTINATION = 0x00000001;
    public const uint DWM_TNP_RECTSOURCE = 0x00000002;
    public const uint DWM_TNP_OPACITY = 0x00000004;
    public const uint DWM_TNP_VISIBLE = 0x00000008;
    public const uint DWM_TNP_SOURCECLIENTAREAONLY = 0x00000010;
    public const uint DWM_BB_ENABLE = 0x00000001;
    public const uint DWM_BB_BLURREGION = 0x00000002;
    public const int BLACK_BRUSH = 4;

    public const int DWMWA_TRANSITIONS_FORCEDISABLED = 3;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    public const int DWMWA_CLOAKED = 14;
    public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    public const int DWMWA_BORDER_COLOR = 34;
    public const int DWMWA_SYSTEMBACKDROP_TYPE = 38;

    public const int DWMSBT_MAINWINDOW = 2; // Mica
    public const int DWMSBT_TRANSIENTWINDOW = 3; // Acrylic
    public const int DWMSBT_TABBEDWINDOW = 4; // Tabbed Mica
    public const int DWMWCP_DONOTROUND = 1;
    public const int DWMWCP_ROUND = 2;
    public const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    public const ushort VK_TAB = 0x09;
    public const ushort VK_SHIFT = 0x10;
    public const ushort VK_LWIN = 0x5B;
    public const ushort VK_RWIN = 0x5C;
    public const ushort VK_CONTROL = 0x11;
    public const ushort VK_LSHIFT = 0xA0;
    public const ushort VK_RSHIFT = 0xA1;
    public const ushort VK_LCONTROL = 0xA2;
    public const ushort VK_RCONTROL = 0xA3;
    public const ushort VK_LMENU = 0xA4;
    public const ushort VK_RMENU = 0xA5;
    public const ushort VK_LEFT = 0x25;
    public const ushort VK_RIGHT = 0x27;
    public const ushort VK_PRIOR = 0x21; // Page Up
    public const ushort VK_NEXT = 0x22;  // Page Down
    public const ushort VK_BROWSER_BACK = 0xA6;
    public const ushort VK_BROWSER_FORWARD = 0xA7;
    public const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

    public const uint MSGFLT_ALLOW = 1;
    public static readonly nint HWND_BROADCAST = new(0xFFFF);

    public const uint MOD_ALT = 0x0001;
    public const uint MOD_CONTROL = 0x0002;
    public const uint MOD_SHIFT = 0x0004;
    public const uint MOD_WIN = 0x0008;
    public const uint MOD_NOREPEAT = 0x4000;

    public const uint MONITOR_DEFAULTTONEAREST = 2;
    public const uint WDA_EXCLUDEFROMCAPTURE = 0x00000011;

    public delegate bool EnumWindowsProc(nint hWnd, nint lParam);
    public delegate bool MonitorEnumProc(nint hMonitor, nint hdcMonitor, ref RECT lprcMonitor, nint dwData);
    public delegate void WinEventDelegate(nint hWinEventHook, uint eventType, nint hwnd, int idObject, int idChild, uint dwEventThread, uint dwmsEventTime);
    public delegate nint LowLevelHookProc(int nCode, nint wParam, nint lParam);
    public delegate nint WndProcDelegate(nint hWnd, uint msg, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct WNDCLASSEXW
    {
        public uint cbSize;
        public uint style;
        public nint lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public nint hInstance;
        public nint hIcon;
        public nint hCursor;
        public nint hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public nint hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE
    {
        public int cx;
        public int cy;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public uint mouseData;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KBDLLHOOKSTRUCT
    {
        public uint vkCode;
        public uint scanCode;
        public uint flags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    public struct BLENDFUNCTION
    {
        public byte BlendOp;
        public byte BlendFlags;
        public byte SourceConstantAlpha;
        public byte AlphaFormat;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct UPDATELAYEREDWINDOWINFO
    {
        public int cbSize;
        public nint hdcDst;
        public nint pptDst;
        public nint psize;
        public nint hdcSrc;
        public nint pptSrc;
        public uint crKey;
        public nint pblend;
        public uint dwFlags;
        public nint prcDirty;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
        public int Width => Right - Left;
        public int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct WINDOWPLACEMENT
    {
        public int length;
        public uint flags;
        public uint showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public nint dwExtraInfo;
    }

    public enum QUERY_USER_NOTIFICATION_STATE
    {
        QUNS_NOT_PRESENT = 1,
        QUNS_BUSY = 2,
        QUNS_RUNNING_D3D_FULL_SCREEN = 3,
        QUNS_PRESENTATION_MODE = 4,
        QUNS_ACCEPTS_NOTIFICATIONS = 5,
        QUNS_QUIET_TIME = 6,
        QUNS_APP = 7
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MARGINS
    {
        public int cxLeftWidth;
        public int cxRightWidth;
        public int cyTopHeight;
        public int cyBottomHeight;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_BLURBEHIND
    {
        public uint dwFlags;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fEnable;
        public nint hRgnBlur;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fTransitionOnMaximized;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DWM_THUMBNAIL_PROPERTIES
    {
        public uint dwFlags;
        public RECT rcDestination;
        public RECT rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)]
        public bool fSourceClientAreaOnly;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MSG
    {
        public nint hwnd;
        public uint message;
        public nint wParam;
        public nint lParam;
        public uint time;
        public POINT pt;
    }

    [DllImport("gdi32.dll")] public static extern bool DeleteObject(nint hObject);
    [DllImport("gdi32.dll")] public static extern nint CreateRectRgn(int x1, int y1, int x2, int y2);
    [DllImport("gdi32.dll")] public static extern nint GetStockObject(int fnObject);
    [DllImport("gdi32.dll")] public static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] public static extern nint SelectObject(nint hdc, nint h);
    [DllImport("gdi32.dll")] public static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);
    [DllImport("gdi32.dll")] public static extern int GetDeviceCaps(nint hdc, int nIndex);
    [DllImport("gdi32.dll", SetLastError = true)] public static extern bool BitBlt(nint hdcDest, int xDest, int yDest, int width, int height, nint hdcSrc, int xSrc, int ySrc, uint rop);
    [DllImport("user32.dll")] public static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);
    [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG lpMsg);
    [DllImport("user32.dll")] public static extern nint DispatchMessage(ref MSG lpMsg);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool AddClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool RemoveClipboardFormatListener(nint hwnd);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWindowsHookEx(int idHook, LowLevelHookProc lpfn, nint hMod, uint dwThreadId);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool UnhookWindowsHookEx(nint hhk);
    [DllImport("user32.dll")] public static extern nint CallNextHookEx(nint hhk, int nCode, nint wParam, nint lParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool UpdateLayeredWindowIndirect(nint hwnd, ref UPDATELAYEREDWINDOWINFO pULWInfo);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool SetWindowDisplayAffinity(nint hWnd, uint dwAffinity);
    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateWindowEx(
        int dwExStyle,
        string lpClassName,
        string lpWindowName,
        int dwStyle,
        int x,
        int y,
        int nWidth,
        int nHeight,
        nint hWndParent,
        nint hMenu,
        nint hInstance,
        nint lpParam);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool DestroyWindow(nint hWnd);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, nint lParam);
    [DllImport("user32.dll")] public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(nint hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindow(nint hWnd);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hWnd);
    [DllImport("user32.dll")] public static extern bool IsIconic(nint hWnd);
    [DllImport("user32.dll")] public static extern bool IsZoomed(nint hWnd);
    [DllImport("user32.dll")] public static extern bool ShowWindow(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool ShowWindowAsync(nint hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern nint GetWindowLongPtr(nint hWnd, int nIndex);
    [DllImport("user32.dll", SetLastError = true)] public static extern nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern bool GetWindowPlacement(nint hWnd, ref WINDOWPLACEMENT lpwndpl);
    [DllImport("user32.dll")] public static extern bool PostMessage(nint hWnd, uint Msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] public static extern nint SendMessage(nint hWnd, uint Msg, nint wParam, nint lParam);
    [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(nint hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")] public static extern bool GetLayeredWindowAttributes(nint hwnd, out uint pcrKey, out byte pbAlpha, out uint pdwFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowText(nint hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetWindowTextLength(nint hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(nint hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(nint hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] public static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);
    [DllImport("user32.dll")] public static extern nint MonitorFromPoint(POINT pt, uint dwFlags);
    [DllImport("user32.dll")] public static extern bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);
    [DllImport("shcore.dll")] public static extern int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")] public static extern bool EnumDisplayMonitors(nint hdc, nint lprcClip, MonitorEnumProc lpfnEnum, nint dwData);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT lpPoint);
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] public static extern int GetSystemMetricsForDpi(int nIndex, uint dpi);
    [DllImport("user32.dll")] public static extern nint SetWinEventHook(uint eventMin, uint eventMax, nint hmodWinEventProc, WinEventDelegate lpfnWinEventProc, uint idProcess, uint idThread, uint dwFlags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(nint hWinEventHook);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(nint hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(nint hWnd, int id);
    [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint uCode, uint uMapType);
    [DllImport("user32.dll")] public static extern nint GetShellWindow();
    [DllImport("user32.dll")] public static extern bool AllowSetForegroundWindow(int dwProcessId);
    [DllImport("user32.dll")] public static extern nint GetWindow(nint hWnd, uint uCmd);
    [DllImport("user32.dll")] public static extern nint GetAncestor(nint hWnd, uint gaFlags);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(nint hWnd);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] public static extern bool IsHungAppWindow(nint hWnd);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")] public static extern void SwitchToThisWindow(nint hWnd, bool fAltTab);
    [DllImport("user32.dll")] public static extern bool DestroyIcon(nint hIcon);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string lpString);
    [DllImport("user32.dll")] public static extern bool ChangeWindowMessageFilterEx(nint hWnd, uint msg, uint action, nint pChangeFilterStruct);
    [DllImport("user32.dll", EntryPoint = "RegisterClassExW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern ushort RegisterClassEx(ref WNDCLASSEXW lpwcx);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW", CharSet = CharSet.Unicode)]
    public static extern nint DefWindowProc(nint hWnd, uint uMsg, nint wParam, nint lParam);
    [DllImport("user32.dll")] public static extern bool GetClientRect(nint hWnd, out RECT lpRect);
    [DllImport("user32.dll")] public static extern int FillRect(nint hDC, ref RECT lprc, nint hbr);
    [DllImport("user32.dll")] public static extern bool PrintWindow(nint hwnd, nint hdcBlt, uint nFlags);
    [DllImport("user32.dll")] public static extern nint SetThreadDpiAwarenessContext(nint dpiContext);

    [DllImport("winmm.dll")] public static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] public static extern uint timeEndPeriod(uint uPeriod);

    [DllImport("d3d11.dll")]
    public static extern int D3D11CreateDevice(
        nint pAdapter,
        int DriverType,
        nint Software,
        uint Flags,
        nint pFeatureLevels,
        uint FeatureLevels,
        uint SDKVersion,
        out nint ppDevice,
        out int pFeatureLevel,
        out nint ppImmediateContext);

    [DllImport("dcomp.dll")]
    public static extern int DCompositionCreateDevice2(
        nint renderingDevice,
        ref Guid iid,
        out nint dcompDevice);

    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] public static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandle(string? lpModuleName);
    [DllImport("kernel32.dll")] public static extern bool SetProcessWorkingSetSize(nint hProcess, nint dwMinimumWorkingSetSize, nint dwMaximumWorkingSetSize);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern nint OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);
    [DllImport("kernel32.dll", SetLastError = true)] public static extern bool CloseHandle(nint hObject);
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerExW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateWaitableTimerEx(nint lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);
    [DllImport("kernel32.dll", EntryPoint = "CreateWaitableTimerW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern nint CreateWaitableTimer(nint lpTimerAttributes, [MarshalAs(UnmanagedType.Bool)] bool bManualReset, string? lpTimerName);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern bool SetWaitableTimer(nint hTimer, ref long pDueTime, int lPeriod, nint pfnCompletionRoutine, nint lpArgToCompletionRoutine, [MarshalAs(UnmanagedType.Bool)] bool fResume);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint WaitForSingleObject(nint hHandle, uint dwMilliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern unsafe uint WaitForMultipleObjects(uint nCount, nint* lpHandles, [MarshalAs(UnmanagedType.Bool)] bool bWaitAll, uint dwMilliseconds);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern bool QueryFullProcessImageName(nint hProcess, uint dwFlags, StringBuilder lpExeName, ref uint lpdwSize);

    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool OpenProcessToken(nint ProcessHandle, uint DesiredAccess, out nint TokenHandle);
    [DllImport("advapi32.dll", SetLastError = true)]
    public static extern bool GetTokenInformation(nint TokenHandle, int TokenInformationClass, out int TokenInformation, int TokenInformationLength, out int ReturnLength);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(nint hwnd, int dwAttribute, out RECT pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);

    [DllImport("dwmapi.dll")]
    public static extern int DwmExtendFrameIntoClientArea(nint hwnd, ref MARGINS pMarInset);

    [DllImport("dwmapi.dll")]
    public static extern int DwmEnableBlurBehindWindow(nint hWnd, ref DWM_BLURBEHIND pBlurBehind);

    [DllImport("dwmapi.dll")]
    public static extern int DwmRegisterThumbnail(nint hwndDestination, nint hwndSource, out nint phThumbnailId);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUnregisterThumbnail(nint hThumbnailId);

    [DllImport("dwmapi.dll")]
    public static extern int DwmUpdateThumbnailProperties(nint hThumbnailId, ref DWM_THUMBNAIL_PROPERTIES ptnProperties);

    [DllImport("dwmapi.dll")]
    public static extern int DwmQueryThumbnailSourceSize(nint hThumbnail, out SIZE pSize);

    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();

    [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern int SetPreferredAppMode(int preferredAppMode);

    [DllImport("uxtheme.dll", EntryPoint = "#136", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern void FlushMenuThemes();

    [DllImport("shell32.dll")]
    public static extern int SHQueryUserNotificationState(out QUERY_USER_NOTIFICATION_STATE pquns);

    public static string GetWindowTitle(nint hWnd)
    {
        int len = GetWindowTextLength(hWnd);
        if (len <= 0) return string.Empty;
        var sb = new StringBuilder(len + 1);
        _ = GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static string GetWindowClassName(nint hWnd)
    {
        var sb = new StringBuilder(256);
        _ = GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static bool IsWindowCloaked(nint hWnd)
    {
        int hr = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out int cloaked, sizeof(int));
        return hr == 0 && cloaked != 0;
    }

    private static readonly Lazy<bool> CachedIsElevated = new(IsCurrentProcessElevated);
    private sealed record CachedProcessEntry(nint Hwnd, uint Pid, string Name);
    private static CachedProcessEntry? _lastFgProcess;

    /// <summary>
    /// Fast, non-blocking UIPI check (~15 µs): returns true when SmoothSwipe is running non-elevated
    /// and <paramref name="hwnd"/> belongs to an elevated/system process whose WM_SYSCOMMAND messages
    /// will be rejected by Windows UIPI.
    /// </summary>
    public static bool IsWindowBlockedByUipi(nint hwnd)
    {
        if (hwnd == 0 || CachedIsElevated.Value)
            return false;

        _ = GetWindowThreadProcessId(hwnd, out uint pid);
        if (pid == 0)
            return false;

        nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == 0)
        {
            return Marshal.GetLastWin32Error() == 5; // ERROR_ACCESS_DENIED
        }

        try
        {
            if (!OpenProcessToken(hProc, TOKEN_QUERY, out nint hToken) || hToken == 0)
                return false;

            try
            {
                if (GetTokenInformation(hToken, TokenElevation, out int isElevated, sizeof(int), out _))
                {
                    return isElevated != 0;
                }
                return false;
            }
            finally
            {
                _ = CloseHandle(hToken);
            }
        }
        finally
        {
            _ = CloseHandle(hProc);
        }
    }

    /// <summary>
    /// Reliably activates and focuses a restored window from a background process
    /// (equivalent to AutoHotkey's WinActivate), avoiding silent SetForegroundWindow rejections
    /// while trying direct activation before cross-thread AttachThreadInput.
    /// </summary>
    public static bool ForceForegroundWindow(nint target)
    {
        if (target == 0 || !IsWindow(target) || IsHungAppWindow(target))
            return false;

        if (GetForegroundWindow() == target)
            return true;

        _ = AllowSetForegroundWindow(ASFW_ANY);

        // Fast path: when AllowSetForegroundWindow succeeded, SetForegroundWindow works directly
        // without cross-process AttachThreadInput synchronization stalls.
        if (SetForegroundWindow(target) || GetForegroundWindow() == target)
            return true;

        nint fgHwnd = GetForegroundWindow();
        uint currentThread = GetCurrentThreadId();
        uint fgThread = (fgHwnd != 0 && !IsHungAppWindow(fgHwnd))
            ? GetWindowThreadProcessId(fgHwnd, out _)
            : 0;
        uint targetThread = GetWindowThreadProcessId(target, out _);

        bool attachedFg = false;
        bool attachedTarget = false;
        try
        {
            if (fgThread != 0 && fgThread != currentThread)
            {
                attachedFg = AttachThreadInput(currentThread, fgThread, true);
            }
            if (targetThread != 0 && targetThread != currentThread && targetThread != fgThread)
            {
                attachedTarget = AttachThreadInput(currentThread, targetThread, true);
            }

            _ = BringWindowToTop(target);
            bool focused = SetForegroundWindow(target);
            if (!focused && GetForegroundWindow() != target)
            {
                SwitchToThisWindow(target, true);
                focused = GetForegroundWindow() == target;
            }
            return focused;
        }
        finally
        {
            if (attachedTarget)
            {
                _ = AttachThreadInput(currentThread, targetThread, false);
            }
            if (attachedFg)
            {
                _ = AttachThreadInput(currentThread, fgThread, false);
            }
        }
    }

    public static string GetForegroundProcessName()
    {
        nint fg = GetForegroundWindow();
        if (fg == 0) return string.Empty;
        _ = GetWindowThreadProcessId(fg, out uint pid);
        if (pid == 0) return string.Empty;

        var cached = Volatile.Read(ref _lastFgProcess);
        if (cached is not null && cached.Hwnd == fg && cached.Pid == pid)
            return cached.Name;

        string resolved = TryQueryProcessNameFast(pid);
        if (string.IsNullOrEmpty(resolved))
        {
            try
            {
                using var proc = Process.GetProcessById((int)pid);
                resolved = proc.ProcessName;
            }
            catch
            {
                resolved = string.Empty;
            }
        }

        if (!string.IsNullOrEmpty(resolved))
        {
            Volatile.Write(ref _lastFgProcess, new CachedProcessEntry(fg, pid, resolved));
        }
        return resolved;
    }

    private static string TryQueryProcessNameFast(uint pid)
    {
        nint hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == 0) return string.Empty;
        try
        {
            var sb = new StringBuilder(260);
            uint cap = (uint)sb.Capacity;
            if (!QueryFullProcessImageName(hProc, 0, sb, ref cap) || cap == 0)
                return string.Empty;

            return System.IO.Path.GetFileNameWithoutExtension(sb.ToString(0, (int)cap));
        }
        catch
        {
            return string.Empty;
        }
        finally
        {
            _ = CloseHandle(hProc);
        }
    }

    public static bool ApplyWindows11MicaDark(nint hWnd, bool transient = false)
    {
        if (hWnd == 0) return false;
        int dark = 1;
        _ = DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));

        int corner = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));

        int backdrop = transient ? DWMSBT_TRANSIENTWINDOW : DWMSBT_MAINWINDOW;
        int hr = DwmSetWindowAttribute(hWnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
        if (hr == 0 && !transient)
        {
            var margins = new MARGINS
            {
                cxLeftWidth = -1,
                cxRightWidth = -1,
                cyTopHeight = -1,
                cyBottomHeight = -1
            };
            _ = DwmExtendFrameIntoClientArea(hWnd, ref margins);
            return true;
        }

        return false;
    }

    public static void EnableDarkMenus()
    {
        try
        {
            // PreferredAppMode: 2 = ForceDark
            _ = SetPreferredAppMode(2);
            FlushMenuThemes();
        }
        catch
        {
            // Ignore on Windows builds without uxtheme dark mode exports
        }
    }

    public static bool TrySetWindowExStyle(nint hWnd, long newExStyle)
    {
        if (hWnd == 0 || !IsWindow(hWnd)) return false;
        Marshal.SetLastPInvokeError(0);
        nint prev = SetWindowLongPtr(hWnd, GWL_EXSTYLE, (nint)newExStyle);
        return prev != 0 || Marshal.GetLastPInvokeError() == 0;
    }

    public static void TrimWorkingSet()
    {
        try
        {
            _ = SetProcessWorkingSetSize(GetCurrentProcess(), new nint(-1), new nint(-1));
        }
        catch
        {
            // Ignore on restricted environments
        }
    }

    public static bool IsCurrentProcessElevated()
    {
        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var principal = new System.Security.Principal.WindowsPrincipal(identity);
        return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
    }

    private static readonly ushort[] ModifierKeys =
    [
        VK_LCONTROL, VK_RCONTROL,
        VK_LMENU, VK_RMENU,
        VK_LSHIFT, VK_RSHIFT,
        VK_LWIN, VK_RWIN
    ];

    /// <summary>
    /// Atomically releases any currently held modifier keys (such as Ctrl from a Ctrl+, / Ctrl+. hotkey
    /// or Windows Precision Touchpad gesture) and sends a clean single key press/release in one SendInput call.
    /// Zero sleep, zero stuck modifiers, zero Ctrl+BrowserBack interference.
    /// </summary>
    public static void SendCleanKey(ushort vk)
    {
        var inputs = new List<INPUT>(10);

        foreach (ushort mod in ModifierKeys)
        {
            if ((GetAsyncKeyState(mod) & 0x8000) != 0)
            {
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = mod,
                            dwFlags = KEYEVENTF_KEYUP | (IsExtendedKey(mod) ? KEYEVENTF_EXTENDEDKEY : 0)
                        }
                    }
                });
            }
        }

        uint ext = IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0;
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = vk, dwFlags = ext }
            }
        });
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT { wVk = vk, dwFlags = KEYEVENTF_KEYUP | ext }
            }
        });

        _ = SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>());
    }

    /// <summary>
    /// Atomically releases any currently held modifier keys (such as Ctrl from a Ctrl+, / Ctrl+. hotkey)
    /// and sends Alt+Left or Alt+Right in one SendInput call with zero stuck modifier keys.
    /// </summary>
    public static void SendCleanAltArrow(bool forward)
    {
        var inputs = new List<INPUT>(12);

        foreach (ushort mod in ModifierKeys)
        {
            if ((GetAsyncKeyState(mod) & 0x8000) != 0)
            {
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = mod,
                            dwFlags = KEYEVENTF_KEYUP | (IsExtendedKey(mod) ? KEYEVENTF_EXTENDEDKEY : 0)
                        }
                    }
                });
            }
        }

        ushort arrow = forward ? VK_RIGHT : VK_LEFT;
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LMENU } }
        });
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = arrow, dwFlags = KEYEVENTF_EXTENDEDKEY } }
        });
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = arrow, dwFlags = KEYEVENTF_KEYUP | KEYEVENTF_EXTENDEDKEY } }
        });
        inputs.Add(new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LMENU, dwFlags = KEYEVENTF_KEYUP } }
        });

        _ = SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>());
    }

    public static void SendKeyCombo(params ushort[] virtualKeys)
    {
        if (virtualKeys.Length == 0) return;
        var inputs = new INPUT[virtualKeys.Length * 2];
        int idx = 0;

        foreach (ushort vk in virtualKeys)
        {
            inputs[idx++] = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        dwFlags = IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0
                    }
                }
            };
        }

        for (int i = virtualKeys.Length - 1; i >= 0; i--)
        {
            ushort vk = virtualKeys[i];
            inputs[idx++] = new INPUT
            {
                type = INPUT_KEYBOARD,
                U = new InputUnion
                {
                    ki = new KEYBDINPUT
                    {
                        wVk = vk,
                        dwFlags = KEYEVENTF_KEYUP | (IsExtendedKey(vk) ? KEYEVENTF_EXTENDEDKEY : 0)
                    }
                }
            };
        }

        _ = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    public static RECT GetVirtualScreenRect()
    {
        int x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        int y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        int w = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        int h = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        return new RECT { Left = x, Top = y, Right = x + w, Bottom = y + h };
    }

    public static (int X, int Y) NormalizedToPrimaryScreenPx(double normX, double normY)
    {
        const uint MONITOR_DEFAULTTOPRIMARY = 1;
        nint hMon = MonitorFromPoint(new POINT { X = 0, Y = 0 }, MONITOR_DEFAULTTOPRIMARY);
        if (hMon != 0)
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                int w = Math.Max(1, mi.rcMonitor.Width);
                int h = Math.Max(1, mi.rcMonitor.Height);
                return (
                    mi.rcMonitor.Left + (int)Math.Round(Math.Clamp(normX, 0.0, 1.0) * (w - 1)),
                    mi.rcMonitor.Top + (int)Math.Round(Math.Clamp(normY, 0.0, 1.0) * (h - 1)));
            }
        }
        var vr = GetVirtualScreenRect();
        return (
            vr.Left + (int)Math.Round(Math.Clamp(normX, 0.0, 1.0) * Math.Max(1, vr.Width - 1)),
            vr.Top + (int)Math.Round(Math.Clamp(normY, 0.0, 1.0) * Math.Max(1, vr.Height - 1)));
    }

    public static bool GetMonitorWorkAreaAtPoint(int x, int y, out RECT workArea)
    {
        workArea = default;
        nint hMon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
        if (hMon == 0) return false;
        var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(hMon, ref mi)) return false;
        workArea = mi.rcWork;
        return true;
    }

    public static float GetMonitorDpiScaleAtPoint(int x, int y)
    {
        try
        {
            nint hMon = MonitorFromPoint(new POINT { X = x, Y = y }, MONITOR_DEFAULTTONEAREST);
            if (hMon != 0 && GetDpiForMonitor(hMon, 0, out uint dpiX, out _) == 0 && dpiX >= 96)
            {
                return Math.Clamp(dpiX / 96f, 1f, 3f);
            }
        }
        catch
        {
            // Fallback to 1.0x if shcore is unavailable
        }
        return 1f;
    }

    public static List<RECT> GetAllMonitorWorkAreas()
    {
        var list = new List<RECT>(4);
        EnumDisplayMonitors(0, 0, (nint hMon, nint _, ref RECT _, nint _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(hMon, ref mi))
            {
                list.Add(mi.rcWork);
            }
            return true;
        }, 0);
        list.Sort((a, b) => a.Left != b.Left ? a.Left.CompareTo(b.Left) : a.Top.CompareTo(b.Top));
        return list;
    }

    /// <summary>
    /// Atomically releases any currently held modifier keys and sends either:
    /// - Ctrl+PageUp / Ctrl+PageDown (for browsers, VS Code, Terminals — switches tabs immediately without MRU peek)
    /// - Ctrl+Shift+Tab / Ctrl+Tab (for other apps)
    /// in a single SendInput call.
    /// </summary>
    public static void SendCleanTabSwitch(bool previous, bool usePageKeys = false)
    {
        var inputs = new List<INPUT>(14);

        foreach (ushort mod in ModifierKeys)
        {
            if ((GetAsyncKeyState(mod) & 0x8000) != 0)
            {
                inputs.Add(new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = mod,
                            wScan = (ushort)MapVirtualKey(mod, 0),
                            dwFlags = KEYEVENTF_KEYUP | (IsExtendedKey(mod) ? KEYEVENTF_EXTENDEDKEY : 0)
                        }
                    }
                });
            }
        }

        ushort ctrlScan = (ushort)MapVirtualKey(VK_LCONTROL, 0);
        inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LCONTROL, wScan = ctrlScan } } });

        if (usePageKeys)
        {
            ushort pageVk = previous ? VK_PRIOR : VK_NEXT;
            ushort pageScan = (ushort)MapVirtualKey(pageVk, 0);
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = pageVk, wScan = pageScan, dwFlags = KEYEVENTF_EXTENDEDKEY } } });
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = pageVk, wScan = pageScan, dwFlags = KEYEVENTF_KEYUP | KEYEVENTF_EXTENDEDKEY } } });
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LCONTROL, wScan = ctrlScan, dwFlags = KEYEVENTF_KEYUP } } });
            _ = SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>());
        }
        else
        {
            ushort shiftScan = (ushort)MapVirtualKey(VK_LSHIFT, 0);
            ushort tabScan = (ushort)MapVirtualKey(VK_TAB, 0);
            if (previous)
            {
                inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LSHIFT, wScan = shiftScan } } });
            }
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_TAB, wScan = tabScan } } });
            inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_TAB, wScan = tabScan, dwFlags = KEYEVENTF_KEYUP } } });
            if (previous)
            {
                inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wVk = VK_LSHIFT, wScan = shiftScan, dwFlags = KEYEVENTF_KEYUP } } });
            }

            _ = SendInput((uint)inputs.Count, [.. inputs], Marshal.SizeOf<INPUT>());

            // Release Ctrl after a short async delay so MRU Ctrl+Tab switchers register the key-up
            // and commit the tab switch instead of staying open peeking at the next tab.
            _ = Task.Run(async () =>
            {
                await Task.Delay(25);
                var ctrlUp = new[]
                {
                    new INPUT
                    {
                        type = INPUT_KEYBOARD,
                        U = new InputUnion
                        {
                            ki = new KEYBDINPUT
                            {
                                wVk = VK_LCONTROL,
                                wScan = ctrlScan,
                                dwFlags = KEYEVENTF_KEYUP
                            }
                        }
                    }
                };
                _ = SendInput(1, ctrlUp, Marshal.SizeOf<INPUT>());
            });
        }
    }

    private static bool IsExtendedKey(ushort vk) =>
        vk is VK_LWIN or VK_RWIN or VK_RCONTROL or VK_RMENU or VK_LEFT or VK_RIGHT or VK_PRIOR or VK_NEXT or VK_BROWSER_BACK or VK_BROWSER_FORWARD or VK_MEDIA_PLAY_PAUSE;
}
