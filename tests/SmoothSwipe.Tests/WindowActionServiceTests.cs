using SmoothSwipe.Actions;
using SmoothSwipe.Models;
using Xunit;

namespace SmoothSwipe.Tests;

public sealed class WindowActionServiceTests
{
    private const int WS_MINIMIZEBOX = 0x00020000;
    private const int WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_EX_TOOLWINDOW = 0x00000080;
    private const int WS_EX_TOPMOST = 0x00000008;
    private const int WS_EX_APPWINDOW = 0x00040000;
    private const int WS_EX_LAYERED = 0x00080000;
    private const int WS_EX_TRANSPARENT = 0x00000020;
    private const nint SC_MINIMIZE = 0xF020;
    private const nint SC_RESTORE = 0xF120;
    private const nint SC_MAXIMIZE = 0xF030;

    private sealed class FakeWindow
    {
        public nint Hwnd { get; init; }
        public string Title { get; set; } = "App";
        public string ClassName { get; set; } = "Chrome_WidgetWin_1";
        public bool Visible { get; set; } = true;
        public bool Cloaked { get; set; }
        public bool Iconic { get; set; }
        public bool Zoomed { get; set; }
        public bool WasZoomedBeforeMinimize { get; set; }
        public long Style { get; set; } = WS_MINIMIZEBOX | WS_MAXIMIZEBOX;
        public long ExStyle { get; set; }
        public byte Alpha { get; set; } = 255;
        public bool HasAlpha { get; set; }
        public bool DenySysCommand { get; set; }
        public bool DenySetExStyle { get; set; }
        public bool DenySetAlpha { get; set; }
        public nint Owner { get; set; }
        public nint RootOwner { get; set; }
        public ScreenRect Rect { get; set; } = new(100, 100, 1100, 800);
    }

    private sealed class FakeWindowPlatform : IWindowPlatform
    {
        public List<FakeWindow> Windows { get; } = [];
        public List<ScreenRect> Monitors { get; } = [new(0, 0, 1920, 1040)];
        public nint ForegroundHwnd { get; set; }
        public string ForegroundProcessName { get; set; } = "chrome";
        public DateTime UtcNow { get; set; } = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        public List<(nint Hwnd, nint Command)> SysCommands { get; } = [];
        public List<nint> ForcedForegroundCalls { get; } = [];
        public List<(bool Forward, bool UseBrowserKey)> NavigationCalls { get; } = [];
        public List<bool> TabSwitchCalls { get; } = [];
        public List<(nint Hwnd, byte Alpha)> AlphaCalls { get; } = [];
        public List<(nint Hwnd, nint InsertAfter, int X, int Y, int W, int H, uint Flags)> SetWindowPosCalls { get; } = [];
        public List<string> CallOrder { get; } = [];
        public bool DelayIconicOnMinimize { get; set; }

        private FakeWindow? Find(nint hwnd) => Windows.FirstOrDefault(w => w.Hwnd == hwnd);

        public IReadOnlyList<nint> EnumerateTopLevelWindows() => Windows.Select(w => w.Hwnd).ToList();
        public nint GetForegroundWindow() => ForegroundHwnd;
        public bool IsWindow(nint hwnd) => Find(hwnd) is not null;
        public bool IsWindowVisible(nint hwnd) => Find(hwnd)?.Visible ?? false;
        public bool IsWindowCloaked(nint hwnd) => Find(hwnd)?.Cloaked ?? false;
        public bool IsIconic(nint hwnd) => Find(hwnd)?.Iconic ?? false;
        public bool IsZoomed(nint hwnd) => Find(hwnd)?.Zoomed ?? false;
        public long GetWindowStyle(nint hwnd) => Find(hwnd)?.Style ?? 0;
        public long GetWindowExStyle(nint hwnd) => Find(hwnd)?.ExStyle ?? 0;
        public bool SetWindowExStyle(nint hwnd, long newExStyle)
        {
            var w = Find(hwnd);
            if (w is null || w.DenySetExStyle) return false;
            w.ExStyle = newExStyle;
            CallOrder.Add($"SetWindowExStyle:{newExStyle:X}");
            return true;
        }
        public bool TryGetLayeredAlpha(nint hwnd, out byte alpha)
        {
            var w = Find(hwnd);
            if (w is not null && w.HasAlpha)
            {
                alpha = w.Alpha;
                return true;
            }
            alpha = 255;
            return false;
        }
        public bool SetLayeredAlpha(nint hwnd, byte alpha)
        {
            var w = Find(hwnd);
            if (w is null || w.DenySetAlpha) return false;
            w.Alpha = alpha;
            w.HasAlpha = true;
            AlphaCalls.Add((hwnd, alpha));
            CallOrder.Add($"SetLayeredAlpha:{alpha}");
            return true;
        }
        public nint GetOwnerWindow(nint hwnd) => Find(hwnd)?.Owner ?? 0;
        public nint GetRootOwnerWindow(nint hwnd) => Find(hwnd)?.RootOwner ?? hwnd;
        public string GetWindowClassName(nint hwnd) => Find(hwnd)?.ClassName ?? string.Empty;
        public string GetWindowTitle(nint hwnd) => Find(hwnd)?.Title ?? string.Empty;
        public string GetForegroundProcessName() => ForegroundProcessName;

        public bool PostSysCommand(nint hwnd, nint command)
        {
            var w = Find(hwnd);
            if (w is null || w.DenySysCommand) return false;
            SysCommands.Add((hwnd, command));
            CallOrder.Add($"PostSysCommand:{command:X}");

            if (command == SC_MINIMIZE)
            {
                if (!DelayIconicOnMinimize)
                {
                    w.WasZoomedBeforeMinimize = w.Zoomed;
                    w.Iconic = true;
                    w.Zoomed = false;
                    if (ForegroundHwnd == hwnd) ForegroundHwnd = 0;
                }
            }
            else if (command == SC_RESTORE)
            {
                if (w.Iconic)
                {
                    w.Iconic = false;
                    w.Zoomed = w.WasZoomedBeforeMinimize;
                }
                else if (w.Zoomed)
                {
                    w.Zoomed = false; // Sending SC_RESTORE twice un-maximizes!
                }
            }
            else if (command == SC_MAXIMIZE)
            {
                w.Iconic = false;
                w.Zoomed = true;
            }
            return true;
        }

        public bool PostClose(nint hwnd) => true;

        public bool SetTopMost(nint hwnd, bool topMost)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            if (topMost)
                w.ExStyle |= WS_EX_TOPMOST;
            else
                w.ExStyle &= ~WS_EX_TOPMOST;
            CallOrder.Add($"SetTopMost:{topMost}");
            return true;
        }

        public void AllowSetForegroundWindow()
        {
            CallOrder.Add("AllowSetForegroundWindow");
        }

        public bool ForceForegroundWindow(nint hwnd)
        {
            ForcedForegroundCalls.Add(hwnd);
            CallOrder.Add("ForceForegroundWindow");
            ForegroundHwnd = hwnd;
            return true;
        }

        public void SendNavigationKey(bool forward, bool useBrowserKey)
        {
            NavigationCalls.Add((forward, useBrowserKey));
            CallOrder.Add($"SendNavigationKey:{forward}:{useBrowserKey}");
        }

        public void SendTabSwitch(bool previous)
        {
            TabSwitchCalls.Add(previous);
            CallOrder.Add($"SendTabSwitch:{previous}");
        }

        public bool ShowWindow(nint hwnd, int nCmdShow)
        {
            var w = Find(hwnd);
            if (w is null) return false;
            bool wasVisible = w.Visible;
            if (nCmdShow == 0) // SW_HIDE
            {
                w.Visible = false;
            }
            else if (nCmdShow is 5 or 4) // SW_SHOW / SW_SHOWNOACTIVATE
            {
                w.Visible = true;
            }
            else if (nCmdShow == 9) // SW_RESTORE
            {
                w.Visible = true;
                w.Iconic = false;
                w.Zoomed = false;
            }
            CallOrder.Add($"ShowWindow:{hwnd}:{nCmdShow}");
            return wasVisible;
        }

        public bool GetWindowRect(nint hwnd, out ScreenRect rect)
        {
            var w = Find(hwnd);
            if (w is null)
            {
                rect = default;
                return false;
            }
            rect = w.Rect;
            return true;
        }

        public bool SetWindowPos(nint hwnd, nint insertAfter, int x, int y, int width, int height, uint flags)
        {
            SetWindowPosCalls.Add((hwnd, insertAfter, x, y, width, height, flags));
            var w = Find(hwnd);
            if (w is not null && (flags & 0x0002) == 0 && (flags & 0x0001) == 0) // neither NOMOVE nor NOSIZE
            {
                w.Rect = new ScreenRect(x, y, x + width, y + height);
            }
            CallOrder.Add($"SetWindowPos:{hwnd}:{insertAfter}");
            return true;
        }

        public bool TryGetMonitorWorkArea(nint hwnd, out ScreenRect workArea)
        {
            if (Monitors.Count == 0)
            {
                workArea = default;
                return false;
            }
            var w = Find(hwnd);
            if (w is not null)
            {
                foreach (var m in Monitors)
                {
                    if (m.Contains(w.Rect.CenterX, w.Rect.CenterY))
                    {
                        workArea = m;
                        return true;
                    }
                }
            }
            workArea = Monitors[0];
            return true;
        }

        public IReadOnlyList<ScreenRect> GetAllMonitorWorkAreas() => Monitors;
    }

    [Fact]
    public void Minimize_NonMaximizedForegroundAboveMaximizedWindow_MinimizesOnlyForeground()
    {
        var platform = new FakeWindowPlatform();
        var smallWin = new FakeWindow { Hwnd = 101, Title = "Notepad", Zoomed = false };
        var maxWin = new FakeWindow { Hwnd = 102, Title = "Chrome", Zoomed = true };
        platform.Windows.AddRange([smallWin, maxWin]);
        platform.ForegroundHwnd = smallWin.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fb);
        Assert.Equal("Notepad", fb.Value.Subtitle);
        Assert.True(smallWin.Iconic);
        Assert.False(maxWin.Iconic);
        Assert.Single(platform.SysCommands);
        Assert.Equal((smallWin.Hwnd, SC_MINIMIZE), platform.SysCommands[0]);
    }

    [Fact]
    public void Minimize_RapidDoubleInvocationWithin200Ms_DoesNotMinimizeSecondWindow()
    {
        var platform = new FakeWindowPlatform();
        var win1 = new FakeWindow { Hwnd = 101, Title = "Notepad", Zoomed = false };
        var win2 = new FakeWindow { Hwnd = 102, Title = "Chrome", Zoomed = true };
        platform.Windows.AddRange([win1, win2]);
        platform.ForegroundHwnd = win1.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);

        var fb1 = svc.Execute(ActionType.MinimizeWindow);
        platform.UtcNow = platform.UtcNow.AddMilliseconds(80);
        var fb2 = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fb1);
        Assert.Null(fb2);
        Assert.True(win1.Iconic);
        Assert.False(win2.Iconic);
        Assert.Single(platform.SysCommands);
    }

    [Fact]
    public void Minimize_PrefersActiveForegroundOverPinnedTopmostWindow()
    {
        var platform = new FakeWindowPlatform();
        var pinnedWin = new FakeWindow { Hwnd = 201, Title = "Pinned Video", ExStyle = WS_EX_TOPMOST };
        var activeWin = new FakeWindow { Hwnd = 202, Title = "VS Code", Zoomed = false };
        // Pinned window is higher in Z-order than active window
        platform.Windows.AddRange([pinnedWin, activeWin]);
        platform.ForegroundHwnd = activeWin.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fb);
        Assert.Equal("VS Code", fb.Value.Subtitle);
        Assert.True(activeWin.Iconic);
        Assert.False(pinnedWin.Iconic);
    }

    [Fact]
    public void Minimize_SkipsOsdToolAndUnminimizableWindows()
    {
        var platform = new FakeWindowPlatform();
        var osd = new FakeWindow { Hwnd = 301, Title = "SmoothSwipe OSD", ExStyle = WS_EX_TOOLWINDOW };
        var widget = new FakeWindow { Hwnd = 302, Title = "Overlay", Style = 0 }; // no WS_MINIMIZEBOX
        var realApp = new FakeWindow { Hwnd = 303, Title = "Terminal" };
        platform.Windows.AddRange([osd, widget, realApp]);
        platform.ForegroundHwnd = 0; // Desktop focused

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fb);
        Assert.Equal("Terminal", fb.Value.Subtitle);
        Assert.True(realApp.Iconic);
        Assert.False(widget.Iconic);
    }

    [Fact]
    public void Restore_PreservesMaximizedStateAndGuardsAgainstDoubleRestoreUnmaximizing()
    {
        var platform = new FakeWindowPlatform();
        var maxWin = new FakeWindow { Hwnd = 401, Title = "Browser", Zoomed = true };
        platform.Windows.Add(maxWin);
        platform.ForegroundHwnd = maxWin.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        svc.Execute(ActionType.MinimizeWindow);
        Assert.True(maxWin.Iconic);

        platform.UtcNow = platform.UtcNow.AddMilliseconds(300);
        var fb1 = svc.Execute(ActionType.RestoreLastWindow);
        // Duplicate restore 60ms later must be suppressed so it does NOT un-maximize the window!
        platform.UtcNow = platform.UtcNow.AddMilliseconds(60);
        var fb2 = svc.Execute(ActionType.RestoreLastWindow);

        Assert.NotNull(fb1);
        Assert.Null(fb2);
        Assert.False(maxWin.Iconic);
        Assert.True(maxWin.Zoomed);
        Assert.Equal(2, platform.SysCommands.Count); // 1 minimize + 1 restore
        Assert.Equal((maxWin.Hwnd, SC_RESTORE), platform.SysCommands[1]);
    }

    [Fact]
    public void MaximizeOrRestore_UsesSysCommandForSmoothDwmAnimation()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 501, Title = "Editor", Zoomed = false };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb1 = svc.Execute(ActionType.MaximizeOrRestoreWindow);
        Assert.NotNull(fb1);
        Assert.True(win.Zoomed);
        Assert.Equal((win.Hwnd, SC_MAXIMIZE), platform.SysCommands[0]);

        // Rapid duplicate within 260ms guard must be suppressed
        platform.UtcNow = platform.UtcNow.AddMilliseconds(100);
        var fbDup = svc.Execute(ActionType.MaximizeOrRestoreWindow);
        Assert.Null(fbDup);
        Assert.True(win.Zoomed);
        Assert.Single(platform.SysCommands);

        // Intentional toggle after transition guard succeeds
        platform.UtcNow = platform.UtcNow.AddMilliseconds(200);
        var fb2 = svc.Execute(ActionType.MaximizeOrRestoreWindow);
        Assert.NotNull(fb2);
        Assert.False(win.Zoomed);
        Assert.Equal((win.Hwnd, SC_RESTORE), platform.SysCommands[1]);
    }

    [Fact]
    public void Restore_WhilePreviousMinimizeIsStillAnimatingAsync_DoesNotDiscardPendingWindow()
    {
        var platform = new FakeWindowPlatform { DelayIconicOnMinimize = true };
        var oldMinimized = new FakeWindow { Hwnd = 601, Title = "OldApp", Iconic = true };
        var slowElectron = new FakeWindow { Hwnd = 602, Title = "Discord", Iconic = false };
        platform.Windows.AddRange([slowElectron, oldMinimized]);
        platform.ForegroundHwnd = slowElectron.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);

        // Minimize slow app (PostMessage async -> Iconic is still false for ~100ms)
        var fbMin = svc.Execute(ActionType.MinimizeWindow);
        Assert.NotNull(fbMin);
        Assert.False(slowElectron.Iconic);

        // User immediately swipes up 80ms later before slowElectron finishes setting IsIconic
        platform.UtcNow = platform.UtcNow.AddMilliseconds(80);
        var fbRestoreEarly = svc.Execute(ActionType.RestoreLastWindow);
        Assert.Null(fbRestoreEarly);
        Assert.True(oldMinimized.Iconic); // Must NOT have discarded slowElectron and restored OldApp!

        // Now slowElectron finishes minimizing, and user swipes up
        slowElectron.Iconic = true;
        platform.UtcNow = platform.UtcNow.AddMilliseconds(250);
        var fbRestore = svc.Execute(ActionType.RestoreLastWindow);
        Assert.NotNull(fbRestore);
        Assert.Equal("Discord", fbRestore.Value.Subtitle);
        Assert.False(slowElectron.Iconic);
    }

    [Fact]
    public void Restore_CallsAllowSetForegroundWindowBeforePostSysCommand()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 701, Title = "Browser", Iconic = true };
        platform.Windows.Add(win);

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb = svc.Execute(ActionType.RestoreLastWindow);

        Assert.NotNull(fb);
        int allowIdx = platform.CallOrder.IndexOf("AllowSetForegroundWindow");
        int restoreIdx = platform.CallOrder.IndexOf($"PostSysCommand:{SC_RESTORE:X}");
        Assert.True(allowIdx >= 0 && restoreIdx > allowIdx);
    }

    [Fact]
    public void Minimize_BorderlessAppWithAppWindowStyleWithoutMinimizeBox_StillMinimizesForeground()
    {
        var platform = new FakeWindowPlatform();
        var borderlessApp = new FakeWindow { Hwnd = 801, Title = "CustomApp", Style = 0, ExStyle = WS_EX_APPWINDOW };
        var behindApp = new FakeWindow { Hwnd = 802, Title = "Chrome", Zoomed = true };
        platform.Windows.AddRange([borderlessApp, behindApp]);
        platform.ForegroundHwnd = borderlessApp.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fb);
        Assert.Equal("CustomApp", fb.Value.Subtitle);
        Assert.True(borderlessApp.Iconic);
        Assert.False(behindApp.Iconic);
    }

    [Fact]
    public void Minimize_TaskManagerWindow_IsAllowedAndNotExcluded()
    {
        var platform = new FakeWindowPlatform();
        var taskMgr = new FakeWindow { Hwnd = 901, Title = "Task Manager", ClassName = "TaskManagerWindow", Zoomed = false };
        var browser = new FakeWindow { Hwnd = 902, Title = "Chrome", Zoomed = true };
        platform.Windows.AddRange([taskMgr, browser]);
        platform.ForegroundHwnd = taskMgr.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fbMin = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fbMin);
        Assert.Equal("Task Manager", fbMin.Value.Subtitle);
        Assert.True(taskMgr.Iconic);
        Assert.False(browser.Iconic);

        platform.UtcNow = platform.UtcNow.AddMilliseconds(300);
        var fbRes = svc.Execute(ActionType.RestoreLastWindow);
        Assert.NotNull(fbRes);
        Assert.Equal("Task Manager", fbRes.Value.Subtitle);
        Assert.False(taskMgr.Iconic);
    }

    [Fact]
    public void TogglePinToTop_SetsTopMostWithoutBorderGimmick_AndCleansUpOnDispose()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 950, Title = "Calculator" };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var svc = new WindowActionService(() => new AppSettings(), platform);
        var fbPin = svc.Execute(ActionType.TogglePinToTop);

        Assert.NotNull(fbPin);
        Assert.Equal("Always on Top", fbPin.Value.Title);
        Assert.NotEqual(0, win.ExStyle & WS_EX_TOPMOST);

        var fbUnpin = svc.Execute(ActionType.TogglePinToTop);
        Assert.NotNull(fbUnpin);
        Assert.Equal("Unpinned (Normal)", fbUnpin.Value.Title);
        Assert.Equal(0, win.ExStyle & WS_EX_TOPMOST);

        // Re-pin and verify Dispose() cleans up pinned state
        svc.Execute(ActionType.TogglePinToTop);
        Assert.NotEqual(0, win.ExStyle & WS_EX_TOPMOST);
        svc.Dispose();
        Assert.Equal(0, win.ExStyle & WS_EX_TOPMOST);
    }

    [Fact]
    public void DefaultAppSettings_HaveOsdOff_Instant24PctGhostMode_AndNoConflictingGestures()
    {
        var defaults = new AppSettings();
        Assert.False(defaults.ShowOsdNotifications);
        Assert.False(defaults.EnableContinuousScrubbing);
        Assert.Equal(24, defaults.GhostModeOpacityPercent);
        Assert.False(defaults.GhostModeSmoothFade);

        var threeTap = defaults.Bindings.First(b => b.Trigger == GestureTrigger.ThreeFingerTap);
        Assert.False(threeTap.Enabled);
        Assert.Equal(ActionType.None, threeTap.Action);

        var threeLeft = defaults.Bindings.First(b => b.Trigger == GestureTrigger.ThreeFingerSwipeLeft);
        var threeRight = defaults.Bindings.First(b => b.Trigger == GestureTrigger.ThreeFingerSwipeRight);
        Assert.False(threeLeft.Enabled);
        Assert.False(threeRight.Enabled);

        var fourLeft = defaults.Bindings.First(b => b.Trigger == GestureTrigger.FourFingerSwipeLeft);
        var fourRight = defaults.Bindings.First(b => b.Trigger == GestureTrigger.FourFingerSwipeRight);
        Assert.True(fourLeft.Enabled);
        Assert.Equal(ActionType.NavigateForward, fourLeft.Action);
        Assert.Equal("Ctrl+.", fourLeft.Hotkey);
        Assert.True(fourRight.Enabled);
        Assert.Equal(ActionType.NavigateBack, fourRight.Action);
        Assert.Equal("Ctrl+,", fourRight.Hotkey);

        var fourTap = defaults.Bindings.First(b => b.Trigger == GestureTrigger.FourFingerTap);
        Assert.True(fourTap.Enabled);
        Assert.Equal(ActionType.ToggleGhostMode, fourTap.Action);
        Assert.Equal("Ctrl+Alt+T", fourTap.Hotkey);

        Assert.Equal("Ctrl+Alt+P", defaults.PinToTopHotkey);
        Assert.Equal("Ctrl+Alt+S", defaults.MasterPauseHotkey);
    }

    [Fact]
    public void Minimize_WhenPostSysCommandFailsDueToUipi_DoesNotCorruptStack()
    {
        var platform = new FakeWindowPlatform();
        var elevatedWin = new FakeWindow { Hwnd = 1001, Title = "Windhawk", DenySysCommand = true };
        var normalMinimized = new FakeWindow { Hwnd = 1002, Title = "Notepad", Iconic = true };
        platform.Windows.AddRange([elevatedWin, normalMinimized]);
        platform.ForegroundHwnd = elevatedWin.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fbMin = svc.Execute(ActionType.MinimizeWindow);

        Assert.Null(fbMin);
        Assert.False(elevatedWin.Iconic);

        // Immediately restoring must NOT be blocked by a phantom pending minimize on elevatedWin
        platform.UtcNow = platform.UtcNow.AddMilliseconds(50);
        var fbRes = svc.Execute(ActionType.RestoreLastWindow);
        Assert.NotNull(fbRes);
        Assert.Equal("Notepad", fbRes.Value.Subtitle);
        Assert.False(normalMinimized.Iconic);
    }

    [Fact]
    public void GhostMode_NonLayeredWindow_SeedsAlpha255BeforeFade_AndStripsLayeredOnOff()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 1101, Title = "Chrome", ExStyle = 0 };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 30, GhostModeSmoothFade = false };
        using var svc = new WindowActionService(() => settings, platform);

        var fbOn = svc.Execute(ActionType.ToggleGhostMode);
        Assert.NotNull(fbOn);
        Assert.NotEqual(0, win.ExStyle & WS_EX_LAYERED);
        Assert.Equal((byte)Math.Round(30 * 2.55), win.Alpha);

        var fbOff = svc.Execute(ActionType.ToggleGhostMode);
        Assert.NotNull(fbOff);
        Assert.Equal(255, win.Alpha);
        Assert.Equal(0, win.ExStyle & WS_EX_LAYERED);
    }

    [Fact]
    public void GhostMode_SmoothFadeOnNewLayeredWindow_SeedsAlpha255Synchronously()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 1102, Title = "Editor", ExStyle = 0 };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 30, GhostModeSmoothFade = true };
        using var svc = new WindowActionService(() => settings, platform);

        var fbOn = svc.Execute(ActionType.ToggleGhostMode);
        Assert.NotNull(fbOn);
        Assert.NotEmpty(platform.AlphaCalls);
        Assert.Equal((byte)255, platform.AlphaCalls[0].Alpha);
    }

    [Fact]
    public void GhostMode_PreExistingLayeredWindow_PreservesLayeredStyleOnOffAndDispose()
    {
        var platform = new FakeWindowPlatform();
        var layeredWin = new FakeWindow { Hwnd = 1103, Title = "FluentApp", ExStyle = WS_EX_LAYERED };
        platform.Windows.Add(layeredWin);
        platform.ForegroundHwnd = layeredWin.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 28, GhostModeSmoothFade = false };
        var svc = new WindowActionService(() => settings, platform);

        svc.Execute(ActionType.ToggleGhostMode);
        Assert.NotEqual(0, layeredWin.ExStyle & WS_EX_LAYERED);

        svc.Execute(ActionType.ToggleGhostMode);
        Assert.Equal(255, layeredWin.Alpha);
        // Must NOT strip WS_EX_LAYERED from a window that already had it!
        Assert.NotEqual(0, layeredWin.ExStyle & WS_EX_LAYERED);

        // Turn back on, then Dispose — still must preserve WS_EX_LAYERED
        svc.Execute(ActionType.ToggleGhostMode);
        svc.Dispose();
        Assert.Equal(255, layeredWin.Alpha);
        Assert.NotEqual(0, layeredWin.ExStyle & WS_EX_LAYERED);
    }

    [Fact]
    public void GhostMode_WhenSetExStyleFailsDueToUipi_DoesNotDesyncState()
    {
        var platform = new FakeWindowPlatform();
        var adminWin = new FakeWindow { Hwnd = 1104, Title = "Task Manager", ExStyle = 0, DenySetExStyle = true };
        platform.Windows.Add(adminWin);
        platform.ForegroundHwnd = adminWin.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 28, GhostModeSmoothFade = false };
        using var svc = new WindowActionService(() => settings, platform);

        var fb = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Null(fb);
        Assert.Empty(platform.AlphaCalls);
    }

    [Fact]
    public async Task GhostMode_RapidDoubleToggleWithSmoothFade_CancelsPriorAnimationAndEndsOpaque()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 1105, Title = "Browser", ExStyle = 0 };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 25, GhostModeSmoothFade = true };
        using var svc = new WindowActionService(() => settings, platform);

        svc.Execute(ActionType.ToggleGhostMode);
        await Task.Delay(25);
        svc.Execute(ActionType.ToggleGhostMode);
        await Task.Delay(240);

        Assert.Equal(255, win.Alpha);
        Assert.Equal(0, win.ExStyle & WS_EX_LAYERED);
    }

    [Fact]
    public void NavigateBackAndForward_UsesBrowserKeysInBrowsers_AndAltArrowsInApps()
    {
        var platform = new FakeWindowPlatform { ForegroundProcessName = "msedge" };
        using var svc = new WindowActionService(() => new AppSettings(), platform);

        var fbBack = svc.Execute(ActionType.NavigateBack);
        var fbFwd = svc.Execute(ActionType.NavigateForward);

        Assert.NotNull(fbBack);
        Assert.NotNull(fbFwd);

        platform.ForegroundProcessName = "Code";
        svc.Execute(ActionType.NavigateBack);
        svc.Execute(ActionType.NavigateForward);

        platform.ForegroundProcessName = "explorer";
        svc.Execute(ActionType.NavigateBack);

        Assert.Equal(
            [
                (false, true),
                (true, true),
                (false, false),
                (true, false),
                (false, false)
            ],
            platform.NavigationCalls);
    }

    [Fact]
    public async Task GhostMode_RapidTripleToggleMidFadeOut_TurnsBackOnAndStillStripsLayeredOnFinalOff()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 1106, Title = "Editor", ExStyle = 0 };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 28, GhostModeSmoothFade = true };
        using var svc = new WindowActionService(() => settings, platform);

        // 1. Turn ON
        var fb1 = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Contains("Ghost Mode (", fb1?.Title);
        await Task.Delay(35);

        // 2. Turn OFF (starts fade-out back to 255)
        var fb2 = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Equal("Ghost Mode Off", fb2?.Title);
        await Task.Delay(35);

        // 3. Turn ON again mid-fade-out (alpha is still < 245, WS_EX_LAYERED still set!)
        var fb3 = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Contains("Ghost Mode (", fb3?.Title);
        await Task.Delay(240);
        Assert.InRange(win.Alpha, (byte)65, (byte)78);

        // 4. Final OFF — must still remember HadLayeredBefore=false and strip WS_EX_LAYERED!
        var fb4 = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Equal("Ghost Mode Off", fb4?.Title);
        await Task.Delay(240);

        Assert.Equal(255, win.Alpha);
        Assert.Equal(0, win.ExStyle & WS_EX_LAYERED);
    }

    [Fact]
    public void GhostMode_UntrackedAlreadyTransparentWindow_DoesNotStripPreExistingLayeredStyle()
    {
        var platform = new FakeWindowPlatform();
        var foreignLayered = new FakeWindow
        {
            Hwnd = 1107,
            Title = "Custom Overlay",
            ExStyle = WS_EX_LAYERED,
            HasAlpha = true,
            Alpha = 180
        };
        platform.Windows.Add(foreignLayered);
        platform.ForegroundHwnd = foreignLayered.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 28, GhostModeSmoothFade = false };
        using var svc = new WindowActionService(() => settings, platform);

        var fb = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Equal("Ghost Mode Off", fb?.Title);
        Assert.Equal(255, foreignLayered.Alpha);
        // Must NOT strip WS_EX_LAYERED from a window SmoothSwipe did not make layered
        Assert.NotEqual(0, foreignLayered.ExStyle & WS_EX_LAYERED);
    }

    [Fact]
    public void GhostMode_WhenSetLayeredAlphaFails_RollsBackAddedExStyle()
    {
        var platform = new FakeWindowPlatform();
        var win = new FakeWindow { Hwnd = 1108, Title = "Protected", ExStyle = 0, DenySetAlpha = true };
        platform.Windows.Add(win);
        platform.ForegroundHwnd = win.Hwnd;

        var settings = new AppSettings { GhostModeOpacityPercent = 28, GhostModeSmoothFade = false, GhostModeClickThrough = true };
        using var svc = new WindowActionService(() => settings, platform);

        var fb = svc.Execute(ActionType.ToggleGhostMode);
        Assert.Null(fb);
        // Both WS_EX_LAYERED and WS_EX_TRANSPARENT must be rolled back so the window isn't stuck invisible/click-through
        Assert.Equal(0, win.ExStyle & (WS_EX_LAYERED | WS_EX_TRANSPARENT));
    }

    [Fact]
    public async Task MinimizeTopWindow_FocusesNextWindowBehind_WhenForegroundDropsToZero()
    {
        var platform = new FakeWindowPlatform();
        var topWin = new FakeWindow { Hwnd = 1201, Title = "TopApp" };
        var behindWin = new FakeWindow { Hwnd = 1202, Title = "BehindApp" };
        platform.Windows.Add(topWin);
        platform.Windows.Add(behindWin);
        platform.ForegroundHwnd = topWin.Hwnd;

        using var svc = new WindowActionService(() => new AppSettings(), platform);
        var fb = svc.Execute(ActionType.MinimizeWindow);

        Assert.NotNull(fb);
        Assert.True(topWin.Iconic);

        for (int i = 0; i < 20 && platform.ForegroundHwnd != behindWin.Hwnd; i++)
        {
            await Task.Delay(25);
        }
        Assert.Contains(behindWin.Hwnd, platform.ForcedForegroundCalls);
        Assert.Equal(behindWin.Hwnd, platform.ForegroundHwnd);
    }
}
